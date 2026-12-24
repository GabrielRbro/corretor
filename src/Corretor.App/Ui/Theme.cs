using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Corretor.App;

/// <summary>Cores da interface, seguindo o tema claro ou escuro do Windows.</summary>
internal sealed record Theme(bool IsDark, Color Back, Color Side, Color Card, Color Field, Color Line, Color Hover, Color Text, Color Faint, Color Accent, Color OnAccent)
{
    private static readonly Theme Light = new(false,
        Back: Rgb(0xF6F7F9), Side: Rgb(0xECEEF2), Card: Color.White, Field: Color.White, Line: Rgb(0xD9DDE3), Hover: Rgb(0xE2E6EC),
        Text: Rgb(0x1B1F24), Faint: Rgb(0x5B6470), Accent: Rgb(0x2563EB), OnAccent: Color.White);

    private static readonly Theme Dark = new(true,
        Back: Rgb(0x1E2024), Side: Rgb(0x17191C), Card: Rgb(0x282B30), Field: Rgb(0x1E2024), Line: Rgb(0x3B3F46), Hover: Rgb(0x2E3238),
        Text: Rgb(0xF1F3F5), Faint: Rgb(0xA4ACB8), Accent: Rgb(0x6EA0FF), OnAccent: Rgb(0x10141C));

    public static Theme Current =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0
            ? Dark : Light;

    private static Color Rgb(int value) => Color.FromArgb(255, Color.FromArgb(value));

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Contorno de quem está com o foco do teclado.</summary>
    public void DrawFocus(Control control, Graphics g)
    {
        using var path = Rounded(new RectangleF(1, 1, control.Width - 3, control.Height - 3), control.LogicalToDeviceUnits(6));
        using var pen = new Pen(control is RadioButton or CheckBox ? Text : Accent, control.LogicalToDeviceUnits(1) * 1.5f);
        g.DrawPath(pen, path);
    }

    // Um "ã" em um círculo, desenhado aqui para não precisar de um arquivo de ícone
    public static Bitmap Logo(int size)
    {
        var image = new Bitmap(size, size);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var back = new SolidBrush(Light.Accent);
        g.FillEllipse(back, 0, 0, size - 1, size - 1);
        using var font = new Font("Segoe UI", size * 0.66f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("ã", font, Brushes.White, new RectangleF(0, -size * 0.06f, size, size), center);
        return image;
    }

    public static Icon AppIcon()
    {
        using var image = Logo(32);
        return Icon.FromHandle(image.GetHicon());
    }
}
