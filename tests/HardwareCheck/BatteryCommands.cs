using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pad8Lab.Core.Battery;
using Pad8Lab.Core.Hid;
using Pad8Lab.Core.Ops;

namespace HardwareCheck;

internal static class BatteryCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<BatteryStatus>(JsonNamingPolicy.CamelCase) },
    };

    public static bool Handles(string command) => command is
        "battery" or "battery-watch" or "battery-capabilities" or "receiver-info" or "firmware-analyze"
        or "receiver-p2-descriptors";

    public static void WriteUsage() => Console.Error.WriteLine(
        """
        HardwareCheck battery [--json]
        HardwareCheck battery-watch [--interval SECONDS] [--count N] [--json | --csv]
        HardwareCheck battery-capabilities [--json]
        HardwareCheck receiver-info [--json]
        HardwareCheck firmware-analyze FILE
        HardwareCheck receiver-p2-descriptors IMAGE CAPTURE
        """);

    public static async Task<int> RunAsync(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (args[0] == "firmware-analyze")
            {
                if (args.Length != 2)
                    throw new ArgumentException("firmware-analyze requires one local image path.");
                Console.WriteLine(JsonSerializer.Serialize(FirmwareAnalysis.Inspect(args[1]), JsonOptions));
                return 0;
            }
            if (args[0] == "receiver-p2-descriptors")
            {
                if (args.Length != 3)
                    throw new ArgumentException("receiver-p2-descriptors requires a stock image and a paired USB descriptor capture.");
                Console.WriteLine(JsonSerializer.Serialize(Receiver100UsbDescriptors.Build(args[1], args[2]), JsonOptions));
                return 0;
            }

            var options = ParseOptions(args);
            if (args[0] == "receiver-info")
            {
                PrintIdentities(options.Format);
                return 0;
            }

            if (options.Format == Format.Csv)
                Console.WriteLine("timestamp,source,device,status,percentage,level,batteryType,charging,remainingMilliwattHours," +
                    "fullChargeMilliwattHours,designMilliwattHours,chargeRateMilliwatts,detail");

            for (var sample = 0; options.Count is null || sample < options.Count; sample++)
            {
                cancel.Token.ThrowIfCancellationRequested();
                var timestamp = DateTimeOffset.UtcNow;
                var readings = await ReadBatteryAsync(args[0] == "battery-capabilities", sample == 0, cancel.Token);
                Print(timestamp, readings, options.Format);
                if (options.Count is null || sample + 1 < options.Count)
                    await Task.Delay(options.Interval, cancel.Token);
            }
            return 0;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return 0;
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            WriteUsage();
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<IReadOnlyList<BatteryReading>> ReadBatteryAsync(
        bool capabilitiesOnly, bool firstSample, CancellationToken cancellationToken)
    {
        var readings = new List<BatteryReading>();
        QueryWindows("XInput", WindowsBattery.XInput, readings);
        try
        {
            if (firstSample && readings.Any(reading => reading.Status is BatteryStatus.Wired or BatteryStatus.Valid or BatteryStatus.Unknown))
                await WindowsBattery.WaitForGamepadAsync(cancellationToken);
            readings.AddRange(WindowsBattery.GamingInput());
        }
        catch (Exception e) when (IsWindowsProbeError(e))
        {
            readings.Add(new("Windows Gaming Input", "Gamepads", BatteryStatus.Unavailable, Detail: e.Message));
        }
        readings.Add(new("Microsoft GameInput", "Gamepads", BatteryStatus.Unsupported,
            Detail: "Current GameInput has no battery-state API. The Windows SDK v0 probe is documented separately."));

        var hid = HidTransport.ListDevices(metadataOnly: true).Where(Ultimate2CIdentity.IsTarget).ToArray();
        if (hid.Length == 0)
            readings.Add(new("HID", "Ultimate 2C", BatteryStatus.Disconnected, Detail: "No target HID collections enumerated"));

        foreach (var device in hid)
            readings.AddRange(await HidBattery.ProbeAsync(device, capabilitiesOnly, cancellationToken));

        readings.Add(new("Proprietary HID", "Ultimate 2C", BatteryStatus.Unsupported,
            Detail: "There is no verified stock battery query. Use receiver-info for firmware identity."));
        readings.Add(new("2.4 GHz RF telemetry", "Ultimate 2C", BatteryStatus.Unavailable,
            Detail: "No verified stock RF battery data is available through a host interface."));
        return readings;
    }

    private static void QueryWindows(string source, Func<IEnumerable<BatteryReading>> query, List<BatteryReading> readings)
    {
        try
        {
            readings.AddRange(query());
        }
        catch (Exception e) when (IsWindowsProbeError(e))
        {
            readings.Add(new(source, "Gamepads", BatteryStatus.Unavailable, Detail: e.Message));
        }
    }

    private static bool IsWindowsProbeError(Exception e) => e is
        DllNotFoundException or EntryPointNotFoundException or COMException or UnauthorizedAccessException or InvalidOperationException;

    private static void PrintIdentities(Format format)
    {
        var observations = new List<IdentityObservation>();
        var devices = HidTransport.ListDevices(metadataOnly: true).Where(Ultimate2CIdentity.CanQuery).ToArray();
        using var deviceLock = devices.Length == 0 ? null : AppState.LockDevice(AppState.DefaultStore());
        if (devices.Length != 0 && deviceLock is null)
            throw new IOException("Another Pad8Lab operation is using the controller. Try again after it finishes.");
        foreach (var device in devices)
        {
            var label = HidBattery.Describe(device);
            try
            {
                using var channel = HidTransport.OpenChannel(device, reportId: 0x81);
                var identity = Ultimate2CIdentity.Query(channel);
                observations.Add(identity is null
                    ? new(label, BatteryStatus.Unknown, null, null, "No recognized session-hello reply")
                    : new(label, BatteryStatus.Valid, $"0x{identity.InternalProductId:X4}", identity.FirmwareVersion, null));
            }
            catch (PermissionDeniedException e)
            {
                observations.Add(new(label, BatteryStatus.Error, null, null, e.Message));
            }
        }

        if (observations.Count == 0)
            observations.Add(new("Ultimate 2C", BatteryStatus.Disconnected, null, null,
                "No known USB session-hello interface enumerated"));

        if (format == Format.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(observations, JsonOptions));
            return;
        }

        foreach (var row in observations)
            Console.WriteLine($"{row.Device}: {row.Status}, internal PID {row.InternalProductId ?? "unknown"}, " +
                $"firmware {row.FirmwareVersion ?? "unknown"}{(row.Detail is null ? "" : $" ({row.Detail})")}");
    }

    private static void Print(DateTimeOffset timestamp, IReadOnlyList<BatteryReading> readings, Format format)
    {
        if (format == Format.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { timestamp, readings }, JsonOptions));
            return;
        }

        if (format == Format.Text)
            Console.WriteLine(timestamp.ToString("O", CultureInfo.InvariantCulture));
        foreach (var row in readings)
        {
            if (format == Format.Csv)
            {
                string?[] columns =
                [
                    timestamp.ToString("O", CultureInfo.InvariantCulture), row.Source, row.Device, row.Status.ToString(),
                    Number(row.Percentage), row.Level, row.BatteryType, row.Charging?.ToString(),
                    Number(row.RemainingMilliwattHours), Number(row.FullChargeMilliwattHours),
                    Number(row.DesignMilliwattHours), Number(row.ChargeRateMilliwatts), row.Detail,
                ];
                Console.WriteLine(string.Join(",", columns.Select(Csv)));
                continue;
            }

            var fields = new List<string> { row.Status.ToString() };
            if (row.Percentage is { } percentage) fields.Add($"{percentage:0.##}%");
            if (row.Level is { } level) fields.Add(level);
            if (row.BatteryType is { } batteryType && batteryType != row.Status.ToString()) fields.Add(batteryType);
            if (row.Charging is { } charging) fields.Add($"charging={charging}");
            if (row.RemainingMilliwattHours is not null || row.FullChargeMilliwattHours is not null)
                fields.Add($"{row.RemainingMilliwattHours}/{row.FullChargeMilliwattHours} mWh");
            if (row.Detail is { } detail) fields.Add(detail);
            Console.WriteLine($"{row.Source} [{row.Device}]: {string.Join(", ", fields)}");
        }
    }

    private static string? Number<T>(T? value) where T : struct, IFormattable =>
        value?.ToString(null, CultureInfo.InvariantCulture);

    private static string Csv(string? field) => field is null ? "" : $"\"{field.Replace("\"", "\"\"")}\"";

    private static Options ParseOptions(string[] args)
    {
        var watch = args[0] == "battery-watch";
        var format = Format.Text;
        var interval = 5;
        int? count = watch ? null : 1;
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i];
            switch (option)
            {
                case "--json" when format == Format.Text: format = Format.Json; break;
                case "--csv" when watch && format == Format.Text: format = Format.Csv; break;
                case "--count" when watch: count = ReadInt(option, ++i, int.MaxValue); break;
                case "--interval" when watch: interval = ReadInt(option, ++i, 3600); break;
                default: throw new ArgumentException($"Unexpected option {option}.");
            }
        }
        return new Options(format, TimeSpan.FromSeconds(interval), count);

        int ReadInt(string option, int index, int max) =>
            index < args.Length && int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value >= 1 && value <= max
                ? value
                : throw new ArgumentException($"{option} requires an integer from 1 to {max}.");
    }

    private sealed record Options(Format Format, TimeSpan Interval, int? Count);
    private sealed record IdentityObservation(
        string Device, BatteryStatus Status, string? InternalProductId, string? FirmwareVersion, string? Detail);

    private enum Format { Text, Json, Csv }
}
