using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Reads raw HID input reports from any 8BitDo (VID 2DC8) HID collection, incl. Bluetooth LE.
static class HidProbe
{
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid cls, string dev, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string dev, char[] buf, int len, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string p, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, char[] buf, int len);
    [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS { public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved; public ushort a, b, c, d, e, f, g, h, i, j; }
    static Guid HID = new("4D1E55B2-F16F-11CF-88CB-001111000030");
    static readonly HashSet<string> open = new(StringComparer.OrdinalIgnoreCase);

    public static void Start(Action<string> log) => new Thread(() => { while (true) { try { Scan(log); } catch (Exception e) { log("HID scan error " + e.Message); } Thread.Sleep(2000); } }) { IsBackground = true }.Start();

    static void Scan(Action<string> log)
    {
        CM_Get_Device_Interface_List_SizeW(out int len, ref HID, null, 0);
        var buf = new char[len]; CM_Get_Device_Interface_ListW(ref HID, null, buf, len, 0);
        foreach (var path in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = path.ToLowerInvariant();
            if (!(p.Contains("vid_2dc8") || p.Contains("vid&022dc8") || p.Contains("vid_045e&pid_02ff")) || open.Contains(path)) continue;
            var h = CreateFileW(path, 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) { open.Add(path); log($"HID cannot open ({Marshal.GetLastWin32Error()}): {path}"); continue; }
            HidD_GetPreparsedData(h, out var pp); HidP_GetCaps(pp, out var caps); HidD_FreePreparsedData(pp);
            var name = new char[128]; HidD_GetProductString(h, name, 256);
            string tag = $"HID[{new string(name).TrimEnd('\0')} up={caps.UsagePage:X2}/{caps.Usage:X2}]";
            open.Add(path);
            log($"{tag} opened inLen={caps.InputReportByteLength} outLen={caps.OutputReportByteLength} featLen={caps.FeatureReportByteLength} path={path}");
            if (caps.InputReportByteLength == 0) continue;
            new Thread(() => Read(h, caps.InputReportByteLength, tag, path, log)) { IsBackground = true }.Start();
        }
    }

    static void Read(SafeFileHandle h, int n, string tag, string path, Action<string> log)
    {
        var fs = new FileStream(h, FileAccess.Read, n, false);
        var last = new Dictionary<byte, byte[]>();
        var b = new byte[n];
        try
        {
            while (true)
            {
                int r = fs.Read(b, 0, n); if (r <= 0) break;
                var cur = b.AsSpan(0, r).ToArray();
                last.TryGetValue(cur[0], out var prev); prev ??= Array.Empty<byte>();
                if (cur.AsSpan().SequenceEqual(prev)) continue;
                var diff = new System.Text.StringBuilder();
                for (int i = 0; i < cur.Length; i++) if (i >= prev.Length || cur[i] != prev[i]) diff.Append($" [{i}]={cur[i]:X2}");
                last[cur[0]] = cur;
                log($"{tag} IN {BitConverter.ToString(cur)}  changed:{diff}");
            }
        }
        catch (Exception e) { log($"{tag} read ended: {e.Message}"); }
        lock (open) open.Remove(path);
    }
}
