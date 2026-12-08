using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Tear-off implementing the undocumented WGI.Custom IAggregableInspectable {06e58977-7684-4dc5-bad1-cda52a4aa06d}:
// IInspectable + one method HRESULT SetOuter(IInspectable* outer). Slots 0-5 forward to the CsWinRT CCW.
static unsafe class Aggregable
{
    public static readonly Guid IID = new("06e58977-7684-4dc5-bad1-cda52a4aa06d");
    public static Action<string> Log = _ => { };
    struct TearOff { public IntPtr Vtbl; public IntPtr Inner; }
    static readonly IntPtr vtbl = Build();

    static IntPtr Build()
    {
        var v = (IntPtr*)NativeMemory.AllocZeroed(7, (nuint)IntPtr.Size);
        v[0] = (IntPtr)(delegate* unmanaged<TearOff*, Guid*, IntPtr*, int>)&QI;
        v[1] = (IntPtr)(delegate* unmanaged<TearOff*, uint>)&AddRef;
        v[2] = (IntPtr)(delegate* unmanaged<TearOff*, uint>)&Release;
        v[3] = (IntPtr)(delegate* unmanaged<TearOff*, uint*, Guid**, int>)&GetIids;
        v[4] = (IntPtr)(delegate* unmanaged<TearOff*, IntPtr*, int>)&GetRuntimeClassName;
        v[5] = (IntPtr)(delegate* unmanaged<TearOff*, int*, int>)&GetTrustLevel;
        v[6] = (IntPtr)(delegate* unmanaged<TearOff*, IntPtr, int>)&SetOuter;
        return (IntPtr)v;
    }

    /// <param name="inner">IInspectable* of the managed CCW (not AddRef'd by us; tear-off lives as long as the CCW is used).</param>
    public static IntPtr Create(IntPtr inner)
    {
        var t = (TearOff*)NativeMemory.Alloc((nuint)sizeof(TearOff));
        t->Vtbl = vtbl; t->Inner = inner;
        Marshal.AddRef(inner);
        return (IntPtr)t;
    }

    static IntPtr* V(TearOff* t) => *(IntPtr**)t->Inner;
    [UnmanagedCallersOnly] static int QI(TearOff* t, Guid* iid, IntPtr* ppv) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)V(t)[0])(t->Inner, iid, ppv);
    [UnmanagedCallersOnly] static uint AddRef(TearOff* t) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(t)[1])(t->Inner);
    [UnmanagedCallersOnly] static uint Release(TearOff* t) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(t)[2])(t->Inner);
    [UnmanagedCallersOnly] static int GetIids(TearOff* t, uint* c, Guid** ids) => ((delegate* unmanaged[Stdcall]<IntPtr, uint*, Guid**, int>)V(t)[3])(t->Inner, c, ids);
    [UnmanagedCallersOnly] static int GetRuntimeClassName(TearOff* t, IntPtr* n) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)V(t)[4])(t->Inner, n);
    [UnmanagedCallersOnly] static int GetTrustLevel(TearOff* t, int* l) => ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)V(t)[5])(t->Inner, l);
    [UnmanagedCallersOnly] static int SetOuter(TearOff* t, IntPtr outer) { try { Log($"SetOuter({outer:X})"); } catch { } return 0; }
}
