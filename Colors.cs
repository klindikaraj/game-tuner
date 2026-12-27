using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace GameTuner;

/// <param name="Saturation">Livello Digital Vibrance, nelle unità del driver.</param>
/// <param name="Brightness">-50..50</param>
/// <param name="Contrast">Percentuale, 100 = neutro.</param>
/// <param name="Gamma">1 = neutro, più alto schiarisce i toni scuri.</param>
/// <param name="Warmth">-100 freddo .. 100 caldo</param>
record Preset(string Name, int Saturation, int Brightness, int Contrast, double Gamma, int Warmth)
{
    public ushort[] Ramp()
    {
        double w = Math.Clamp(Warmth, -100, 100) / 100.0, hot = Math.Max(w, 0), cold = Math.Max(-w, 0);
        double[] gain = [1 - 0.30 * cold, 1 - 0.12 * Math.Abs(w), 1 - 0.40 * hot];
        double gamma = Math.Clamp(Gamma, 0.5, 2), contrast = Math.Clamp(Contrast, 50, 150) / 100.0, light = Math.Clamp(Brightness, -50, 50) / 200.0;
        var ramp = new ushort[768];
        for (var i = 0; i < 256; i++)
        {
            var v = Math.Clamp((Math.Pow(i / 255.0, 1 / gamma) - 0.5) * contrast + 0.5 + light, 0, 1);
            for (var c = 0; c < 3; c++) ramp[c * 256 + i] = (ushort)Math.Round(v * gain[c] * 65535);
        }
        return ramp;
    }

    public static readonly Preset Neutral = new("Neutro", 50, 0, 100, 1, 0);
}

record DvcInfo(int Current, int Min, int Max, int Default);
enum ColorMode { Sdr, Acm, Hdr, Unknown }

interface IScreen
{
    bool Exists(string id);
    DvcInfo? ReadDvc(string id);
    bool WriteDvc(string id, int level);
    ushort[]? ReadRamp(string id);
    bool WriteRamp(string id, ushort[] ramp);
    ColorMode Mode(string id);
}

/// <summary>Valori originali. Un campo null significa "mai toccato da noi", quindi non va ripristinato.</summary>
record Backup(string MonitorId, int? Dvc, ushort[]? Ramp);

/// <param name="Message">Con Ok = true è un avviso su un'applicazione parziale.</param>
record Result(bool Ok, string Message = "", bool Corrupt = false);

/// <summary>
/// Unico punto che scrive sullo schermo. Regola: gli originali vanno su disco prima della prima scrittura,
/// non vengono mai sovrascritti e si cancellano solo dopo un ripristino riletto e confermato.
/// </summary>
sealed class ColorEngine(IScreen screen, string dataDir, Func<string?> blocker)
{
    readonly Lock gate = new();
    Backup? active;

    public string BackupPath { get; } = Path.Combine(dataDir, "ripristino.json");
    public string? ActiveMonitor => active?.MonitorId;
    public bool NeedsRestore => active != null || File.Exists(BackupPath);

    /// <summary>Un passo del controllo periodico: porta lo schermo allo stato voluto. null = niente da fare.</summary>
    public Result? Update(string? targetMonitor, Preset preset, bool changed)
    {
        if (targetMonitor == null || blocker() != null) return NeedsRestore ? Restore() : null;
        return ActiveMonitor != targetMonitor || changed ? Apply(preset, targetMonitor) : null;
    }

    public Result Apply(Preset preset, string monitorId)
    {
        lock (gate)
        {
            if (blocker() is { } reason) return new(false, reason);

            var useRamp = screen.Mode(monitorId) != ColorMode.Hdr;
            if (active == null || active.MonitorId != monitorId || active.Ramp != null != useRamp)
            {
                var restored = Restore();
                if (!restored.Ok) return restored;

                var original = new Backup(monitorId, screen.ReadDvc(monitorId)?.Current, useRamp ? screen.ReadRamp(monitorId) : null);
                if (original.Dvc == null && original.Ramp == null) return new(false, "Nessuna regolazione disponibile su questo monitor.");
                try { WriteNew(original); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new(false, "Backup non riuscito, colori non applicati: " + e.Message);
                }
                active = original;
            }

            var problems = new List<string>();
            if (active.Dvc != null)
            {
                var range = screen.ReadDvc(monitorId);
                if (range == null || !SetDvc(monitorId, Math.Clamp(preset.Saturation, range.Min, range.Max)))
                    problems.Add("il driver NVIDIA non ha accettato la saturazione");
            }
            else problems.Add("saturazione non disponibile (driver o monitor non NVIDIA)");

            if (active.Ramp != null)
            {
                if (!SetRamp(monitorId, preset.Ramp()))
                    problems.Add("Windows ha rifiutato la curva colore: usa valori meno estremi");
            }
            else problems.Add(useRamp ? "curva colore non leggibile" : "HDR attivo, curva colore non applicata");

            return new(true, problems.Count == 0 ? "" : "Applicazione parziale: " + string.Join("; ", problems) + ".");
        }
    }

    public Result Restore()
    {
        lock (gate)
        {
            if (!NeedsRestore) return new(true);
            Backup saved;
            try { saved = active ?? Read(); }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            {
                return new(false, "Il file di ripristino è illeggibile. Non l'ho modificato e non applico colori.", Corrupt: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(false, "Non riesco ad aprire il file di ripristino: " + e.Message);
            }

            if (!screen.Exists(saved.MonitorId)) return new(false, "Ripristino in sospeso: il monitor modificato non è collegato.");
            var dvcOk = saved.Dvc is not { } level || SetDvc(saved.MonitorId, level);
            var rampOk = saved.Ramp is not { } ramp || SetRamp(saved.MonitorId, ramp);
            if (!dvcOk || !rampOk)
                return new(false, $"Ripristino in sospeso: {(dvcOk ? "curva colore" : rampOk ? "saturazione" : "saturazione e curva colore")} non confermata. Riprovo tra poco.");

            try { File.Delete(BackupPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(false, "Colori ripristinati, ma non riesco a cancellare il file di ripristino: " + e.Message);
            }
            active = null;
            return new(true);
        }
    }

    /// <summary>Solo su richiesta dell'utente, quando il backup è illeggibile. Il file viene conservato con un altro nome.</summary>
    public Result ForceNeutral(string monitorId)
    {
        lock (gate)
        {
            var dvc = screen.ReadDvc(monitorId);
            if ((dvc != null && !SetDvc(monitorId, dvc.Default)) || !SetRamp(monitorId, Preset.Neutral.Ramp()))
                return new(false, "Non riesco a riportare lo schermo ai valori neutri.", Corrupt: true);
            try { File.Move(BackupPath, Path.Combine(dataDir, $"ripristino-illeggibile-{DateTime.Now:yyyyMMdd-HHmmss}.json")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(false, "Valori neutri applicati, ma non riesco ad archiviare il file: " + e.Message, Corrupt: true);
            }
            return new(true, "Schermo riportato ai valori neutri.");
        }
    }

    bool SetDvc(string id, int level) => screen.WriteDvc(id, level) && screen.ReadDvc(id)?.Current == level;

    // Tolleranza di un gradino a 8 bit: il driver può arrotondare la curva.
    bool SetRamp(string id, ushort[] ramp) =>
        screen.WriteRamp(id, ramp) && screen.ReadRamp(id) is { } now && now.Zip(ramp).All(p => Math.Abs(p.First - p.Second) <= 257);

    Backup Read()
    {
        var b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath));
        if (b == null || string.IsNullOrEmpty(b.MonitorId) || (b.Dvc == null && b.Ramp == null) || b.Ramp is { Length: not 768 })
            throw new InvalidDataException();
        return b;
    }

    void WriteNew(Backup b)
    {
        Directory.CreateDirectory(dataDir);
        var temp = BackupPath + ".tmp";
        using (var f = new FileStream(temp, FileMode.Create))
        {
            JsonSerializer.Serialize(f, b);
            f.Flush(flushToDisk: true);
        }
        File.Move(temp, BackupPath, overwrite: false);
    }
}

sealed class Settings
{
    public bool Enabled { get; set; } // spento al primo avvio: prima si prova sul desktop
    public string GameProcess { get; set; } = "ROB RUN";
    public ModifierKeys HotkeyModifiers { get; set; } = ModifierKeys.Control | ModifierKeys.Alt;
    public Key HotkeyKey { get; set; } = Key.F10;
    public string SelectedPreset { get; set; } = "Vivido";
    public List<Preset> Presets { get; set; } = [];

    static string FilePath(string dir) => Path.Combine(dir, "impostazioni.json");

    public static Settings Load(string dir, out string? warning)
    {
        warning = null;
        Settings? s = null;
        var path = FilePath(dir);
        if (File.Exists(path))
        {
            try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)); }
            catch (JsonException)
            {
                var kept = Path.Combine(dir, $"impostazioni-illeggibili-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Move(path, kept);
                warning = "Impostazioni illeggibili: uso quelle predefinite. Il vecchio file è conservato in " + kept;
            }
        }
        s ??= new();
        s.Presets = s.Presets?.Where(p => !string.IsNullOrWhiteSpace(p?.Name)).ToList() ?? [];
        if (s.Presets.Count == 0) s.Presets = [Preset.Neutral, new("Vivido", 65, 0, 105, 1.05, 0)];
        return s;
    }

    static bool IsNeutral(string? name) => string.Equals(name?.Trim(), Preset.Neutral.Name, StringComparison.CurrentCultureIgnoreCase);
    bool Taken(string name) => Presets.Any(p => p.Name.Trim().Equals(name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Motivo per cui il nome non va bene per un nuovo preset, oppure null.</summary>
    public string? NameError(string name)
    {
        name = name.Trim();
        return name == "" ? "Scrivi un nome per il nuovo preset."
            : IsNeutral(name) ? "\"Neutro\" è riservato: scegli un altro nome."
            : Taken(name) ? $"Esiste già un preset \"{name}\": scegli un altro nome."
            : null;
    }

    /// <summary>Riporta "Neutro" al primo posto coi valori normali. Un "Neutro" modificato resta, con un altro nome.</summary>
    public string? ProtectNeutral()
    {
        var wasSelected = IsNeutral(SelectedPreset);
        var renamed = new List<string>();
        for (var i = 0; i < Presets.Count; i++)
        {
            if (!IsNeutral(Presets[i].Name) || Presets[i] with { Name = Preset.Neutral.Name } == Preset.Neutral) continue;
            var name = "Neutro personalizzato";
            for (var n = 2; Taken(name); n++) name = $"Neutro personalizzato {n}";
            Presets[i] = Presets[i] with { Name = name };
            renamed.Add(name);
        }
        Presets.RemoveAll(p => IsNeutral(p.Name));
        Presets.Insert(0, Preset.Neutral);
        if (wasSelected) SelectedPreset = renamed.FirstOrDefault() ?? Preset.Neutral.Name;
        return renamed.Count == 0 ? null : $"\"Neutro\" ora è protetto. La tua versione modificata è salvata come \"{string.Join("\", \"", renamed)}\".";
    }

    public void Save(string dir)
    {
        Directory.CreateDirectory(dir);
        var path = FilePath(dir);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
