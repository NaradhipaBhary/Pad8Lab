using System.Security.Cryptography;
using Pad8Lab.Core.Profiles;

namespace HardwareCheck;

internal static class FirmwareAnalysis
{
    private const int VendorHeaderLength = 28;
    private const int MaxImageLength = 1024 * 1024;
    private const int ImageBase = 0x6000;

    // Published fixed-output SHA-256 pins in jgus-org/8bitdo-2c-re-flake, flake.nix.
    private static readonly (string Device, string Version, string Hash)[] VendorImages =
    [
        ("Controller", "1.06", "9/iwKd3yY4mIVr6ES/017lG3sxlWzOha71OGOnwP+M4="),
        ("Controller", "1.09", "hzSeYDu5LWrp/23vtvMrEN4vLTJS/k5EL6eZP5gvKlo="),
        ("Receiver", "1.00", "oqH5wjw9kGiAA7po193U/p06rRseRAITKV5DVOcfdW0="),
        ("Receiver", "1.03", "5t0lZeIA5kfkeYL0LriOyumdNKseGrIBi0mizl+Rodk="),
    ];

    private static readonly (string Version, string Hash)[] ReceiverApplications =
    [
        ("1.00", "2ea433cdf95b42e89c5276e1f39722a47f91c10fe0eb9b199cdeaedd532bc46f"),
        ("1.03", "15caaa7c705629c768dc7c22417abf047cb06b499376c5c8b8fe14c0f606028c"),
    ];

    public static Report Inspect(string path)
    {
        var data = ReadImage(path);
        var digest = SHA256.HashData(data);
        var hash = Convert.ToHexStringLower(digest);
        var base64Hash = Convert.ToBase64String(digest);
        var vendor = VendorImages.FirstOrDefault(image => image.Hash == base64Hash);
        if (vendor.Hash is not null)
        {
            var payload = data.AsSpan(VendorHeaderLength);
            return new(data.Length, hash, "Vendor update container", vendor.Device, vendor.Version,
                Hash(payload), InspectStock(payload, vendor.Device, vendor.Version));
        }

        var receiver = ReceiverApplications.FirstOrDefault(image => image.Hash == hash);
        if (receiver.Hash is not null)
            return new(data.Length, hash, "Stock receiver app", "Receiver", receiver.Version,
                hash, InspectStock(data, "Receiver", receiver.Version));

        var layout = U2cWireless.Layout;
        if (data.Length == layout.FlashSize || data.Length == layout.AppSize || data.Length == layout.BankASize)
        {
            var fullFlash = data.Length == layout.FlashSize;
            var code = fullFlash ? data[layout.Base..layout.AppEnd] : data;
            var state = U2cWireless.Profile.State(code);
            if (state.Known)
            {
                var payload = code.AsSpan(0, layout.BankASize);
                var stock = state.Recipes.Count == 0;
                return new(data.Length, hash, fullFlash ? "Controller flash with recognized app" : "Recognized controller app",
                    "Controller", "1.09", Hash(payload), stock ? InspectStock(payload, "Controller", "1.09") : null);
            }
        }
        return new(data.Length, hash, "Unrecognized", null, null, null);
    }

    public static byte[] LoadStockReceiver100(string path)
    {
        var data = ReadImage(path);
        var container = VendorImages.Single(image => image.Device == "Receiver" && image.Version == "1.00");
        if (Convert.ToBase64String(SHA256.HashData(data)) == container.Hash)
            data = data[VendorHeaderLength..];

        var application = ReceiverApplications.Single(image => image.Version == "1.00");
        if (Hash(data) != application.Hash)
            throw new ArgumentException("Expected the exact stock receiver 1.00 container or application.");
        return data;
    }

    private static byte[] ReadImage(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > MaxImageLength)
            throw new ArgumentException($"Expected a local firmware image from 1 to {MaxImageLength} bytes.");
        var data = new byte[(int)file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static StockEvidence InspectStock(ReadOnlySpan<byte> payload, string device, string version)
    {
        var wired = Find(payload, "0904000002FF5D01");
        var xusb10 = Find(payload, "5855534231300000");
        var xusb20 = Find(payload, "5855534232300000");
        var checks = new List<RangeCheck>();
        if (device == "Receiver")
        {
            checks.Add(Check(payload, "Upstream 1.03 RF/USB trampoline", 0x74BE, Convert.FromHexString("10A3B344")));
            checks.Add(Check(payload, "Upstream 1.03 shim region", 0x8350, new byte[24]));
        }
        if (device == "Controller" && version == "1.09")
        {
            checks.Add(Check(payload, "Upstream 1.09 RF packing trampoline", 0xC8F0, Convert.FromHexString("11080450")));
            checks.Add(Check(payload, "Upstream 1.09 shim region", 0x18280, new byte[40]));
            checks.Add(Check(payload, "Battery Level UUID and candidate backing pointer", 0x17864,
                Convert.FromHexString("F4730100042E8400")));
        }

        return new(wired, xusb10, xusb20, $"0x{Crc32(payload):X8}", checks);
    }

    private static string[] Find(ReadOnlySpan<byte> payload, string pattern)
    {
        var needle = Convert.FromHexString(pattern);
        var addresses = new List<string>();
        for (var offset = 0; offset <= payload.Length - needle.Length;)
        {
            var index = payload[offset..].IndexOf(needle);
            if (index < 0)
                break;
            offset += index;
            addresses.Add($"0x{ImageBase + offset:X}");
            offset++;
        }
        return addresses.ToArray();
    }

    private static RangeCheck Check(ReadOnlySpan<byte> payload, string label, int address, byte[] expected)
    {
        var offset = address - ImageBase;
        var inRange = offset >= 0 && offset <= payload.Length - expected.Length;
        var matches = inRange && payload.Slice(offset, expected.Length).SequenceEqual(expected);
        var overlappingTweaks = label.StartsWith("Upstream 1.09", StringComparison.Ordinal)
            ? U2cWireless.Profile.Primary.Catalog.All.Values
                .Where(recipe => recipe.Edits.Any(edit => edit.Addr < address + expected.Length &&
                    address < edit.Addr + edit.Size))
                .Select(recipe => recipe.Key).Order().ToArray()
            : [];
        return new(label, $"0x{address:X}", expected.Length, matches, overlappingTweaks);
    }

    // CRC-32/ISO-HDLC, used here to compare stock payload residues. No checksum is rewritten.
    private static uint Crc32(ReadOnlySpan<byte> payload)
    {
        var crc = uint.MaxValue;
        foreach (var value in payload)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xEDB88320u : 0);
        }
        return ~crc;
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal sealed record Report(int Length, string Sha256, string Kind, string? Device,
        string? Version, string? ApplicationSha256, StockEvidence? Evidence = null);

    internal sealed record StockEvidence(string[] WiredInterfaceSignatures, string[] Xusb10Signatures,
        string[] Xusb20Signatures, string PayloadCrc32, IReadOnlyList<RangeCheck> ReferenceChecks);

    internal sealed record RangeCheck(string Label, string Address, int Length, bool Matches, string[] OverlappingTweaks);
}
