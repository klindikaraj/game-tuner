using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace GameTuner;

/// <summary>Cursore con etichetta, valore modificabile da tastiera e segno sul valore normale.</summary>
public partial class SliderRow : UserControl
{
    static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    double normal;

    public SliderRow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AutomationProperties.SetName(Bar, Label);
            AutomationProperties.SetName(Box, Label + ", valore");
            AutomationProperties.SetAutomationId(Bar, Name + "Bar");
            AutomationProperties.SetAutomationId(Box, Name + "Box");
            ShowValue();
        };
    }

    public event RoutedPropertyChangedEventHandler<double>? ValueChanged;

    public string Label { get => (string)Caption.Content; set => Caption.Content = value; }
    public int Decimals { get; set; }
    public double Step { get => Bar.TickFrequency; set => Bar.TickFrequency = Bar.SmallChange = value; }
    public double Minimum { get => Bar.Minimum; set { Bar.Minimum = value; PlaceMark(); } }
    public double Maximum { get => Bar.Maximum; set { Bar.Maximum = value; PlaceMark(); } }
    public double Normal { get => normal; set { normal = value; PlaceMark(); } }
    public double Value { get => Bar.Value; set { Bar.Value = value; ShowValue(); } }

    public void Reset() => Value = Normal;

    void PlaceMark()
    {
        Below.Width = new GridLength(Math.Max(0, Normal - Minimum), GridUnitType.Star);
        Above.Width = new GridLength(Math.Max(0, Maximum - Normal), GridUnitType.Star);
    }

    /// <summary>null se il testo è valido. Accetta virgola o punto; un eventuale % finale viene ignorato.</summary>
    internal static string? Parse(string text, double min, double max, int decimals, out double value)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        var ok = double.TryParse(text.Trim().TrimEnd('%').Trim().Replace(',', '.'), style, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max && (decimals > 0 || value == Math.Truncate(value));
        value = Math.Round(value, decimals);
        return ok ? null : $"Scrivi un numero{(decimals == 0 ? " intero" : "")} da {min.ToString("0.##", Italian)} a {max.ToString("0.##", Italian)}.";
    }

    /// <summary>Acquisisce il testo digitato. Se non è valido il cursore non si muove.</summary>
    public void Commit()
    {
        if (Box.Text == Format()) { ShowError(null); return; }
        var error = Parse(Box.Text, Minimum, Maximum, Decimals, out var value);
        if (error == null) Value = value;
        else ShowError(error);
    }

    string Format() => Bar.Value.ToString(Decimals == 0 ? "0" : "0." + new string('0', Decimals), Italian);

    void ShowValue()
    {
        Box.Text = Format();
        ShowError(null);
    }

    void ShowError(string? text)
    {
        ErrorText.Text = text ?? "";
        ErrorText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Bar_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        ShowValue();
        ValueChanged?.Invoke(this, e);
    }

    void Bar_DoubleClick(object s, MouseButtonEventArgs e)
    {
        Mouse.Capture(null); // chiude il trascinamento iniziato dal secondo clic
        Reset();
        e.Handled = true;
    }

    void Box_LostFocus(object s, KeyboardFocusChangedEventArgs e) => Commit();

    void Box_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Commit();
        else if (e.Key == Key.Escape) ShowValue();
        else return;
        Box.SelectAll();
        e.Handled = true;
    }
}
