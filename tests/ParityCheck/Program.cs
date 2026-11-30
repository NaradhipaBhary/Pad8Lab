using System.Security.Cryptography;
using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Profiles;

// checks the C# firmware builder against the image the original Python core produced for the same controller
var stockApp = args.Length > 0 && args[0] == "--stock-app";
var operands = stockApp ? args[1..] : args;
if (operands.Length < 1)
{
    Console.Error.WriteLine("usage: ParityCheck <backup.bin> [expected.bin] [bt_xbox,bt_rumble,ble_interval]");
    Console.Error.WriteLine("       ParityCheck --stock-app <bank-a.bin> [expected.bin] [bt_xbox,bt_rumble,ble_interval]");
    return 2;
}

// sha256 of the app area the validated Python core built from a stock 1.09 backup
const string ExpectedSha256 = "aa63a987cdfb377c2ed8b6835aca73ed6265e6ff9ca689f7331b0d352c68ea45";
const int ExpectedSize = 77824;

var profile = U2cWireless.Profile;
var layout = profile.Layout;
var catalog = profile.Primary.Catalog;

var input = File.ReadAllBytes(operands[0]);
if (input.Length != (stockApp ? layout.BankASize : layout.FlashSize))
{
    Console.Error.WriteLine($"not a {(stockApp ? "bank A payload" : "full backup")}: {input.Length} bytes");
    return 2;
}

var stock = stockApp ? input : input[layout.Base..(layout.Base + layout.BankASize)];
var keys = (operands.Length > 2 ? operands[2] : "bt_xbox,bt_rumble,ble_interval")
    .Split(',', StringSplitOptions.RemoveEmptyEntries);

byte[] built;
try
{
    built = catalog.Build(stock, keys);
}
catch (RecipeException e)
{
    Console.Error.WriteLine($"the builder refused the stock application: {e.Message}");
    return 1;
}

var ok = true;
void Check(bool condition, string message)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
    ok &= condition;
}

Check(stock.Length == layout.BankASize, $"stock bank A is {stock.Length} bytes");
Check(Convert.ToHexString(SHA256.HashData(stock)).ToLowerInvariant() == U2cWireless.StockSha256,
    $"stock bank A matches {U2cWireless.StockSha256}");

var builtSha = Convert.ToHexString(SHA256.HashData(built)).ToLowerInvariant();
Check(built.Length == ExpectedSize, $"built image is {built.Length} bytes (expected {ExpectedSize})");
Check(builtSha == ExpectedSha256, $"built sha256 {builtSha}");

// an expected image from the Python core can be compared byte for byte
if (operands.Length > 1)
{
    var expected = File.ReadAllBytes(operands[1]);
    var expectedSha = Convert.ToHexString(SHA256.HashData(expected)).ToLowerInvariant();
    Check(built.Length == expected.Length, $"expected image is {expected.Length} bytes");
    Check(builtSha == expectedSha, $"expected sha256 {expectedSha}");
    if (built.Length == expected.Length)
    {
        var first = Enumerable.Range(0, built.Length).FirstOrDefault(i => built[i] != expected[i], -1);
        Check(first < 0, first < 0 ? "built image is byte-for-byte identical" : $"first difference at 0x{first:x}");
    }
}

var builtState = catalog.Identify(built);
Check(builtState.Known, "built image is recognised");
Check(string.Join(",", builtState.Recipes) == "ble_interval,bt_rumble,bt_xbox",
    $"built image has {string.Join(", ", builtState.Recipes)}");

var stockState = catalog.Identify(stock);
Check(stockState.Known && stockState.Recipes.Count == 0, "stock bank A is recognised as original 1.09");

// the guide must stay out of the registry, or the GUI would offer a placeholder model
var template = TemplateProfile.Create();
Check(ProfileRegistry.Default.Profiles.All(p => p.Id != template.Id), "template profile stays unregistered");

Console.WriteLine(ok ? "PARITY OK" : "PARITY FAILED");
return ok ? 0 : 1;
