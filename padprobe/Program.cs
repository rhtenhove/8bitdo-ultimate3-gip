using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Windows.Gaming.Input;

static class Program
{
    [STAThread]
    static void Main() { ApplicationConfiguration.Initialize(); Application.Run(new ProbeForm()); }
}

class ProbeForm : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct XGAMEPAD { public ushort wButtons; public byte bLeftTrigger, bRightTrigger; public short sThumbLX, sThumbLY, sThumbRX, sThumbRY; }
    [StructLayout(LayoutKind.Sequential)]
    struct XSTATE { public uint dwPacketNumber; public XGAMEPAD Gamepad; }
    [DllImport("xinput1_4.dll", EntryPoint = "#100")] static extern uint XInputGetStateEx(uint idx, out XSTATE s);

    readonly TextBox live = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Top, Height = 330, Font = new System.Drawing.Font("Consolas", 10), ScrollBars = ScrollBars.Vertical };
    readonly TextBox log = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 10), ScrollBars = ScrollBars.Vertical };
    readonly Timer timer = new() { Interval = 8 };
    readonly string logPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "probe.log");
    readonly Dictionary<string, string> prev = new();
    StreamWriter fileLog;

    public ProbeForm()
    {
        Text = "padprobe - press every button; close when done"; Width = 900; Height = 800;
        var btn = new Button { Text = "8BitDo test mode: OFF", Dock = DockStyle.Top, Height = 32 };
        btn.Click += (_, _) =>
        {
            if (btn.Text.EndsWith("OFF")) { Log("enable -> " + Bitdo.Enable(m => BeginInvoke(() => Log(m)))); btn.Text = "8BitDo test mode: ON"; }
            else { Bitdo.Disable(); Log("heartbeat stopped"); btn.Text = "8BitDo test mode: OFF"; }
        };
        Controls.Add(log); Controls.Add(live); Controls.Add(btn);
        fileLog = new StreamWriter(Path.GetFullPath(logPath), false) { AutoFlush = true };
        RawGameController.RawGameControllerAdded += (_, c) => Log($"RAW added: {Describe(c)}");
        Gamepad.GamepadAdded += (_, g) => Log("WGI Gamepad added");
        Aggregable.Log = m => BeginInvoke(() => Log("GIP " + m));
        Shown += (_, _) => GameInputProbe.Start(m => BeginInvoke(() => Log(m)));
        Shown += (_, _) => HidProbe.Start(m => BeginInvoke(() => Log(m)));
        Shown += (_, _) => { foreach (var (tag, g) in new[] { ("std", new Guid("082E402C-07DF-45E1-A5AB-A3127AF197B5")), ("alt", new Guid("332054CC-A34B-41D5-A34A-A6A6711EC4B3")) })
        {
            try { Windows.Gaming.Input.Custom.GameControllerFactoryManager.RegisterCustomFactoryForGipInterface(new GipFactory(tag, m => BeginInvoke(() => Log(m))), g); Log($"registered GIP factory {tag} {g}"); }
            catch (Exception ex) { Log($"GIP register {tag} failed: {ex.GetType().Name} {ex.Message}"); }
        } };
        timer.Tick += (_, _) => Poll();
        timer.Start();
        Log("started; log -> " + Path.GetFullPath(logPath));
    }

    static string Describe(RawGameController c)
    {
        var labels = Enumerable.Range(0, c.ButtonCount).Select(i => { try { return $"{i}:{c.GetButtonLabel(i)}"; } catch { return $"{i}:?"; } });
        return $"'{c.DisplayName}' VID={c.HardwareVendorId:X4} PID={c.HardwareProductId:X4} buttons={c.ButtonCount} axes={c.AxisCount} switches={c.SwitchCount} wireless={c.IsWireless}\n   labels: {string.Join(" ", labels)}";
    }

    void Log(string s)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
        log.AppendText(line.Replace("\n", "\r\n") + "\r\n");
        fileLog.WriteLine(line);
    }

    void Track(string key, string val)
    {
        if (!prev.TryGetValue(key, out var old) || old != val) { prev[key] = val; if (old != null) Log($"{key}: {old} -> {val}"); else Log($"{key} initial: {val}"); }
    }

    void Poll()
    {
        var sb = new StringBuilder();
        GameInputProbe.Poll();
        // XInput (Ex includes Guide = 0x0400)
        for (uint i = 0; i < 4; i++)
        {
            if (XInputGetStateEx(i, out var s) != 0) continue;
            var g = s.Gamepad;
            sb.AppendLine($"XInput[{i}] buttons=0x{g.wButtons:X4} LT={g.bLeftTrigger} RT={g.bRightTrigger}");
            Track($"XInput[{i}].wButtons", $"0x{g.wButtons:X4}");
        }
        // WGI Gamepad
        var pads = Gamepad.Gamepads;
        for (int i = 0; i < pads.Count; i++)
        {
            var r = pads[i].GetCurrentReading();
            sb.AppendLine($"WGI Gamepad[{i}] {r.Buttons}");
            Track($"WGI[{i}].Buttons", r.Buttons.ToString());
        }
        // RawGameController
        var raws = RawGameController.RawGameControllers;
        for (int i = 0; i < raws.Count; i++)
        {
            var c = raws[i];
            var b = new bool[c.ButtonCount]; var sw = new GameControllerSwitchPosition[c.SwitchCount]; var ax = new double[c.AxisCount];
            c.GetCurrentReading(b, sw, ax);
            var pressed = string.Join(",", Enumerable.Range(0, b.Length).Where(k => b[k]));
            sb.AppendLine($"RAW[{i}] {c.DisplayName} ({c.ButtonCount}b/{c.AxisCount}a/{c.SwitchCount}s)");
            sb.AppendLine($"   pressed=[{pressed}] switches=[{string.Join(",", sw)}]");
            sb.AppendLine($"   axes=[{string.Join(" ", ax.Select(a => a.ToString("0.00")))}]");
            Track($"RAW[{i}].pressed", $"[{pressed}]");
            Track($"RAW[{i}].switches", $"[{string.Join(",", sw)}]");
            //Track($"RAW[{i}].axes", $"[{string.Join(" ", ax.Select(a => a.ToString("0.0")))}]");
        }
        sb.AppendLine(); sb.AppendLine("Press each extra button a few times, one at a time. Close the window when done.");
        live.Text = sb.ToString();
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { fileLog.Dispose(); base.OnFormClosed(e); }
}
