using System.Runtime.InteropServices;
using Pad8Lab.Core.Battery;
using Windows.Foundation.Metadata;
using Windows.Gaming.Input;
using WinRtBatteryStatus = Windows.System.Power.BatteryStatus;

namespace HardwareCheck;

internal static class WindowsBattery
{
    public static IEnumerable<BatteryReading> XInput()
    {
        for (uint slot = 0; slot < 4; slot++)
        {
            var result = XInputGetBatteryInformation(slot, 0, out var data);
            yield return BatteryReading.FromXInput(slot, result, data.Type, data.Level);
        }
    }

    public static async Task WaitForGamepadAsync(CancellationToken cancellationToken)
    {
        if (Gamepad.Gamepads.Count != 0)
            return;
        var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<Gamepad> handler = (_, _) => added.TrySetResult();
        Gamepad.GamepadAdded += handler;
        try
        {
            if (Gamepad.Gamepads.Count == 0)
                await Task.WhenAny(added.Task, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            Gamepad.GamepadAdded -= handler;
        }
    }

    public static IReadOnlyList<BatteryReading> GamingInput()
    {
        const string source = "Windows Gaming Input";
        if (!ApiInformation.IsMethodPresent("Windows.Gaming.Input.Gamepad", "TryGetBatteryReport"))
            return [new(source, "Gamepads", BatteryStatus.Unavailable, Detail: "TryGetBatteryReport is unavailable")];

        // Each API owns its own enumeration. Snapshot WGI and keep it separate from XInput slots.
        var gamepads = Gamepad.Gamepads.ToArray();
        if (gamepads.Length == 0)
            return [new(source, "Gamepads", BatteryStatus.Disconnected, Detail: "No gamepads enumerated")];

        var observations = new List<BatteryReading>(gamepads.Length);
        for (var i = 0; i < gamepads.Length; i++)
        {
            var gamepad = gamepads[i];
            var label = $"Gamepad {i}";
            try
            {
                var raw = RawGameController.FromGameController(gamepad);
                if (raw is not null)
                    label += $" {raw.HardwareVendorId:X4}:{raw.HardwareProductId:X4} {raw.DisplayName}";
                var battery = gamepad.TryGetBatteryReport();
                if (battery is null)
                {
                    observations.Add(new(source, label, BatteryStatus.Unknown, Detail: "No BatteryReport object"));
                    continue;
                }

                var state = battery.Status;
                var wireless = gamepad.IsWireless;
                var detail = $"BatteryReport status {state}, IsWireless={wireless}";
                var remaining = battery.RemainingCapacityInMilliwattHours;
                var full = battery.FullChargeCapacityInMilliwattHours;
                if (Ultimate2CIdentity.IsUnverifiedWiredBattery(raw?.HardwareVendorId, raw?.HardwareProductId, wireless))
                {
                    observations.Add(new(source, label, BatteryStatus.Wired,
                        Detail: $"{detail}; raw capacities on this wired presentation are unverified",
                        RemainingMilliwattHours: remaining, FullChargeMilliwattHours: full,
                        DesignMilliwattHours: battery.DesignCapacityInMilliwattHours,
                        ChargeRateMilliwatts: battery.ChargeRateInMilliwatts));
                    continue;
                }
                if (state == WinRtBatteryStatus.NotPresent)
                {
                    observations.Add(new(source, label, BatteryStatus.Unsupported, Detail: detail));
                    continue;
                }

                var chargeRate = battery.ChargeRateInMilliwatts;
                var percent = BatteryReading.CapacityPercentage(remaining, full);
                bool? charging = state switch
                {
                    WinRtBatteryStatus.Charging => true,
                    WinRtBatteryStatus.Discharging or WinRtBatteryStatus.Idle => false,
                    _ => null,
                };
                observations.Add(new(source, label,
                    percent is not null || charging is not null ? BatteryStatus.Valid : BatteryStatus.Unknown,
                    Percentage: percent, Charging: charging, Detail: detail,
                    RemainingMilliwattHours: remaining, FullChargeMilliwattHours: full,
                    DesignMilliwattHours: battery.DesignCapacityInMilliwattHours, ChargeRateMilliwatts: chargeRate));
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
                observations.Add(new(source, label, BatteryStatus.Error, Detail: $"HRESULT 0x{e.HResult:X8}: {e.Message}"));
            }
        }
        return observations;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputBattery
    {
        public byte Type;
        public byte Level;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    private static extern uint XInputGetBatteryInformation(uint userIndex, byte deviceType, out XInputBattery information);
}
