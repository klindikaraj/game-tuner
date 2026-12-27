using System.IO;
using System.Text.Json;

namespace GameTuner;

/// <summary>GameTuner.exe --selftest: schermo simulato e cartella temporanea, lo schermo vero non viene toccato.</summary>
static class SelfTest
{
    sealed class FakeScreen : IScreen
    {
        public int Dvc = 50, Writes;
        public ushort[] Ramp = Preset.Neutral.Ramp();
        public bool Connected = true, RejectWrites;
        public ColorMode ColorMode = ColorMode.Sdr;
        public Action? OnWrite;

        public bool Exists(string id) => Connected;
        public DvcInfo? ReadDvc(string id) => Connected ? new(Dvc, 0, 100, 50) : null;
        public ushort[]? ReadRamp(string id) => Connected ? (ushort[])Ramp.Clone() : null;
        public ColorMode Mode(string id) => ColorMode;
        public bool WriteDvc(string id, int level) => Write(() => Dvc = level);
        public bool WriteRamp(string id, ushort[] ramp) => Write(() => Ramp = (ushort[])ramp.Clone());
        bool Write(Action set)
        {
            if (!Connected || RejectWrites) return false;
            OnWrite?.Invoke();
            Writes++;
            set();
            return true;
        }
    }

    const string Mon = "monitor-A";
    static readonly Preset Vivid = new("Vivido", 65, 5, 110, 1.2, 20), Other = Vivid with { Saturation = 80 };
    static int failures;

    static void Check(string name, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "OK    " : "ERRORE")} {name}");
    }

    static void With(Action<FakeScreen, string> test)
    {
        var dir = Directory.CreateTempSubdirectory("gametuner-test-").FullName;
        try { test(new FakeScreen(), dir); } finally { Directory.Delete(dir, true); }
    }

    static Backup Saved(ColorEngine e) => JsonSerializer.Deserialize<Backup>(File.ReadAllText(e.BackupPath))!;

    public static int Run()
    {
        var linear = Preset.Neutral.Ramp();

        With((s, dir) =>
        {
            var e = new ColorEngine(s, dir, () => null);
            var backupFirst = true;
            s.OnWrite = () => backupFirst &= File.Exists(e.BackupPath);
            Check("applica: colori scritti", e.Apply(Vivid, Mon) is { Ok: true, Message: "" } && s.Dvc == 65 && s.Ramp.SequenceEqual(Vivid.Ramp()));
            Check("applica: backup su disco prima di ogni scrittura", backupFirst);
            e.Apply(Other, Mon);
            Check("cambio preset: il backup resta l'originale", s.Dvc == 80 && Saved(e).Dvc == 50 && Saved(e).Ramp!.SequenceEqual(linear));
            Check("ripristino: valori originali e file rimosso", e.Restore().Ok && s.Dvc == 50 && s.Ramp.SequenceEqual(linear) && !File.Exists(e.BackupPath));
        });

        With((s, dir) =>
        {
            new ColorEngine(s, dir, () => null).Apply(Other, Mon); // poi "crash": l'istanza sparisce
            Check("dopo il crash: attuale 80, salvato 50", s.Dvc == 80);
            var e = new ColorEngine(s, dir, () => null);
            Check("ripristino in sospeso all'avvio: torna 50", e.NeedsRestore && e.Restore().Ok && s.Dvc == 50 && s.Ramp.SequenceEqual(linear));
        });

        With((s, dir) =>
        {
            new ColorEngine(s, dir, () => null).Apply(Other, Mon);
            var e = new ColorEngine(s, dir, () => null);
            var never80 = true;
            var order = new List<int>();
            s.OnWrite = () => { never80 &= !File.Exists(e.BackupPath) || Saved(e).Dvc == 50; order.Add(s.Dvc); };
            e.Apply(Vivid, Mon);
            Check("applica con ripristino in sospeso: prima ripristina, il backup non contiene mai 80",
                never80 && Saved(e).Dvc == 50 && Saved(e).Ramp!.SequenceEqual(linear) && s.Dvc == 65 && order.Contains(50));
        });

        With((s, dir) =>
        {
            new ColorEngine(s, dir, () => null).Apply(Other, Mon);
            var e = new ColorEngine(s, dir, () => null);
            var before = File.ReadAllText(e.BackupPath);
            s.RejectWrites = true;
            Check("ripristino fallito: applicazione rifiutata, file intatto", !e.Apply(Vivid, Mon).Ok && File.ReadAllText(e.BackupPath) == before);
            s.RejectWrites = false; s.Connected = false;
            Check("monitor scollegato: applicazione rifiutata, file intatto", !e.Apply(Vivid, Mon).Ok && File.ReadAllText(e.BackupPath) == before);
            s.Connected = true;
            Check("monitor ricollegato: ripristino riuscito", e.Restore().Ok && s.Dvc == 50);
        });

        foreach (var bad in new[] { "{ rotto", "", "null", "{}", """{"MonitorId":"monitor-A","Dvc":50,"Ramp":[1,2]}""" })
            With((s, dir) =>
            {
                var e = new ColorEngine(s, dir, () => null);
                File.WriteAllText(e.BackupPath, bad);
                Check($"file illeggibile ({(bad == "" ? "vuoto" : bad)}): blocco, nessuna scrittura, file intatto",
                    e.Apply(Vivid, Mon) is { Ok: false, Corrupt: true } && s.Writes == 0 && File.ReadAllText(e.BackupPath) == bad);
                s.Dvc = 80;
                Check("  valori neutri su richiesta: file conservato con altro nome",
                    e.ForceNeutral(Mon).Ok && s.Dvc == 50 && !e.NeedsRestore && Directory.GetFiles(dir, "ripristino-illeggibile-*").Length == 1);
            });

        With((s, dir) =>
        {
            string? block = "Crosshair Patch";
            var e = new ColorEngine(s, dir, () => block);
            Check("Crosshair Patch attivo: nessuna scrittura", !e.Apply(Vivid, Mon).Ok && e.Update(Mon, Vivid, false) == null && s.Writes == 0 && !e.NeedsRestore);
            block = null;
            e.Update(Mon, Vivid, false);
            Check("Crosshair Patch chiuso: colori applicati", s.Dvc == 65);
            block = "Crosshair Patch";
            Check("Crosshair Patch avviato dopo: ripristino", e.Update(Mon, Vivid, false) is { Ok: true } && s.Dvc == 50 && !e.NeedsRestore);
        });

        With((s, dir) =>
        {
            var e = new ColorEngine(s, dir, () => null);
            e.Update(Mon, Vivid, false);
            var writes = s.Writes;
            Check("gioco ancora in primo piano: nessuna riscrittura", e.Update(Mon, Vivid, false) == null && s.Writes == writes);
            Check("alt-tab: ripristino", e.Update(null, Vivid, false) is { Ok: true } && s.Dvc == 50);
        });

        With((s, dir) =>
        {
            s.ColorMode = ColorMode.Hdr;
            var e = new ColorEngine(s, dir, () => null);
            Check("HDR: solo saturazione, con avviso", e.Apply(Vivid, Mon) is { Ok: true, Message.Length: > 0 } && s.Dvc == 65 && s.Ramp.SequenceEqual(linear) && Saved(e).Ramp == null);
            s.ColorMode = ColorMode.Sdr;
            e.Apply(Vivid, Mon);
            Check("HDR spento a colori attivi: backup rifatto dagli originali", Saved(e).Dvc == 50 && Saved(e).Ramp!.SequenceEqual(linear));
        });

        Check("blocco: riconosce i due eseguibili, non altri nomi",
            GameWatcher.Blocker(["a.exe", "crosshairpatch.EXE"]) != null && GameWatcher.Blocker(["CrosshairWidget.exe"]) != null
            && GameWatcher.Blocker(["claude.exe", "CrossDeviceResume.exe"]) == null && GameWatcher.Blocker([]) != null);
        Check("nome processo: con o senza .exe", GameWatcher.SameProcess("ROB RUN.exe", "rob run") && GameWatcher.SameProcess("ROB RUN.exe", "ROB RUN.exe")
            && !GameWatcher.SameProcess("ROB RUN.exe", "") && !GameWatcher.SameProcess("start_protected_game.exe", "ROB RUN"));

        Check("curva neutra lineare", Enumerable.Range(0, 768).All(i => linear[i] == i % 256 * 257));
        var monotone = true;
        foreach (var b in new[] { -50, 0, 50 })
            foreach (var c in new[] { 50, 100, 150 })
                foreach (var g in new[] { 0.5, 1, 2 })
                    foreach (var w in new[] { -100, 0, 100 })
                    {
                        var r = new Preset("x", 50, b, c, g, w).Ramp();
                        for (var i = 1; i < 768; i++) monotone &= i % 256 == 0 || r[i] >= r[i - 1];
                    }
        Check("curva mai decrescente agli estremi", monotone);

        With((_, dir) =>
        {
            var set = new Settings { SelectedPreset = "Mio" };
            set.Presets.Add(Vivid with { Name = "Mio" });
            set.Save(dir);
            var back = Settings.Load(dir, out var w1);
            Check("preset: salvataggio e rilettura", w1 == null && back.SelectedPreset == "Mio" && back.Presets.Single() == set.Presets.Single());
            File.WriteAllText(Path.Combine(dir, "impostazioni.json"), "{ rotto");
            Check("impostazioni illeggibili: predefinite e file conservato",
                Settings.Load(dir, out var w2).Presets.Count == 2 && w2 != null && Directory.GetFiles(dir, "impostazioni-illeggibili-*").Length == 1);
        });

        Settings Migrated(string selected, out string? notice, params Preset[] presets)
        {
            var s = new Settings { SelectedPreset = selected, Presets = [.. presets] };
            notice = s.ProtectNeutral();
            return s;
        }
        var edited = Preset.Neutral with { Saturation = 70 };
        var m = Migrated("Neutro", out var note, Preset.Neutral, Vivid);
        Check("Neutro intatto: nessun cambiamento", note == null && m.SelectedPreset == "Neutro" && m.Presets.SequenceEqual([Preset.Neutral, Vivid]));
        m = Migrated("Neutro", out note, Vivid, edited);
        Check("Neutro modificato: rinominato, ancora selezionato, valori conservati", note != null && m.SelectedPreset == "Neutro personalizzato"
            && m.Presets.SequenceEqual([Preset.Neutral, Vivid, edited with { Name = "Neutro personalizzato" }]));
        Check("  seconda apertura: nessun altro cambiamento", m.ProtectNeutral() == null && m.Presets.Count == 3 && m.SelectedPreset == "Neutro personalizzato");
        m = Migrated("Vivido", out note, Vivid);
        Check("Neutro mancante: ricreato, selezione invariata", note == null && m.SelectedPreset == "Vivido" && m.Presets.SequenceEqual([Preset.Neutral, Vivid]));
        var taken = Vivid with { Name = "neutro PERSONALIZZATO" };
        m = Migrated("Vivido", out _, edited with { Name = "neutro" }, taken, Vivid);
        Check("nome già occupato: numero aggiunto, nessun preset perso", m.Presets.SequenceEqual([Preset.Neutral, edited with { Name = "Neutro personalizzato 2" }, taken, Vivid]));
        Check("nomi non validi: vuoto, riservato, doppio", m.NameError("  ") != null && m.NameError(" NEUTRO ") != null && m.NameError("vivido") != null && m.NameError("Nuovo") == null);

        var scene = Preview.Scene();
        var range = new DvcInfo(50, 0, 100, 50);
        static bool SameRgb(byte[] a, byte[] b) => Enumerable.Range(0, a.Length).All(i => i % 4 == 3 || a[i] == b[i]);
        static bool Gray(byte[] a) => Enumerable.Range(0, a.Length / 4).All(i => a[i * 4] == a[i * 4 + 1] && a[i * 4 + 1] == a[i * 4 + 2]);
        Check("anteprima: Neutro lascia l'immagine identica", SameRgb(scene, Preview.Apply(scene, Preset.Neutral, range, true)));
        Check("anteprima: saturazione minima = grigi", !Gray(scene) && Gray(Preview.Apply(scene, Preset.Neutral with { Saturation = 0 }, range, true)));
        Check("anteprima: senza driver e con HDR nessun effetto simulato", SameRgb(scene, Preview.Apply(scene, Other, null, false)));
        Check("anteprima: scena senza aree scoperte", Enumerable.Range(0, scene.Length / 4).All(i => scene[i * 4 + 3] == 255));
        byte[] pixel = [64, 128, 192, 0];
        var ramp = Vivid.Ramp();
        Check("anteprima: usa la stessa curva dello schermo", SameRgb(Preview.Apply(pixel, Vivid, null, true),
            [(byte)Math.Round(ramp[512 + 64] / 257.0), (byte)Math.Round(ramp[256 + 128] / 257.0), (byte)Math.Round(ramp[192] / 257.0), 0]));

        bool Reads(string text, double expected, int decimals = 2) => SliderRow.Parse(text, -100, 100, decimals, out var v) == null && v == expected;
        bool Refuses(string text, int decimals = 2) => SliderRow.Parse(text, -100, 100, decimals, out _) != null;
        Check("numeri: virgola, punto, segno, percentuale", Reads("1,05", 1.05) && Reads(" 1.05 ", 1.05) && Reads("-20", -20, 0) && Reads("35 %", 35, 0) && Reads("100", 100, 0));
        Check("numeri: rifiuta testo, vuoto, fuori limite, decimali non ammessi",
            Refuses("abc") && Refuses("") && Refuses("100,01") && Refuses("-101") && Refuses("1,5", 0) && Refuses("1.000,5") && Refuses("NaN") && Refuses("1e1"));

        Check("app aperte: esclude senza titolo, sconosciute, doppie e questa app",
            GameWatcher.Choices([("Gioco", 1), ("", 2), ("Ignota", 9), ("Altra finestra", 1), ("Game Tuner", 5), ("Note", 3)],
                [(1, "ROB RUN.exe"), (2, "vuota.exe"), (3, "Notepad.exe"), (5, "GameTuner.exe")], 5).SequenceEqual([("Gioco", "ROB RUN"), ("Note", "Notepad")]));

        Console.WriteLine(failures == 0 ? "Tutti i controlli superati." : $"{failures} controlli falliti.");
        return failures == 0 ? 0 : 1;
    }
}
