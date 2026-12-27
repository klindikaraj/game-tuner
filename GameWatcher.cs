using System.Runtime.InteropServices;

namespace GameTuner;

/// <summary>Legge solo l'elenco processi di sistema e la finestra in primo piano. Non apre handle su altri processi.</summary>
static class GameWatcher
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public int Size;
        public uint Usage, Pid;
        public IntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }

    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    static readonly string[] Crosshair = ["CrosshairPatch.exe", "CrosshairWidget.exe"];

    static List<(uint Pid, string Exe)> Processes()
    {
        var list = new List<(uint, string)>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1) return list;
        try
        {
            var e = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snapshot, ref e); ok; ok = Process32NextW(snapshot, ref e)) list.Add((e.Pid, e.Exe));
        }
        finally { CloseHandle(snapshot); }
        return list;
    }

    /// <summary>Motivo per cui i colori non si possono applicare, oppure null.</summary>
    public static string? Blocker() => Blocker(Processes().Select(p => p.Exe).ToList());

    public static string? Blocker(IReadOnlyCollection<string> exes)
    {
        if (exes.Count == 0) return "Non riesco a leggere l'elenco dei processi: per prudenza non applico colori.";
        var found = Crosshair.Where(c => exes.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0) return null;
        var text = $"Crosshair Patch è in esecuzione ({string.Join(", ", found)}): colori non applicati.";
        return found.Contains(Crosshair[1]) ? text + " Il widget può restare in memoria anche dopo averlo chiuso dalla Game Bar." : text;
    }

    /// <summary>Finestra del gioco se è in primo piano, altrimenti 0.</summary>
    public static IntPtr ForegroundGame(string processName)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return 0;
        GetWindowThreadProcessId(hwnd, out var pid);
        return Processes().Any(p => p.Pid == pid && SameProcess(p.Exe, processName)) ? hwnd : 0;
    }

    public static bool SameProcess(string exe, string name) => Strip(name).Length > 0 && Strip(exe).Equals(Strip(name), StringComparison.OrdinalIgnoreCase);

    static string Strip(string s)
    {
        s = s.Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }
}
