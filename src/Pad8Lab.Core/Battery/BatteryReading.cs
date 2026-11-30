namespace Pad8Lab.Core.Battery;

public enum BatteryStatus
{
    Valid, Wired, Disconnected, Unknown, Unsupported, Unavailable, Error,
}

public sealed record BatteryReading(
    string Source,
    string Device,
    BatteryStatus Status,
    double? Percentage = null,
    string? Level = null,
    string? BatteryType = null,
    bool? Charging = null,
    string? Detail = null,
    int? RemainingMilliwattHours = null,
    int? FullChargeMilliwattHours = null,
    int? DesignMilliwattHours = null,
    int? ChargeRateMilliwatts = null)
{
    public static BatteryReading FromXInput(uint slot, uint result, byte type, byte level)
    {
        const uint deviceNotConnected = 1167;
        var device = $"Slot {slot}";
        if (result != 0)
            return new("XInput", device, result == deviceNotConnected ? BatteryStatus.Disconnected : BatteryStatus.Error,
                Detail: $"Win32 status {result}");

        var batteryType = type switch
        {
            0 => "Disconnected",
            1 => "Wired",
            2 => "Alkaline",
            3 => "NiMH",
            0xFF => "Unknown",
            _ => $"Unrecognized (0x{type:X2})",
        };
        var batteryLevel = level switch
        {
            0 => "Empty",
            1 => "Low",
            2 => "Medium",
            3 => "Full",
            _ => null,
        };
        var status = type switch
        {
            0 => BatteryStatus.Disconnected,
            1 => BatteryStatus.Wired,
            2 or 3 when batteryLevel is not null => BatteryStatus.Valid,
            _ => BatteryStatus.Unknown,
        };
        return new("XInput", device, status, Level: status == BatteryStatus.Valid ? batteryLevel : null,
            BatteryType: batteryType, Detail: $"Raw type 0x{type:X2}, raw level 0x{level:X2}");
    }

    public static double? CapacityPercentage(int? remaining, int? fullCharge) =>
        remaining is >= 0 && fullCharge is > 0 && remaining <= fullCharge
            ? remaining.Value * 100.0 / fullCharge.Value
            : null;

    /// <summary>Interprets a scalar, unscaled HID value. A declared null has no percentage.</summary>
    public static bool TryNormalizeHid(uint raw, int minimum, int maximum, int bits, bool hasNull,
        out double? percentage)
    {
        percentage = null;
        if (bits is < 1 or > 32 || maximum <= minimum)
            return false;

        var span = 1L << bits;
        var limit = minimum < 0 ? span / 2 : span;
        if (minimum < -limit || maximum >= limit || raw >= span)
            return false;

        var value = minimum < 0 && raw >= limit ? raw - span : raw;
        if (value < minimum || value > maximum)
            return hasNull;

        percentage = (value - minimum) * 100.0 / ((long)maximum - minimum);
        return true;
    }
}
