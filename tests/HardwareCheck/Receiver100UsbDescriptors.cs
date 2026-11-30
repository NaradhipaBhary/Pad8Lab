using System.Buffers.Binary;
using System.Security.Cryptography;

namespace HardwareCheck;

/// <summary>Builds the P2 descriptor fragments for the exact 1.00 image. Emits no firmware image.</summary>
internal static class Receiver100UsbDescriptors
{
    private const int ImageBase = 0x6000;
    private const int DeviceDescriptor = 0xB538;
    private const int ConfigurationDescriptor = 0xB5D0;
    private const int VendorReportDescriptor = 0xB78C;
    private const int VendorReportLength = 33;
    private const byte VendorInterface = 2;
    private const byte BatteryReportId = 1;

    public static DescriptorPlan Build(string imagePath, string capturePath)
    {
        var image = FirmwareAnalysis.LoadStockReceiver100(imagePath);
        var device = image.AsSpan(DeviceDescriptor - ImageBase, 18);
        var configuration = image.AsSpan(ConfigurationDescriptor - ImageBase, 106).ToArray();
        var stockReport = image.AsSpan(VendorReportDescriptor - ImageBase, VendorReportLength);
        VerifyCapture(capturePath, device, configuration);
        var lengthOffset = FindHidReportLength(configuration, VendorInterface);
        if (BinaryPrimitives.ReadUInt16LittleEndian(configuration.AsSpan(lengthOffset)) != stockReport.Length)
            throw new InvalidDataException("The stock USB HID descriptor length does not match the stock report descriptor.");
        if (stockReport.IndexOf(new byte[] { 0x85, BatteryReportId }) >= 0)
            throw new InvalidDataException("The battery report ID is already used on receiver interface 2.");

        // Same collection as firmware/battery/battery_hid.c. It has its own application collection and report ID.
        ReadOnlySpan<byte> battery = [0x05, 0x06, 0x09, 0x01, 0xA1, 0x01, 0x85, BatteryReportId,
            0x09, 0x20, 0x15, 0x00, 0x25, 0x64, 0x75, 0x08, 0x95, 0x01, 0xB1, 0x42, 0xC0];
        var report = new byte[stockReport.Length + battery.Length];
        stockReport.CopyTo(report);
        battery.CopyTo(report.AsSpan(stockReport.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(configuration.AsSpan(lengthOffset), (ushort)report.Length);

        return new(Convert.ToHexStringLower(SHA256.HashData(image)), VendorInterface, BatteryReportId,
            $"0x{ConfigurationDescriptor + lengthOffset:X4}", Convert.ToHexString(configuration), Convert.ToHexString(report),
            "Descriptor fragments only. The report relocation, firmware response handler and RF source require validation.");
    }

    private static void VerifyCapture(string path, ReadOnlySpan<byte> device, ReadOnlySpan<byte> configuration)
    {
        // The native capture tool emits exact hex bytes, no USB serial number strings.
        var expectedDevice = "Device descriptor " + Convert.ToHexString(device);
        var expectedConfiguration = "Configuration descriptor " + Convert.ToHexString(configuration);
        string? previous = null;
        foreach (var line in File.ReadLines(path))
        {
            if (string.Equals(previous, expectedDevice, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(line, expectedConfiguration, StringComparison.OrdinalIgnoreCase))
                return;
            previous = line;
        }
        throw new ArgumentException("The capture does not match the paired stock receiver device and configuration descriptors.");
    }

    private static int FindHidReportLength(ReadOnlySpan<byte> configuration, byte interfaceNumber)
    {
        int currentInterface = -1;
        for (var offset = 0; offset < configuration.Length;)
        {
            var length = configuration[offset];
            if (length < 2 || offset + length > configuration.Length)
                break;
            var descriptor = configuration.Slice(offset, length);
            if (descriptor[1] == 4 && length >= 9)
                currentInterface = descriptor[2];
            if (currentInterface == interfaceNumber && length == 9 && descriptor[1] == 0x21 &&
                descriptor[5] == 1 && descriptor[6] == 0x22)
                return offset + 7;
            offset += length;
        }
        throw new InvalidDataException("No single-report HID descriptor was found for receiver interface 2.");
    }

    internal sealed record DescriptorPlan(string StockApplicationSha256, byte UsbInterface, byte BatteryReportId,
        string ConfigurationReportLengthAddress, string ConfigurationDescriptorHex, string ReportDescriptorHex, string Status);
}
