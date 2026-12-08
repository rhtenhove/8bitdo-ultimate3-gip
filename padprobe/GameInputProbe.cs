using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

// Minimal GameInput v3 (redist 3.1) interop via raw vtables.
static unsafe class GameInputProbe
{
    [DllImport("GameInputRedist.dll")] static extern int GameInputInitialize(in Guid riid, out IntPtr ppv);
    static readonly Guid IID_IGameInput = new("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");
    const uint KRaw = 0x1, KController = 0xE, KGamepad = 0x40000;
    static IntPtr gi;
    static readonly Dictionary<string, string> prev = new();
    static readonly HashSet<IntPtr> seenDev = new();
    static Action<string> log;

    static IntPtr* V(IntPtr o) => *(IntPtr**)o;
    static void Release(IntPtr o) { if (o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(o)[2])(o); }

    public static void Start(Action<string> l)
    {
        log = l;
        int hr = GameInputInitialize(IID_IGameInput, out gi);
        log($"GameInput init hr=0x{hr:X8}");
        if (hr < 0) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)V(gi)[16])(gi, 0x40 | 0x80 | 0x100); // EnableBackgroundInput|Guide|Share
        log("GameInput focus policy: background input enabled");
    }

    static IntPtr Current(uint kind)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)V(gi)[4])(gi, kind, IntPtr.Zero, &r);
        return hr < 0 ? IntPtr.Zero : r;
    }

    static void Track(string k, string v) { if (!prev.TryGetValue(k, out var o) || o != v) { prev[k] = v; log($"GI {k}: {v}"); } }

    static void DescribeDevice(IntPtr reading)
    {
        IntPtr dev;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)V(reading)[5])(reading, &dev);
        if (dev == IntPtr.Zero) return;
        if (seenDev.Add(dev))
        {
            byte* info;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)V(dev)[3])(dev, &info);
            if (hr >= 0)
            {
                ushort vid = *(ushort*)info, pid = *(ushort*)(info + 2);
                uint fam = *(uint*)(info + 92), kinds = *(uint*)(info + 96);
                string name = Marshal.PtrToStringUTF8(*(IntPtr*)(info + 128)) ?? "";
                string pnp = Marshal.PtrToStringUTF8(*(IntPtr*)(info + 136)) ?? "";
                uint nIn = *(uint*)(info + 224); var inInfo = *(uint**)(info + 232);
                var reps = string.Join(" ", Enumerable.Range(0, (int)nIn).Select(i => $"id={inInfo[i * 3 + 1]}/size={inInfo[i * 3 + 2]}"));
                log($"GI device {vid:X4}:{pid:X4} family={fam} supportedInput=0x{kinds:X} name='{name}' inputReports=[{reps}] pnp={pnp}");
            }
            else log($"GI GetDeviceInfo hr=0x{hr:X8}");
        }
        else Release(dev);
    }

    public static void Poll()
    {
        if (gi == IntPtr.Zero) return;
        var r = Current(KGamepad);
        if (r != IntPtr.Zero)
        {
            DescribeDevice(r);
            var st = stackalloc byte[28];
            ((delegate* unmanaged[Stdcall]<IntPtr, byte*, byte>)V(r)[18])(r, st);
            Track("gamepad.buttons", $"0x{*(uint*)st:X8}");
            Release(r);
        }
        r = Current(KController);
        if (r != IntPtr.Zero)
        {
            DescribeDevice(r);
            uint n = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(r)[8])(r);
            var b = stackalloc byte[(int)Math.Max(n, 1)];
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, uint>)V(r)[9])(r, n, b);
            var on = Enumerable.Range(0, (int)n).Where(i => b[i] != 0);
            uint ns = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(r)[10])(r);
            Track("controller.buttons", $"count={n} switches={ns} pressed=[{string.Join(",", on)}]");
            Release(r);
        }
        r = Current(KRaw);
        if (r != IntPtr.Zero)
        {
            DescribeDevice(r);
            IntPtr rep;
            byte ok = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, byte>)V(r)[20])(r, &rep);
            if (ok != 0 && rep != IntPtr.Zero)
            {
                uint* ri = stackalloc uint[3];
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, void>)V(rep)[4])(rep, ri);
                nuint size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)V(rep)[5])(rep);
                var data = new byte[(int)size];
                fixed (byte* d = data) ((delegate* unmanaged[Stdcall]<IntPtr, nuint, byte*, nuint>)V(rep)[6])(rep, size, d);
                Track($"raw.id{ri[1]}", BitConverter.ToString(data));
                Release(rep);
            }
            Release(r);
        }
    }
}
