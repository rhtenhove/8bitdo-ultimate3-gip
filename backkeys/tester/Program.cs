using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class P
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string p);
    [STAThread]
    static void Main(string[] a)
    {
        ApplicationConfiguration.Initialize();
        var f = new Form { Text = "bitdo_backkeys tester - keep focused, press back buttons", Width = 700, Height = 500, KeyPreview = true };
        var box = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 11), ScrollBars = ScrollBars.Vertical };
        f.Controls.Add(box);
        void L(string s) => box.AppendText($"{DateTime.Now:HH:mm:ss.fff} {s}\r\n");
        f.KeyDown += (_, e) => { L($"KeyDown {e.KeyCode} scan=0x{(MapScan(e)):X2}"); e.Handled = true; };
        f.KeyUp += (_, e) => L($"KeyUp   {e.KeyCode}");
        f.Shown += (_, _) => { var h = LoadLibraryW(a[0]); L(h == IntPtr.Zero ? $"LoadLibrary failed {Marshal.GetLastWin32Error()}" : $"loaded {a[0]}"); };
        Application.Run(f);
    }
    static int MapScan(KeyEventArgs e) => 0;
}
