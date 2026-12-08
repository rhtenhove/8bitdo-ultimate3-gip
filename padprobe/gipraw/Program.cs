using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Dumps raw packets from \\.\XboxGIP for N seconds to gipraw.log (dedupes identical consecutive packets).
class P
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string p, uint a, uint s, IntPtr sa, uint d, uint f, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inb, int inl, IntPtr outb, int outl, out int ret, IntPtr ov);
    static void Main(string[] args)
    {
        int secs = args.Length > 0 ? int.Parse(args[0]) : 10;
        var log = new StreamWriter(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "gipraw.log"), false) { AutoFlush = true };
        void L(string s) { var l = $"{DateTime.Now:HH:mm:ss.fff} {s}"; Console.WriteLine(l); log.WriteLine(l); }
        string path = args.Length > 1 ? args[1] : @"\\.\XboxGIP";
        var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) { L($"open RW failed err={Marshal.GetLastWin32Error()}"); h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }
        if (h.IsInvalid) { L($"open R failed err={Marshal.GetLastWin32Error()}"); return; }
        L("opened XboxGIP");
        // Ask the driver to replay device arrivals (known IOCTL used by GIP sniffers).
        bool ok = DeviceIoControl(h, 0x40001CD0, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        L($"reenumerate ioctl ok={ok} err={(ok ? 0 : Marshal.GetLastWin32Error())}");
        var fs = new FileStream(h, FileAccess.Read, 1, false);
        var t = new Thread(() =>
        {
            var buf = new byte[4096]; string last = null; int dup = 0;
            try
            {
                while (true)
                {
                    int n = fs.Read(buf, 0, buf.Length);
                    var hex = BitConverter.ToString(buf, 0, n);
                    if (hex == last) { dup++; continue; }
                    if (dup > 0) L($"   (x{dup} identical)");
                    dup = 0; last = hex;
                    L($"len={n} {hex}");
                }
            }
            catch (Exception e) { L("read ended: " + e.Message); }
        }) { IsBackground = true };
        t.Start();
        Thread.Sleep(secs * 1000);
        L("done");
    }
}
