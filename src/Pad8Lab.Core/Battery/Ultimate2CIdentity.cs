using System.Buffers.Binary;
using System.Globalization;
using Pad8Lab.Core.Hid;

namespace Pad8Lab.Core.Battery;

/// <summary>Identity from the known normal-mode session hello, without opening an update workflow.</summary>
public sealed record Ultimate2CIdentity(ushort InternalProductId, ushort VersionHundredths)
{
    public const ushort VendorId = 0x2DC8;
    public const ushort SharedXInputProductId = 0x310A;
    public const ushort ControllerProductId = 0x301B;
    public const ushort ReceiverProductId = 0x301C;

    public string? FirmwareVersion => VersionHundredths is 0 or 0xFFFF
        ? null
        : (VersionHundredths / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public static bool IsTarget(DeviceInfo device) => device.Vendor == VendorId &&
        device.Product is SharedXInputProductId or ControllerProductId or ReceiverProductId;

    /// <summary>The wired 310A path has returned nominal full capacity without verified telemetry.</summary>
    public static bool IsUnverifiedWiredBattery(ushort? vendorId, ushort? productId, bool isWireless) =>
        !isWireless && vendorId == VendorId && productId == SharedXInputProductId;

    public static bool CanQuery(DeviceInfo device) => IsTarget(device) && device.Transport != "Bluetooth" &&
        device.InputReportLength == 64 && device.OutputReportLength == 64 &&
        (device.Product, device.UsagePage, device.Usage) is
            (SharedXInputProductId, 0xFF7A, 1) or (ReceiverProductId, 0xFFA0, 1);

    public static Ultimate2CIdentity? Query(IChannel channel)
    {
        var request = new byte[64];
        ReadOnlySpan<byte> prefix = [0x81, 0x05, 0x00, 0x21, 0x01];
        prefix.CopyTo(request);
        var reply = channel.Xfer(request, accept: bytes => Parse(bytes) is not null);
        return reply is null ? null : Parse(reply);
    }

    public static Ultimate2CIdentity? Parse(ReadOnlySpan<byte> report)
    {
        if (report.Length < 8 || report[0] != 0x02 || report[1] != 0x22)
            return null;

        var product = BinaryPrimitives.ReadUInt16LittleEndian(report[6..]);
        if (product is not (ControllerProductId or ReceiverProductId))
            return null;

        return new(product, BinaryPrimitives.ReadUInt16LittleEndian(report[2..]));
    }
}
