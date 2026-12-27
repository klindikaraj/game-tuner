using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameTuner;

/// <summary>Immagine di prova disegnata dal codice e stima dell'effetto di un preset. Non legge né modifica lo schermo.</summary>
static class Preview
{
    public const int Width = 480, Height = 270;

    /// <summary>Pixel BGRX dopo saturazione (stimata) e curva (la stessa inviata a Windows).</summary>
    /// <param name="dvc">null = saturazione non disponibile.</param>
    /// <param name="useCurve">false con HDR attivo.</param>
    public static byte[] Apply(byte[] source, Preset p, DvcInfo? dvc, bool useCurve)
    {
        var ramp = (useCurve ? p : Preset.Neutral).Ramp();
        // Stima: grigio al minimo, invariato al valore normale, doppia distanza dal grigio al massimo.
        double level = dvc == null ? 0 : Math.Clamp(p.Saturation, dvc.Min, dvc.Max);
        var k = dvc == null || level == dvc.Default ? 1
            : level > dvc.Default ? 1 + (level - dvc.Default) / (dvc.Max - dvc.Default)
            : (level - dvc.Min) / (dvc.Default - dvc.Min);

        var result = new byte[source.Length];
        for (var i = 0; i < source.Length; i += 4)
        {
            double b = source[i], g = source[i + 1], r = source[i + 2], gray = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            result[i] = Map(b, 2);
            result[i + 1] = Map(g, 1);
            result[i + 2] = Map(r, 0);

            byte Map(double value, int channel) =>
                (byte)Math.Round(ramp[channel * 256 + (int)Math.Round(Math.Clamp(gray + (value - gray) * k, 0, 255))] / 257.0);
        }
        return result;
    }

    public static BitmapSource ToImage(byte[] pixels)
    {
        var image = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, pixels, Width * 4);
        image.Freeze();
        return image;
    }

    /// <summary>Valle al tramonto: cielo sfumato, colori vivi, toni pelle, interno in ombra e scala di grigi.</summary>
    public static byte[] Scene()
    {
        static SolidColorBrush C(uint rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        static Brush Down(uint top, uint bottom) => new LinearGradientBrush(C(top).Color, C(bottom).Color, 90);

        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            void Shape(Brush fill, string path) => d.DrawGeometry(fill, null, Geometry.Parse(path));
            void Box(Brush fill, double x, double y, double w, double h) => d.DrawRectangle(fill, null, new Rect(x, y, w, h));
            void Dot(Brush fill, double x, double y, double rx, double ry) => d.DrawEllipse(fill, null, new Point(x, y), rx, ry);

            // Cielo, sole, montagne, lago, prato
            Box(new LinearGradientBrush([new(C(0x2F5E9E).Color, 0), new(C(0x86A9C9).Color, 0.55), new(C(0xF0B98A).Color, 1)], 90), 0, 0, 480, 150);
            Dot(C(0xFFE9B8), 300, 112, 17, 17);
            Shape(Down(0x6F86A8, 0x9AA3B4), "M0,128 L58,78 L96,108 L150,58 L214,120 L262,92 L322,132 L390,84 L480,134 L480,160 L0,160Z");
            Shape(C(0xE4EAF0), "M150,58 L133,74 L144,72 L151,80 L159,71 L170,77Z M390,84 L376,93 L387,93 L394,99 L404,94Z");
            Shape(Down(0x47705A, 0x35573F), "M0,146 Q70,122 150,144 T310,142 T480,138 L480,200 L0,200Z");
            Shape(Down(0xC79B80, 0x4E7FA0), "M150,160 Q240,148 350,158 L392,186 Q260,196 126,184Z");
            Shape(Down(0x6C9A48, 0x3F6A34), "M0,176 Q120,166 220,186 T480,176 L480,240 L0,240Z");

            // Mongolfiere e fiori: colori saturi e tenui
            Dot(C(0xC8443C), 206, 52, 22, 25); Dot(C(0xE8B23F), 206, 52, 11, 25); Dot(C(0xC8443C), 206, 52, 4, 25);
            Shape(C(0x7A5230), "M200,84 L212,84 L210,92 L202,92Z");
            Dot(C(0x2E8C8A), 352, 38, 13, 15); Dot(C(0xB9D8CF), 352, 38, 5, 15);
            Shape(C(0x7A5230), "M348,57 L356,57 L355,62 L349,62Z");
            uint[] petals = [0xD84B6A, 0xE9C243, 0x8C5BB5, 0xE07B39];
            for (var i = 0; i < 26; i++) Dot(C(petals[i % 4]), 166 + i * 37 % 306, 204 + i * 13 % 30, 2.6, 2.6);

            // Tre figure: toni pelle diversi
            (uint Skin, uint Hair, uint Shirt)[] people = [(0xF0C8A8, 0x8A5A33, 0x3C6FB0), (0xC68A5E, 0x2E211B, 0xD9A441), (0x74492F, 0x1D1614, 0xA8433F)];
            for (var i = 0; i < 3; i++)
            {
                double x = 300 + i * 52;
                Shape(C(people[i].Shirt), FormattableString.Invariant($"M{x - 18},236 Q{x - 17},199 {x},199 Q{x + 17},199 {x + 18},236Z"));
                Dot(C(people[i].Hair), x, 177, 13.5, 14.5);
                Dot(C(people[i].Skin), x, 182, 11, 13);
            }

            // Capanno in ombra: qui si vedono gamma e luminosità
            Shape(C(0x3A2A22), "M0,112 L66,82 L142,112 L142,120 L0,120Z");
            Box(Down(0x2A211D, 0x1C1715), 6, 118, 130, 122);
            Box(Down(0x100E0F, 0x070708), 22, 134, 98, 106);
            Box(C(0x1B1512), 30, 196, 34, 44); Box(C(0x241B15), 32, 199, 30, 3);
            Box(C(0x14181C), 72, 176, 40, 4); Box(C(0x182028), 78, 158, 8, 18); Box(C(0x2A1618), 90, 162, 9, 14); Box(C(0x15221A), 102, 166, 7, 10);
            Dot(C(0x201C1A), 92, 222, 15, 17);

            // Scala di grigi e campioni, a tutta larghezza: confrontabili ai due lati del divisore
            for (var i = 0; i < 12; i++) { var v = (byte)(i * 255 / 11); Box(new SolidColorBrush(Color.FromRgb(v, v, v)), i * 40, 234, 40.5, 18); }
            uint[] chips = [0xB23A3A, 0xD98236, 0xD9C24A, 0x4E9A4E, 0x3F9C9C, 0x3C62B0, 0x7A4FA3, 0xC25B8E];
            for (var i = 0; i < 8; i++) Box(C(chips[i]), i * 60, 252, 60.5, 18);
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[Width * Height * 4];
        bitmap.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }
}
