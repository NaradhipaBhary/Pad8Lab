using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Pad8Lab.Core.Battery;

namespace Pad8Lab.Core.Hid;

/// <summary>Reads the HID Generic Device Controls Battery Strength usage from target collections.</summary>
public static class HidBattery
{
    private const string Source = "HID Battery Strength";
    private const ushort UsagePage = 0x06;
    private const ushort Usage = 0x20;

    public static async Task<IReadOnlyList<BatteryReading>> ProbeAsync(
        DeviceInfo device, bool capabilitiesOnly, CancellationToken cancellationToken)
    {
        var label = Describe(device);
        using var metadata = Open(device.Path, 0);
        if (metadata.IsInvalid || !Native.HidD_GetPreparsedData(metadata.DangerousGetHandle(), out var preparsed))
            return [new(Source, label, BatteryStatus.Error, Detail: $"HID metadata error {Marshal.GetLastWin32Error()}")];

        try
        {
            var caps = new Native.HIDP_CAPS { Reserved = new ushort[17] };
            var status = Native.HidP_GetCaps(preparsed, ref caps);
            if (status != Native.HIDP_STATUS_SUCCESS)
                return [new(Source, label, BatteryStatus.Error, Detail: $"HidP_GetCaps 0x{status:X8}")];

            var readings = new List<BatteryReading>();
            var features = GetFields(ReportType.Feature, caps.NumberFeatureValueCaps, preparsed);
            var inputs = GetFields(ReportType.Input, caps.NumberInputValueCaps, preparsed);
            if (features.Length == 0 && inputs.Length == 0)
                return [new(Source, label, BatteryStatus.Unsupported,
                    Detail: $"Usage 0006:0020 is absent. Report bytes (in/out/feature): " +
                            $"{caps.InputReportByteLength}/{caps.OutputReportByteLength}/{caps.FeatureReportByteLength}")];

            if (capabilitiesOnly)
            {
                readings.AddRange(features.Select(field => DescribeField(label, ReportType.Feature, field)));
                readings.AddRange(inputs.Select(field => DescribeField(label, ReportType.Input, field)));
                return readings;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (features.Length != 0)
            {
                using var handle = Open(device.Path, Native.GENERIC_READ);
                if (handle.IsInvalid)
                    readings.Add(new(Source, label, BatteryStatus.Error, Detail: $"Opening feature collection: Win32 error {Marshal.GetLastWin32Error()}"));
                else
                    readings.AddRange(ReadFeatures(handle, label, caps.FeatureReportByteLength, features, preparsed));
            }

            if (inputs.Length != 0)
                readings.AddRange(await ReadInputsAsync(device.Path, label, caps.InputReportByteLength,
                    inputs, preparsed, cancellationToken));
            return readings;
        }
        finally
        {
            Native.HidD_FreePreparsedData(preparsed);
        }
    }

    public static string Describe(DeviceInfo device) =>
        $"{device.Vendor:X4}:{device.Product:X4} {device.UsagePage:X4}:{device.Usage:X4} {device.Path}";

    private static ValueCaps[] GetFields(ReportType type, ushort count, IntPtr preparsed)
    {
        if (count == 0)
            return [];
        var fields = new ValueCaps[count];
        var result = HidP_GetSpecificValueCaps(type, UsagePage, 0, Usage, fields, ref count, preparsed);
        return result == Native.HIDP_STATUS_SUCCESS ? fields[..count] : [];
    }

    private static IEnumerable<BatteryReading> ReadFeatures(SafeFileHandle handle, string label,
        int size, ValueCaps[] fields, IntPtr preparsed)
    {
        if (size == 0)
        {
            yield return new(Source, label, BatteryStatus.Error, Detail: "Feature report length is zero");
            yield break;
        }

        foreach (var group in fields.GroupBy(field => field.ReportId))
        {
            var report = new byte[size];
            report[0] = group.Key;
            if (!HidD_GetFeature(handle, report, (uint)report.Length))
            {
                yield return new(Source, label, BatteryStatus.Error,
                    Detail: $"Feature report 0x{group.Key:X2}: Win32 error {Marshal.GetLastWin32Error()}");
                continue;
            }

            foreach (var field in group)
                yield return Decode(label, ReportType.Feature, field, report, preparsed);
        }
    }

    private static async Task<IReadOnlyList<BatteryReading>> ReadInputsAsync(string path, string label,
        int size, ValueCaps[] fields, IntPtr preparsed, CancellationToken cancellationToken)
    {
        if (size == 0)
            return [new(Source, label, BatteryStatus.Error, Detail: "Input report length is zero")];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(350));
        using var handle = Open(path, Native.GENERIC_READ, Native.FILE_FLAG_OVERLAPPED);
        if (handle.IsInvalid)
            return [new(Source, label, BatteryStatus.Error, Detail: $"Opening input collection: Win32 error {Marshal.GetLastWin32Error()}")];

        var readings = new List<BatteryReading>();
        var pending = fields.GroupBy(field => field.ReportId).ToDictionary(group => group.Key, group => group.ToArray());
        var buffer = new byte[size];
        try
        {
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
            while (pending.Count != 0)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(), timeout.Token);
                if (count == 0)
                {
                    readings.Add(new(Source, label, BatteryStatus.Disconnected, Detail: "HID input stream closed"));
                    return readings;
                }
                if (count != size || !pending.Remove(buffer[0], out var matching))
                    continue;
                foreach (var field in matching)
                    readings.Add(Decode(label, ReportType.Input, field, buffer, preparsed));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (var id in pending.Keys.Order())
                readings.Add(new(Source, label, BatteryStatus.Unknown, Detail: $"No input report 0x{id:X2} during the 350 ms sample"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            readings.Add(new(Source, label, BatteryStatus.Error, Detail: e.Message));
        }
        return readings;
    }

    private static BatteryReading Decode(string label, ReportType type, ValueCaps field, byte[] report, IntPtr preparsed)
    {
        if (report[0] != field.ReportId)
            return new(Source, label, BatteryStatus.Error, Detail: $"Unexpected report ID 0x{report[0]:X2}");
        if (!IsScalar(field))
            return new(Source, label, BatteryStatus.Unsupported, Detail: "Battery usage is a value array");

        var status = HidP_GetUsageValue(type, UsagePage, field.LinkCollection, Usage, out var raw,
            preparsed, report, (uint)report.Length);
        if (status != Native.HIDP_STATUS_SUCCESS)
            return new(Source, label, BatteryStatus.Error, Detail: $"HidP_GetUsageValue 0x{status:X8}");

        var detail = $"{type} 0x{field.ReportId:X2}, raw {raw}, range {field.LogicalMinimum}–{field.LogicalMaximum}";
        if (!BatteryReading.TryNormalizeHid(raw, field.LogicalMinimum, field.LogicalMaximum,
                field.BitSize, field.HasNull != 0, out var percentage))
            return new(Source, label, BatteryStatus.Error, Detail: detail);
        return new(Source, label, percentage is null ? BatteryStatus.Unknown : BatteryStatus.Valid,
            Percentage: percentage, Detail: detail);
    }

    private static BatteryReading DescribeField(string label, ReportType type, ValueCaps field) =>
        new(Source, label, IsScalar(field) ? BatteryStatus.Unknown : BatteryStatus.Unsupported,
            Detail: $"{type} 0x{field.ReportId:X2}, range {field.LogicalMinimum}–{field.LogicalMaximum}, " +
                    $"{field.BitSize} bits, null allowed: {field.HasNull != 0}, capability only");

    // Ranges assign one usage per field. A repeated single usage with count > 1 is a value array.
    private static bool IsScalar(ValueCaps field) => field.IsRange != 0 || field.ReportCount == 1;

    private static SafeFileHandle Open(string path, uint access, uint flags = 0) =>
        new(Native.CreateFile(path, access, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, flags, IntPtr.Zero), ownsHandle: true);

    private enum ReportType { Input = 0, Feature = 2 }

    // hidpi.h: fixed 72-byte HIDP_VALUE_CAPS, with the one-byte BOOLEAN fields represented as bytes.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct ValueCaps
    {
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(6)] public ushort LinkCollection;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(16)] public byte HasNull;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] public ushort ReportCount;
        [FieldOffset(40)] public int LogicalMinimum;
        [FieldOffset(44)] public int LogicalMaximum;
    }

    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetSpecificValueCaps(ReportType reportType, ushort usagePage, ushort linkCollection,
        ushort usage, [Out] ValueCaps[] valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetUsageValue(ReportType reportType, ushort usagePage, ushort linkCollection,
        ushort usage, out uint value, IntPtr preparsedData, byte[] report, uint reportLength);

    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] report, uint reportLength);
}
