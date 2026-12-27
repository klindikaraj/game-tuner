using System.Windows;
using System.Windows.Controls;

namespace GameTuner;

enum Answer { Cancel, Save, Discard }

/// <summary>Salva / Non salvare / Annulla. Con un controllo del nome diventa "Salva come nuovo".</summary>
public partial class AskDialog : Window
{
    readonly Func<string, string?>? nameError;

    internal Answer Answer { get; private set; } // Annulla, Esc e la X lasciano Cancel
    internal string PresetName => NameBox.Text.Trim();

    internal AskDialog(string message, Func<string, string?>? nameError)
    {
        InitializeComponent();
        this.nameError = nameError;
        MessageText.Text = message;
        SaveButton.Content = nameError == null ? "Salva" : "Salva come nuovo";
        NamePanel.Visibility = nameError == null ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) => { if (nameError == null) SaveButton.Focus(); else NameBox.Focus(); };
    }

    void Save_Click(object s, RoutedEventArgs e)
    {
        if (nameError?.Invoke(NameBox.Text) is { } error)
        {
            ErrorText.Text = error;
            ErrorText.Announce();
            NameBox.Focus();
            return;
        }
        Answer = Answer.Save;
        Close();
    }

    void Discard_Click(object s, RoutedEventArgs e)
    {
        Answer = Answer.Discard;
        Close();
    }

    void Name_Changed(object s, TextChangedEventArgs e) => ErrorText.Text = "";
}
