using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace GameTuner;

static class Live
{
    /// <summary>WPF non avvisa da solo il lettore di schermo quando cambia un testo con LiveSetting.</summary>
    public static void Announce(this TextBlock text) =>
        UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    /// <summary>Errore accanto a un campo; null lo nasconde.</summary>
    public static void SetError(this TextBlock text, string? error)
    {
        var isNew = error != null && (text.Text != error || text.Visibility != Visibility.Visible);
        text.Text = error ?? "";
        text.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        if (isNew) text.Announce();
    }
}

enum Kind { Errore, Avviso, Informazione }

/// <summary>Riga in alto nella finestra. Errori e avvisi restano finché vale il motivo, le informazioni finché si chiudono.</summary>
record Message(Kind Kind, string Text)
{
    public string Title => Kind + ":";
}
