using System;
using Windows.Gaming.Input;
using Windows.Gaming.Input.Custom;

class GipFactory : ICustomGameControllerFactory
{
    readonly string tag; readonly Action<string> log;
    public GipFactory(string tag, Action<string> log) { this.tag = tag; this.log = log; }
    public object CreateGameController(IGameControllerProvider provider)
    {
        string info = provider.ToString();
        try { info = $"VID={provider.HardwareVendorId:X4} PID={provider.HardwareProductId:X4} fw={provider.FirmwareVersionInfo.Major}.{provider.FirmwareVersionInfo.Minor} connected={provider.IsConnected}"; } catch (Exception e) { info += " " + e.Message; }
        log($"GIP[{tag}] CreateGameController {info}");
        try { Bitdo.Provider = WinRT.CastExtensions.As<GipGameControllerProvider>(provider); log($"GIP[{tag}] got GipGameControllerProvider"); } catch (Exception e) { log($"GIP[{tag}] provider cast failed: {e.Message}"); }
        return new GipSink(tag, log);
    }
    public void OnGameControllerAdded(IGameController value) => log($"GIP[{tag}] added");
    public void OnGameControllerRemoved(IGameController value) => log($"GIP[{tag}] removed");
}

class GipSink : IGipGameControllerInputSink, System.Runtime.InteropServices.ICustomQueryInterface
{
    public System.Runtime.InteropServices.CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero; log($"GIP[{tag}] QI {iid}");
        if (iid == Aggregable.IID)
        {
            IntPtr insp = WinRT.MarshalInspectable<object>.FromManaged(this);
            ppv = Aggregable.Create(insp);
            WinRT.MarshalInspectable<object>.DisposeAbi(insp);
            return System.Runtime.InteropServices.CustomQueryInterfaceResult.Handled;
        }
        return System.Runtime.InteropServices.CustomQueryInterfaceResult.NotHandled;
    }
    readonly string tag; readonly Action<string> log; byte[] last = Array.Empty<byte>();
    public GipSink(string tag, Action<string> log) { this.tag = tag; this.log = log; }
    public void OnInputResumed(ulong t) => log($"GIP[{tag}] input resumed");
    public void OnInputSuspended(ulong t) => log($"GIP[{tag}] input suspended");
    public void OnKeyReceived(ulong t, byte keyCode, bool isPressed) => log($"GIP[{tag}] KEY code=0x{keyCode:X2} pressed={isPressed}");
    public void OnMessageReceived(ulong t, GipMessageClass messageClass, byte messageId, byte sequenceId, byte[] messageBuffer)
    {
        if (messageId == 0x12 && messageBuffer.Length >= 30 && messageBuffer[0] == 0x04) { Bitdo.OnVendor(messageBuffer, log); return; }
        log($"GIP[{tag}] MSG class={messageClass} id=0x{messageId:X2} seq={sequenceId} len={messageBuffer.Length} data={BitConverter.ToString(messageBuffer)}");
    }
    public void OnInputReceived(ulong t, byte reportId, byte[] buf)
    {
        if (buf.AsSpan().SequenceEqual(last)) return;
        var diff = new System.Text.StringBuilder();
        for (int i = 0; i < buf.Length; i++) if (i >= last.Length || buf[i] != last[i]) diff.Append($" [{i}]={buf[i]:X2}");
        last = (byte[])buf.Clone();
        log($"GIP[{tag}] IN id=0x{reportId:X2} len={buf.Length} {BitConverter.ToString(buf)}  changed:{diff}");
    }
}

static class Bitdo
{
    public static GipGameControllerProvider Provider;
    static System.Threading.Timer heartbeat;
    static string last;
    static byte[] Cmd(params byte[] head) { var b = new byte[60]; head.CopyTo(b, 0); return b; }
    public static string Send(byte[] payload)
    {
        if (Provider == null) return "no provider";
        try { Provider.SendMessage(GipMessageClass.Command, 0x13, payload); return "ok"; } catch (Exception e) { return e.Message; }
    }
    public static string Enable(Action<string> log)
    {
        var r = Send(Cmd(0x04, 0x07, 0x00, 0x01));
        heartbeat?.Dispose();
        heartbeat = new System.Threading.Timer(_ => { var h = Send(Cmd(0x04, 0x55)); if (h != "ok") log("heartbeat: " + h); }, null, 400, 400);
        return r;
    }
    public static void Disable() { heartbeat?.Dispose(); heartbeat = null; }
    public static void OnVendor(byte[] p, Action<string> log)
    {
        if (p[2] != 0x03) { log($"VENDOR 0x12 sub={p[2]:X2} {BitConverter.ToString(p, 0, 16)}"); return; }
        var m = (byte[])p.Clone(); m[7] &= 0xDF;
        var k = BitConverter.ToString(m, 6, 24);
        if (k == last) return; last = k;
        var names = new System.Collections.Generic.List<string>();
        if ((p[18] & 0x20) != 0) names.Add("L4");
        if ((p[19] & 0x40) != 0) names.Add("R4");
        if ((p[19] & 0x02) != 0) names.Add("PL");
        if ((p[19] & 0x04) != 0) names.Add("PR");
        if ((p[19] & 0x08) != 0) names.Add("Square");
        if ((p[18] & 0x01) != 0) names.Add("Star");
        if ((p[19] & 0x20) != 0) names.Add("Share");
        log($"VENDOR test-report back=[{string.Join(",", names)}] p[6..29]={k}");
    }
}
