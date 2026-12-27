using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GameTuner.Native;
using Microsoft.Win32;

namespace GameTuner;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    const int HotkeyId = 1, WmHotkey = 0x0312;
    const uint NoRepeat = 0x4000;

    readonly ColorEngine engine;
    readonly string dir;
    readonly Settings settings;
    readonly Display screen = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly bool loaded;

    IntPtr hwnd;
    bool changed;                 // valori da riapplicare
    DateTime testUntil, retryAt, nextMonitorCheck;
    Result? last;                 // ultimo esito del motore
    string? notice, hotkeyError, monitorWarning;
    readonly string? migration;

    Preset selected = Preset.Neutral, baseline = Preset.Neutral; // preset caricato e suoi valori sui cursori
    bool selecting;               // selezione cambiata dal codice, non dall'utente
    bool closing, ending;         // in chiusura; ending = senza domande
    AskDialog? dialog;

    readonly byte[] scene = Preview.Scene();
    DvcInfo? dvc;                 // saturazione e modo colore del monitor di questa finestra
    ColorMode mode;
    bool previewQueued;

    public static readonly DependencyProperty IsDirtyProperty = DependencyProperty.Register(nameof(IsDirty), typeof(bool), typeof(MainWindow));
    public bool IsDirty { get => (bool)GetValue(IsDirtyProperty); private set => SetValue(IsDirtyProperty, value); }

    internal MainWindow(ColorEngine engine, string dir, Result? pendingRestore)
    {
        this.engine = engine;
        this.dir = dir;
        settings = Settings.Load(dir, out notice);
        if (pendingRestore is { Ok: true }) notice = "La sessione precedente si era interrotta: ho ripristinato i colori originali.";
        last = pendingRestore;
        migration = settings.ProtectNeutral();

        InitializeComponent();
        BeforeImage.Source = Preview.ToImage(scene);
        EnabledBox.IsChecked = settings.Enabled;
        GameBox.Text = settings.GameProcess;
        PresetList.ItemsSource = settings.Presets;
        LoadPreset(settings.Presets.Find(p => p.Name == settings.SelectedPreset) ?? settings.Presets[0]);
        PresetList.SelectedItem = selected;
        if (migration != null) Persist();
        ShowHotkey();
        loaded = true;
        DrawCurve();

        timer.Tick += (_, _) => Tick();
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
    }

    Preset Current => new(selected.Name, (int)SaturationSlider.Value, (int)BrightnessSlider.Value,
        (int)ContrastSlider.Value, Math.Round(GammaSlider.Value, 2), (int)WarmthSlider.Value);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(OwnMessages);
        SetHotkey();
        Tick();
        timer.Start();
    }

    // Riceve solo i messaggi di questa finestra: serve per WM_HOTKEY.
    IntPtr OwnMessages(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WmHotkey && w == HotkeyId)
        {
            handled = true;
            SetEnabled(!settings.Enabled);
        }
        return 0;
    }

    // Un cambio di modalità o la ripresa dalla sospensione può azzerare la curva.
    void DisplayChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(() => { changed = true; nextMonitorCheck = default; });
    void PowerChanged(object s, PowerModeChangedEventArgs e) => Dispatcher.BeginInvoke(() => changed = true);

    void Tick()
    {
        var now = DateTime.UtcNow;
        if (now >= nextMonitorCheck)
        {
            nextMonitorCheck = now.AddSeconds(5);
            CheckMonitor();
        }

        var blocked = GameWatcher.Blocker();
        if (blocked != null) testUntil = default;
        var testing = now < testUntil;
        var game = settings.Enabled && !testing && !closing && !ending ? GameWatcher.ForegroundGame(settings.GameProcess) : 0;
        var target = closing || ending ? null : testing ? Display.MonitorOf(hwnd) : game != 0 ? Display.MonitorOf(game) : null;

        if (now >= retryAt)
        {
            var result = engine.Update(target, Current, changed);
            if (result != null)
            {
                last = result;
                if (target != null && result.Ok) notice = result.Message; // resta leggibile dopo l'alt-tab
                if (result.Ok) changed = false;
                else { retryAt = now.AddSeconds(5); testUntil = default; }
            }
            else if (target == null && last is { Ok: false }) last = null; // niente in sospeso: errore superato
        }
        ShowStatus(blocked, testing);
    }

    void CheckMonitor()
    {
        var id = Display.MonitorOf(hwnd);
        var adapter = id == null ? null : Display.AdapterName(id);
        dvc = id == null ? null : screen.ReadDvc(id);
        mode = id == null ? ColorMode.Unknown : screen.Mode(id);
        QueuePreview();

        SaturationSlider.IsEnabled = dvc != null;
        if (dvc != null && (SaturationSlider.Minimum != dvc.Min || SaturationSlider.Maximum != dvc.Max || SaturationSlider.Normal != dvc.Default))
        {
            (SaturationSlider.Minimum, SaturationSlider.Maximum, SaturationSlider.Normal) = (dvc.Min, dvc.Max, dvc.Default);
            if (!IsDirty) baseline = Current; // un valore limitato dal driver non è una modifica dell'utente
            UpdateDirty();
        }

        var w = new List<string>();
        if (adapter?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) != true) w.Add("Questo monitor non è collegato alla scheda NVIDIA: la saturazione non è disponibile.");
        else if (dvc == null) w.Add("Il driver NVIDIA non risponde alla lettura della saturazione: funzionano solo le altre regolazioni.");
        if (mode == ColorMode.Hdr) w.Add("HDR attivo: luminosità, contrasto, gamma e calore non vengono applicati.");
        if (mode == ColorMode.Acm) w.Add("Gestione automatica del colore attiva: la resa di gamma e calore può essere diversa dal previsto.");
        monitorWarning = w.Count == 0 ? null : string.Join("\n", w);
        MonitorText.Text = $"Monitor di questa finestra: {adapter ?? "non riconosciuto"} · {mode switch { ColorMode.Sdr => "SDR", ColorMode.Acm => "SDR con gestione colore", ColorMode.Hdr => "HDR", _ => "stato HDR non rilevabile" }}" +
            (dvc == null ? "" : $" · saturazione driver {dvc.Current} (da {dvc.Min} a {dvc.Max}, normale {dvc.Default})");
    }

    void ShowStatus(string? blocked, bool testing)
    {
        var active = engine.ActiveMonitor != null;
        var failed = last is { Ok: false };
        testing &= active;
        StatusText.Text = blocked != null ? "Bloccato: colori non applicati"
            : failed ? "Colori non applicati"
            : testing ? $"Prova in corso, ripristino tra {Math.Ceiling((testUntil - DateTime.UtcNow).TotalSeconds):0} s"
            : active ? "Colori attivi"
            : settings.Enabled ? $"In attesa di {settings.GameProcess}"
            : "Spento";
        StatusDot.Fill = blocked != null || failed ? Brushes.OrangeRed : active ? Brushes.MediumSeaGreen : settings.Enabled ? Brushes.Goldenrod : Brushes.Gray;
        ShowPreview(active && engine.ActiveMonitor == Display.MonitorOf(hwnd));
        TestButton.Content = testing ? "Ferma prova" : "Prova 10 secondi";
        TestButton.IsEnabled = blocked == null;

        var text = string.Join("\n", new[] { blocked, last?.Message, notice, migration, hotkeyError, monitorWarning }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
        if (WarningText.Text != text) WarningText.Text = text;
        WarningCard.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        NeutralButton.Visibility = last is { Corrupt: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    bool Persist()
    {
        try { settings.Save(dir); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { notice = "Impostazioni non salvate: " + e.Message; return false; }
    }

    void SetEnabled(bool on)
    {
        settings.Enabled = on;
        EnabledBox.IsChecked = on;
        if (!on) testUntil = default;
        retryAt = default;
        Persist();
        Tick();
    }

    void Enabled_Click(object s, RoutedEventArgs e) => SetEnabled(EnabledBox.IsChecked == true);

    void Test_Click(object s, RoutedEventArgs e)
    {
        testUntil = DateTime.UtcNow < testUntil ? default : DateTime.UtcNow.AddSeconds(10);
        retryAt = default;
        notice = null;
        changed = true;
        Tick();
    }

    void Neutral_Click(object s, RoutedEventArgs e)
    {
        if (Display.MonitorOf(hwnd) is not { } id) return;
        last = engine.ForceNeutral(id);
        retryAt = default;
        Tick();
    }

    SliderRow[] Rows => [SaturationSlider, BrightnessSlider, ContrastSlider, GammaSlider, WarmthSlider];

    void Reset_Click(object s, RoutedEventArgs e)
    {
        foreach (var row in Rows) row.Reset();
    }

    void Slider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!loaded) return;
        changed = true; // applicato dal prossimo controllo, se i colori sono attivi
        DrawCurve();
        UpdateDirty();
    }

    void Divider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!loaded) return;
        var x = Preview.Width * Divider.Value / 100;
        AfterClip.Rect = new Rect(x, 0, Preview.Width - x, Preview.Height);
    }

    // Un solo ricalcolo anche se arrivano molti movimenti del cursore.
    void QueuePreview()
    {
        if (previewQueued) return;
        previewQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            previewQueued = false;
            AfterImage.Source = Preview.ToImage(Preview.Apply(scene, Current, dvc, mode != ColorMode.Hdr));
        });
    }

    /// <param name="applied">Colori già applicati a questo schermo: sull'anteprima l'effetto si vedrebbe due volte.</param>
    void ShowPreview(bool applied)
    {
        AfterImage.Visibility = Divider.Visibility = AfterLabel.Visibility = applied ? Visibility.Collapsed : Visibility.Visible;
        BeforeLabel.Text = applied ? "Immagine originale" : "Prima";
        PreviewNote.Text = applied ? "I colori sono già applicati a questo schermo: qui vedi l'immagine originale, altrimenti l'effetto si vedrebbe due volte."
            : "Anteprima indicativa: la saturazione del driver può differire."
                + (dvc == null ? " Saturazione non disponibile su questo monitor, quindi esclusa." : "")
                + (mode == ColorMode.Hdr ? " Con HDR attivo è inclusa solo la saturazione." : "");
    }

    void DrawCurve()
    {
        var ramp = Current.Ramp();
        PointCollection Points(int channel) => new(Enumerable.Range(0, 256).Select(i => new Point(i, 255 - ramp[channel * 256 + i] / 257.0)));
        (CurveR.Points, CurveG.Points, CurveB.Points) = (Points(0), Points(1), Points(2));
        QueuePreview();
    }

    void UpdateDirty()
    {
        IsDirty = Current != baseline;
        var isProtected = selected == Preset.Neutral;
        SaveButton.IsEnabled = IsDirty && !isProtected;
        DeleteButton.IsEnabled = !isProtected;
        PresetHint.Text = (isProtected, IsDirty) switch
        {
            (true, true) => "Neutro è protetto: per conservare le modifiche usa \"Salva come nuovo\".",
            (true, false) => "Neutro è protetto: non si può modificare né eliminare.",
            (false, true) => "Modifiche non salvate.",
            _ => "Nessuna modifica da salvare."
        };
    }

    void Preset_Selected(object s, RoutedEventArgs e)
    {
        if (selecting || PresetList.SelectedItem is not Preset p || p == selected) return;
        if (!IsDirty) { LoadPreset(p); Persist(); return; }

        // La domanda si apre a evento concluso, con la selezione tornata sul preset modificato.
        selecting = true;
        Dispatcher.BeginInvoke(() =>
        {
            PresetList.SelectedItem = selected;
            selecting = false;
            if (dialog == null && !closing && ResolveUnsaved()) Select(p);
        });
    }

    /// <summary>true se si può proseguire: niente da salvare, salvato, oppure modifiche scartate.</summary>
    bool ResolveUnsaved()
    {
        if (!IsDirty) return true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        var isProtected = selected == Preset.Neutral;
        dialog = new AskDialog(isProtected
            ? "Hai spostato i cursori partendo da Neutro, che è protetto. Vuoi salvare i valori in un nuovo preset?"
            : $"Vuoi salvare le modifiche al preset \"{selected.Name}\"?", isProtected ? settings.NameError : null) { Owner = this };
        dialog.ShowDialog();
        var (answer, name) = (dialog.Answer, dialog.PresetName);
        dialog = null;
        return answer switch
        {
            Answer.Save => StorePreset(isProtected ? Current with { Name = name } : Current),
            Answer.Discard => true,
            _ => false
        };
    }

    void LoadPreset(Preset p)
    {
        selected = p;
        SaturationSlider.Value = p.Saturation;
        BrightnessSlider.Value = p.Brightness;
        ContrastSlider.Value = p.Contrast;
        GammaSlider.Value = p.Gamma;
        WarmthSlider.Value = p.Warmth;
        baseline = Current;
        DrawCurve();
        UpdateDirty();
        settings.SelectedPreset = p.Name;
    }

    /// <summary>false se il file non è stato scritto.</summary>
    bool StorePreset(Preset p)
    {
        var i = settings.Presets.FindIndex(x => x.Name.Equals(p.Name, StringComparison.CurrentCultureIgnoreCase));
        if (i >= 0) settings.Presets[i] = p; else settings.Presets.Add(p);
        return Select(p);
    }

    bool Select(Preset p)
    {
        selecting = true;
        PresetList.Items.Refresh();
        PresetList.SelectedItem = p;
        PresetList.ScrollIntoView(p);
        selecting = false;
        LoadPreset(p);
        return Persist();
    }

    void Save_Click(object s, RoutedEventArgs e) => StorePreset(Current);

    void SaveNew_Click(object s, RoutedEventArgs e)
    {
        if (settings.NameError(NameBox.Text) is { } error)
        {
            NameErrorText.Text = error;
            NameErrorText.Visibility = Visibility.Visible;
            NameBox.Focus();
            return;
        }
        var name = NameBox.Text.Trim();
        NameBox.Clear();
        StorePreset(Current with { Name = name });
    }

    void Name_Changed(object s, RoutedEventArgs e) => NameErrorText.Visibility = Visibility.Collapsed;

    void Delete_Click(object s, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, $"Eliminare il preset \"{selected.Name}\"?", "Game Tuner", MessageBoxButton.YesNo, MessageBoxImage.None, MessageBoxResult.No) != MessageBoxResult.Yes || ending) return;
        settings.Presets.Remove(selected);
        Select(settings.Presets[0]);
    }
    void Game_LostFocus(object s, RoutedEventArgs e) => CommitGame();

    void CommitGame()
    {
        var name = GameBox.Text.Trim();
        if (name == settings.GameProcess) return;
        if (name == "") { GameBox.Text = settings.GameProcess; return; }
        settings.GameProcess = name;
        Persist();
    }

    void Hotkey_KeyDown(object s, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return; // navigazione da tastiera
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) { hotkeyError = "Il tasto rapido deve includere Ctrl o Alt."; return; }
        (settings.HotkeyModifiers, settings.HotkeyKey) = (Keyboard.Modifiers, key);
        ShowHotkey();
        SetHotkey();
        Persist();
    }

    void ShowHotkey()
    {
        var m = settings.HotkeyModifiers;
        HotkeyBox.Text = (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "")
            + (m.HasFlag(ModifierKeys.Shift) ? "Maiusc+" : "") + (m.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + settings.HotkeyKey;
    }

    void SetHotkey()
    {
        UnregisterHotKey(hwnd, HotkeyId);
        // I valori di ModifierKeys coincidono con MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN.
        hotkeyError = RegisterHotKey(hwnd, HotkeyId, (uint)settings.HotkeyModifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(settings.HotkeyKey))
            ? null : $"{HotkeyBox.Text} è già usato da un altro programma: scegli un'altra combinazione.";
    }

    /// <summary>Spegnimento di Windows o errore: ripristina subito, senza domande e senza poter riapplicare i colori.</summary>
    internal Result EndNow()
    {
        ending = true;
        var r = engine.Restore();
        dialog?.Close();
        return r;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (dialog != null && !ending) { e.Cancel = true; return; } // c'è già una domanda aperta

        // Prima i colori, poi la domanda: finché closing è true Tick può solo ripristinare.
        closing = true;
        testUntil = default;
        engine.Restore();
        CommitGame();
        foreach (var row in Rows) row.Commit(); // chiudere con la X non toglie il focus alla casella
        if (!ending && !ResolveUnsaved() && !ending)
        {
            e.Cancel = true;
            closing = false;
            changed = true;
            Tick();
            return;
        }

        timer.Stop();
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        UnregisterHotKey(hwnd, HotkeyId);
        var r = engine.Restore();
        if (!r.Ok && !ending) MessageBox.Show(this, r.Message + "\n\nRiproverò alla prossima apertura.", "Game Tuner", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
