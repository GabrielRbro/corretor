using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Corretor.App;

/// <summary>
/// A lista de sugestões ao lado do cursor. Nunca recebe o foco: se recebesse,
/// o app em que você digita o perderia.
/// </summary>
internal sealed class SuggestionPopup : Form
{
    private sealed record Row(string Text, string Shortcut, WorkItem Command, bool Main);

    private readonly PopupState _state;
    private readonly Action<WorkItem> _post;
    private readonly System.Windows.Forms.Timer _autoHide = new() { Interval = 8000 };

    private List<Row> _rows = [];
    private int _hover = -1;
    private float _scale = 1;
    private bool _dark;
    private Font _main = new("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
    private Font _normal = new("Segoe UI", 14, GraphicsUnit.Pixel);
    private Font _small = new("Segoe UI", 11, GraphicsUnit.Pixel);

    public SuggestionPopup(PopupState state, Action<WorkItem> post)
    {
        (_state, _post) = (state, post);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        _autoHide.Tick += (_, _) => post(new WorkItem.Dismiss());
        _ = Handle; // cria a janela já, para outras threads poderem usar BeginInvoke
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE)
        {
            m.Result = Native.MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Cantos arredondados no Windows 11; no 10 a chamada é ignorada
        Native.DwmSetWindowAttribute(Handle, 33, 3, sizeof(int));
    }

    /// <param name="word">A palavra que pode ir para o dicionário, ou null em atalhos de texto.</param>
    public void ShowFor(int id, string? word, IReadOnlyList<string> suggestions, Rectangle caret)
    {
        _rows = suggestions.Select((s, i) => new Row(s, i == 0 ? "Tab" : $"Ctrl+{i + 1}", new WorkItem.Accept(id, i), i == 0)).ToList();
        if (word is not null) _rows.Add(new Row($"Adicionar “{word}” ao dicionário", "Ctrl+0", new WorkItem.AddWord(id), false));
        _hover = -1;
        _dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
        ApplyScale(caret.Location);

        int textWidth = _rows.Max(r => TextRenderer.MeasureText(r.Text, FontOf(r)).Width);
        int shortcutWidth = _rows.Max(r => TextRenderer.MeasureText(r.Shortcut, _small).Width);
        var size = new Size(textWidth + shortcutWidth + Px(40), Px(8) + _rows.Count * RowHeight);

        // Embaixo do cursor; se não couber, em cima
        var screen = Screen.FromPoint(caret.Location).WorkingArea;
        int x = Math.Clamp(caret.Left - Px(12), screen.Left, Math.Max(screen.Left, screen.Right - size.Width));
        int y = caret.Bottom + Px(6);
        if (y + size.Height > screen.Bottom) y = Math.Max(screen.Top, caret.Top - Px(6) - size.Height);

        const nint topMost = -1;
        Native.SetWindowPos(Handle, topMost, x, y, size.Width, size.Height, Native.SWP_NOACTIVATE);
        if (!Visible) Show();
        Invalidate();
        _state.Show(id, suggestions.Count, new Rectangle(x, y, size.Width, size.Height));
        _autoHide.Stop();
        _autoHide.Start();
    }

    public void HidePopup()
    {
        _state.Hide();
        _autoHide.Stop();
        if (Visible) Hide();
    }

    private int RowHeight => Px(30);
    private int Px(int value) => (int)Math.Round(value * _scale);
    private Font FontOf(Row r) => r.Main ? _main : r.Command is WorkItem.AddWord ? _small : _normal;

    private void ApplyScale(Point at)
    {
        nint monitor = Native.MonitorFromPoint(at, 2);
        float scale = Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96f : 1;
        if (scale == _scale) return;
        _scale = scale;
        _main.Dispose(); _normal.Dispose(); _small.Dispose();
        _main = new Font("Segoe UI", 15 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _normal = new Font("Segoe UI", 14 * scale, GraphicsUnit.Pixel);
        _small = new Font("Segoe UI", 11 * scale, GraphicsUnit.Pixel);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var (back, text, faint, line, hover) = _dark
            ? (Color.FromArgb(43, 43, 43), Color.FromArgb(243, 243, 243), Color.FromArgb(170, 170, 170), Color.FromArgb(70, 70, 70), Color.FromArgb(62, 62, 62))
            : (Color.White, Color.FromArgb(27, 27, 27), Color.FromArgb(100, 100, 100), Color.FromArgb(214, 214, 214), Color.FromArgb(238, 238, 238));
        g.Clear(back);

        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var area = new Rectangle(0, Px(4) + i * RowHeight, ClientSize.Width, RowHeight);
            if (i == _hover)
            {
                using var brush = new SolidBrush(hover);
                g.FillRectangle(brush, Rectangle.Inflate(area, -Px(4), 0));
            }
            bool add = row.Command is WorkItem.AddWord;
            using var pen = new Pen(line);
            if (add && i > 0) g.DrawLine(pen, Px(12), area.Top, area.Right - Px(12), area.Top);

            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            var inner = Rectangle.Inflate(area, -Px(12), 0);
            TextRenderer.DrawText(g, row.Text, FontOf(row), inner, add ? faint : text, flags | TextFormatFlags.Left);
            TextRenderer.DrawText(g, row.Shortcut, _small, inner, faint, flags | TextFormatFlags.Right);
        }
        using var border = new Pen(line);
        g.SmoothingMode = SmoothingMode.None;
        g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    private int RowAt(Point p)
    {
        int i = (p.Y - Px(4)) / RowHeight;
        return p.Y >= Px(4) && i < _rows.Count ? i : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int row = RowAt(e.Location);
        if (row == _hover) return;
        _hover = row;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && RowAt(e.Location) is >= 0 and var row) _post(_rows[row].Command);
    }
}
