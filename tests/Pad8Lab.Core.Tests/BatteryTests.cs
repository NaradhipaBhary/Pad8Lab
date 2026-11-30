using Pad8Lab.Core.Battery;
using Pad8Lab.Core.Hid;

namespace Pad8Lab.Core.Tests;

public sealed class BatteryTests
{
    [Theory]
    [InlineData(0, 1, 3, BatteryStatus.Wired, null)]
    [InlineData(0, 0, 3, BatteryStatus.Disconnected, null)]
    [InlineData(1167, 0, 0, BatteryStatus.Disconnected, null)]
    [InlineData(5, 3, 3, BatteryStatus.Error, null)]
    [InlineData(0, 0xFF, 3, BatteryStatus.Unknown, null)]
    [InlineData(0, 7, 3, BatteryStatus.Unknown, null)]
    [InlineData(0, 3, 4, BatteryStatus.Unknown, null)]
    [InlineData(0, 3, 0, BatteryStatus.Valid, "Empty")]
    [InlineData(0, 2, 1, BatteryStatus.Valid, "Low")]
    [InlineData(0, 3, 2, BatteryStatus.Valid, "Medium")]
    [InlineData(0, 3, 3, BatteryStatus.Valid, "Full")]
    public void XInputOnlyPublishesLevelsForKnownWirelessTypes(
        uint result, byte type, byte level, BatteryStatus status, string? expectedLevel)
    {
        var reading = BatteryReading.FromXInput(0, result, type, level);

        Assert.Equal(status, reading.Status);
        Assert.Equal(expectedLevel, reading.Level);
        Assert.Null(reading.Percentage);
    }

    [Theory]
    [InlineData(0, 0, 100, 8, true, true, 0d)]
    [InlineData(100, 0, 100, 8, true, true, 100d)]
    [InlineData(255, 0, 100, 8, true, true, null)]
    [InlineData(101, 0, 100, 8, false, false, null)]
    [InlineData(0x80, -128, 127, 8, false, true, 0d)]
    [InlineData(127, -128, 127, 8, false, true, 100d)]
    [InlineData(128, 0, 255, 8, false, true, 50.19607843137255)]
    [InlineData(0, 0, 0, 8, true, false, null)]
    [InlineData(0x100, 0, 100, 8, true, false, null)]
    public void HidNormalizesTheDeclaredLogicalRange(
        uint value, int min, int max, int bits, bool hasNull, bool valid, double? percent)
    {
        Assert.Equal(valid, BatteryReading.TryNormalizeHid(value, min, max, bits, hasNull, out var actual));
        Assert.Equal(percent, actual);
    }

    [Fact]
    public void IdentityRequiresTheExpectedReplyAndDecodesReceiverVersion()
    {
        var reply = Convert.FromHexString("0222640000001c30");
        var identity = Assert.IsType<Ultimate2CIdentity>(Ultimate2CIdentity.Parse(reply));
        Assert.Equal(0x301C, identity.InternalProductId);
        Assert.Equal(100, identity.VersionHundredths);
        Assert.Equal("1.00", identity.FirmwareVersion);

        Assert.Null(Ultimate2CIdentity.Parse(reply[..7]));
        reply[1] = 0x05;
        Assert.Null(Ultimate2CIdentity.Parse(reply));
        reply[1] = 0x22;
        reply[0] = 0x81;
        Assert.Null(Ultimate2CIdentity.Parse(reply));
        reply[0] = 0x02;
        reply[6] = 0x08;
        Assert.Null(Ultimate2CIdentity.Parse(reply));
    }

    [Fact]
    public void WindowsGamingInputCapacityPreservesZeroWithoutInventingAReading()
    {
        Assert.Equal(0d, BatteryReading.CapacityPercentage(0, 600));
        Assert.Equal(67d, BatteryReading.CapacityPercentage(402, 600));
        Assert.Null(BatteryReading.CapacityPercentage(601, 600));
        Assert.Null(BatteryReading.CapacityPercentage(0, 0));
        Assert.Null(BatteryReading.CapacityPercentage(null, 600));
        Assert.Null(BatteryReading.CapacityPercentage(-1, 600));
    }

    [Theory]
    [InlineData(0x2DC8, 0x310A, false, true)]
    [InlineData(0x2DC8, 0x310A, true, false)]
    [InlineData(0x2DC8, 0x301B, false, false)]
    [InlineData(0x045E, 0x028E, false, false)]
    public void AppliesTheWiredBatteryFallbackOnlyToTheObservedPresentation(
        ushort vendor, ushort product, bool isWireless, bool suppress)
    {
        Assert.Equal(suppress, Ultimate2CIdentity.IsUnverifiedWiredBattery(vendor, product, isWireless));
    }

    [Fact]
    public void IdentificationSendsOnlyTheSessionHelloAndAcceptsTheControllerReply()
    {
        using var channel = new IdentityChannel();
        var identity = Assert.IsType<Ultimate2CIdentity>(Ultimate2CIdentity.Query(channel));
        Assert.Equal("1.09", identity.FirmwareVersion);
        Assert.Equal(0x301B, identity.InternalProductId);
    }

    [Theory]
    [InlineData(0x310A, 0xFF7A, 1, 64, "", true)]
    [InlineData(0x301C, 0xFFA0, 1, 64, "", true)]
    [InlineData(0x310A, 0xFF7A, 2, 64, "", false)]
    [InlineData(0x310A, 0xFF7A, 1, 63, "", false)]
    [InlineData(0x310A, 0xFF7A, 1, 64, "Bluetooth", false)]
    [InlineData(0x301B, 0xFF7A, 1, 64, "", false)]
    public void TheHelloUsesOnlyKnownUsbHidCollections(
        ushort product, ushort usagePage, ushort usage, ushort outputLength, string transport, bool canQuery)
    {
        var device = new DeviceInfo(0x2DC8, product, usagePage, transport, "", "", 0)
        {
            Usage = usage,
            InputReportLength = 64,
            OutputReportLength = outputLength,
        };
        Assert.Equal(canQuery, Ultimate2CIdentity.CanQuery(device));
    }

    private sealed class IdentityChannel : IChannel
    {
        public byte[]? Xfer(byte[] report, double timeoutSeconds = 0.5, Func<byte[], bool>? accept = null)
        {
            Assert.Equal(64, report.Length);
            Assert.Equal(Convert.FromHexString("8105002101"), report[..5]);
            Assert.All(report[5..], value => Assert.Equal(0, value));
            var predicate = Assert.IsType<Func<byte[], bool>>(accept);
            Assert.False(predicate(Convert.FromHexString("02226D000000")));
            var reply = Convert.FromHexString("02226D0000001B3001");
            Assert.True(predicate(reply));
            return reply;
        }

        public void Dispose() { }
    }
}
