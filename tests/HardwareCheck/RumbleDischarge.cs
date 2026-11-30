using System.Diagnostics;
using System.Runtime.InteropServices;
using Pad8Lab.Core.Battery;
using Pad8Lab.Core.Hid;

namespace HardwareCheck;

internal static class RumbleDischarge
{
    public const string Command = "rumble-discharge";
    private const int DurationMinutes = 10;
    private const int LeftPercent = 60;
    private const int RightPercent = 45;
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(4);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine($"Usage: HardwareCheck {Command}");
            return 2;
        }

        var receiver = FindReceiver();
        if (receiver is null || FindSingleXInputSlot() is not { } slot)
        {
            Console.Error.WriteLine("Connect the paired 2.4 GHz receiver with one XInput controller.");
            return 1;
        }

        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        var started = false;
        try
        {
            var lastPercentage = await ReadBatteryAsync(receiver, cancel.Token);
            if (lastPercentage is < 100)
            {
                Console.WriteLine($"The wireless battery already reads {lastPercentage:0.##}%.");
                return 0;
            }
            if (lastPercentage != 100)
            {
                Console.Error.WriteLine("The discharge test requires a valid wireless battery reading.");
                return 1;
            }

            var vibration = new XInputVibration
            {
                Left = ushort.MaxValue * LeftPercent / 100,
                Right = ushort.MaxValue * RightPercent / 100,
            };
            var timer = Stopwatch.StartNew();
            var nextSample = SampleInterval;
            var belowFull = 0;
            while (timer.Elapsed < TimeSpan.FromMinutes(DurationMinutes))
            {
                cancel.Token.ThrowIfCancellationRequested();
                if (FindReceiver()?.Path != receiver.Path || FindSingleXInputSlot() != slot)
                {
                    Console.Error.WriteLine("The controller connection changed during the rumble test.");
                    return 1;
                }

                var result = XInputSetState(slot, ref vibration);
                if (result != 0)
                {
                    Console.Error.WriteLine($"XInput rejected rumble with error {result}.");
                    return 1;
                }
                if (!started)
                {
                    started = true;
                    Console.WriteLine($"Rumbling for up to {DurationMinutes} minutes at {LeftPercent}% left and {RightPercent}% right.");
                }

                if (timer.Elapsed >= nextSample)
                {
                    var percentage = await ReadBatteryAsync(receiver, cancel.Token);
                    if (percentage != lastPercentage)
                    {
                        Console.WriteLine(percentage is { } value ? $"Wireless HID battery {value:0.##}%." : "Wireless HID battery reading unavailable.");
                        lastPercentage = percentage;
                    }
                    belowFull = percentage is < 100 ? belowFull + 1 : 0;
                    if (belowFull >= 2)
                    {
                        Console.WriteLine("Two successive wireless HID reads reported below 100%.");
                        return 0;
                    }
                    nextSample = timer.Elapsed + SampleInterval;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancel.Token);
            }
            Console.WriteLine("The rumble interval ended without confirming a drop below 100%.");
            return 1;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Console.WriteLine("Rumble test cancelled.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally
        {
            if (started)
            {
                var stop = new XInputVibration();
                var status = XInputSetState(slot, ref stop);
                if (status != 0)
                    Console.Error.WriteLine($"XInput returned error {status} when stopping rumble.");
            }
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static DeviceInfo? FindReceiver()
    {
        var devices = HidTransport.ListDevices(metadataOnly: true).Where(device =>
            device is
            {
                Vendor: Ultimate2CIdentity.VendorId,
                Product: Ultimate2CIdentity.SharedXInputProductId,
                UsagePage: 0x0006,
                Usage: 0x0001,
                FeatureReportLength: > 0,
            } && device.Path.Contains("&mi_02&", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return devices.Length == 1 ? devices[0] : null;
    }

    private static uint? FindSingleXInputSlot()
    {
        uint? selected = null;
        for (uint slot = 0; slot < 4; slot++)
        {
            if (XInputGetState(slot, out _) != 0)
                continue;
            if (selected.HasValue)
                return null;
            selected = slot;
        }
        return selected;
    }

    private static async Task<double?> ReadBatteryAsync(DeviceInfo device, CancellationToken cancellationToken)
    {
        var readings = await HidBattery.ProbeAsync(device, capabilitiesOnly: false, cancellationToken);
        return readings.SingleOrDefault() is { Status: BatteryStatus.Valid } sample ? sample.Percentage : null;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct XInputState
    {
        public uint PacketNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputVibration
    {
        public ushort Left;
        public ushort Right;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    private static extern uint XInputGetState(uint slot, out XInputState state);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    private static extern uint XInputSetState(uint slot, ref XInputVibration vibration);
}
