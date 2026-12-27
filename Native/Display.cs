using System.Runtime.InteropServices;
using System.Text;

namespace GameTuner.Native;

/// <summary>Schermo reale. L'id è il percorso hardware del monitor, perché \\.\DISPLAYn può cambiare.</summary>
sealed unsafe class Display : IScreen
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfoEx
    {
        public int Size;
        public int L, T, R, B, WL, WT, WR, WB;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice dd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDCW(string? driver, string device, string? port, IntPtr mode);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, [In] ushort[] ramp);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte* pathBuf, ref uint modes, byte* modeBuf, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte* packet);

    static IEnumerable<DisplayDevice> Adapters()
    {
        for (uint i = 0; ; i++)
        {
            var d = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) yield break;
            if ((d.Flags & 1) != 0) yield return d; // collegato al desktop
        }
    }

    static string? HardwareId(string gdiName)
    {
        var d = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevicesW(gdiName, 0, ref d, 1) && d.Id.Length > 0 ? d.Id : null;
    }

    static DisplayDevice? Find(string id)
    {
        foreach (var a in Adapters())
            if (string.Equals(HardwareId(a.Name), id, StringComparison.OrdinalIgnoreCase)) return a;
        return null;
    }

    public static string? MonitorOf(IntPtr hwnd)
    {
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        return GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref info) ? HardwareId(info.Device) : null;
    }

    public static string? AdapterName(string id) => Find(id)?.Description;

    public bool Exists(string id) => Find(id) != null;
    public DvcInfo? ReadDvc(string id) => Find(id) is { } d ? NvApi.Read(d.Name) : null;
    public bool WriteDvc(string id, int level) => Find(id) is { } d && NvApi.Write(d.Name, level);

    public ushort[]? ReadRamp(string id)
    {
        var ramp = new ushort[768];
        return WithDc(id, dc => GetDeviceGammaRamp(dc, ramp)) ? ramp : null;
    }

    public bool WriteRamp(string id, ushort[] ramp) => WithDc(id, dc => SetDeviceGammaRamp(dc, ramp));

    static bool WithDc(string id, Func<IntPtr, bool> action)
    {
        if (Find(id) is not { } d) return false;
        var dc = CreateDCW(null, d.Name, null, 0);
        if (dc == 0) return false;
        try { return action(dc); } finally { DeleteDC(dc); }
    }

    public ColorMode Mode(string id)
    {
        if (Find(id) is not { } d) return ColorMode.Unknown;
        const uint activePaths = 2;
        if (GetDisplayConfigBufferSizes(activePaths, out var np, out var nm) != 0) return ColorMode.Unknown;
        // DISPLAYCONFIG_PATH_INFO = 72 byte, DISPLAYCONFIG_MODE_INFO = 64 byte
        var paths = new byte[Math.Max(1, np) * 72];
        var modes = new byte[Math.Max(1, nm) * 64];
        fixed (byte* p = paths)
        fixed (byte* m = modes)
        {
            if (QueryDisplayConfig(activePaths, ref np, p, ref nm, m, 0) != 0) return ColorMode.Unknown;
            for (var i = 0; i < np; i++)
            {
                var path = p + i * 72;
                // sorgente: LUID @0, id @8; destinazione: LUID @20, id @28
                var name = Query(1, 84, *(long*)path, *(uint*)(path + 8));
                if (name == null || Encoding.Unicode.GetString(name, 20, 64).TrimEnd('\0') != d.Name) continue;

                var luid = *(long*)(path + 20);
                var target = *(uint*)(path + 28);
                if (Query(15, 36, luid, target) is { } v2) // ADVANCED_COLOR_INFO_2, da Windows 11 24H2
                    return BitConverter.ToInt32(v2, 32) switch { 0 => ColorMode.Sdr, 1 => ColorMode.Acm, 2 => ColorMode.Hdr, _ => ColorMode.Unknown };
                if (Query(9, 32, luid, target) is { } v1) // bit1 = attivo, bit2 = solo gamma cromatica estesa
                    return (v1[20] & 2) == 0 ? ColorMode.Sdr : (v1[20] & 4) != 0 ? ColorMode.Acm : ColorMode.Hdr;
            }
        }
        return ColorMode.Unknown;
    }

    static byte[]? Query(int type, int size, long luid, uint id)
    {
        var buffer = new byte[size];
        fixed (byte* b = buffer)
        {
            *(int*)b = type;
            *(int*)(b + 4) = size;
            *(long*)(b + 8) = luid;
            *(uint*)(b + 16) = id;
            return DisplayConfigGetDeviceInfo(b) == 0 ? buffer : null;
        }
    }
}
