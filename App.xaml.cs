using System.IO;
using System.Windows;
using GameTuner.Native;

namespace GameTuner;

public partial class App : Application
{
    static Mutex? instance; // tenuto in vita fino alla chiusura
    ColorEngine? engine;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--selftest")) { Shutdown(SelfTest.Run()); return; }

        // Due istanze si ripristinerebbero i colori a vicenda.
        instance = new Mutex(true, "GameTuner-istanza-unica", out var first);
        if (!first)
        {
            MessageBox.Show("Game Tuner è già aperto.", "Game Tuner");
            Shutdown();
            return;
        }

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameTuner");
        engine = new ColorEngine(new Display(), dir, GameWatcher.Blocker);

        AppDomain.CurrentDomain.UnhandledException += (_, _) => engine.Restore();
        // Spegnimento ed errori: ripristino subito e nessuna domanda sulle modifiche non salvate.
        Result End() => (MainWindow as GameTuner.MainWindow)?.EndNow() ?? engine.Restore();
        SessionEnding += (_, _) => End();
        DispatcherUnhandledException += (_, args) =>
        {
            var restored = End();
            args.Handled = true;
            MessageBox.Show($"Errore imprevisto: {args.Exception.Message}\n\n" +
                (restored.Ok ? "I colori originali sono stati ripristinati." : restored.Message), "Game Tuner", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        };

        var pending = engine.NeedsRestore; // sessione precedente interrotta
        var result = engine.Restore();
        MainWindow = new MainWindow(engine, dir, pending ? result : null);
        MainWindow.Show();
    }
}
