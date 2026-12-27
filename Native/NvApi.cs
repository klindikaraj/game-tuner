using System.Runtime.InteropServices;
using System.Text;

namespace GameTuner.Native;

/// <summary>Digital Vibrance. Funzioni NVIDIA non documentate: ogni errore diventa null/false, mai un crash.</summary>
static unsafe class NvApi
{
    [StructLayout(LayoutKind.Sequential)]
    struct DvcInfoEx { public uint Version; public int Current, Min, Max, Default; }

    const uint DvcVersion = 20 | (1 << 16); // dimensione struct | versione 1

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr QueryInterface(uint id);

    static readonly Lazy<bool> Ready = new(() =>
    {
        try
        {
            var init = (delegate* unmanaged[Cdecl]<int>)QueryInterface(0x0150E828);
            return init != null && init() == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    });

    static bool TryRead(string gdiName, out IntPtr handle, out DvcInfoEx info)
    {
        handle = 0;
        info = new DvcInfoEx { Version = DvcVersion };
        if (!Ready.Value) return false;

        var getHandle = (delegate* unmanaged[Cdecl]<byte*, IntPtr*, int>)QueryInterface(0x35C29134);
        var getDvc = (delegate* unmanaged[Cdecl]<IntPtr, uint, DvcInfoEx*, int>)QueryInterface(0x0E45002D);
        if (getHandle == null || getDvc == null) return false;

        fixed (byte* name = Encoding.ASCII.GetBytes(gdiName + "\0"))
        fixed (IntPtr* h = &handle)
        fixed (DvcInfoEx* i = &info)
            return getHandle(name, h) == 0 && getDvc(*h, 0, i) == 0
                && i->Min < i->Max && i->Current >= i->Min && i->Current <= i->Max;
    }

    public static DvcInfo? Read(string gdiName) =>
        TryRead(gdiName, out _, out var i) ? new DvcInfo(i.Current, i.Min, i.Max, i.Default) : null;

    public static bool Write(string gdiName, int level)
    {
        if (!TryRead(gdiName, out var handle, out var info) || level < info.Min || level > info.Max) return false;
        var set = (delegate* unmanaged[Cdecl]<IntPtr, uint, DvcInfoEx*, int>)QueryInterface(0x4A82C2B1);
        if (set == null) return false;
        info.Current = level;
        return set(handle, 0, &info) == 0;
    }
}
