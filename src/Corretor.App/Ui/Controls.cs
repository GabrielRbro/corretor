using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Corretor.App;

// Controles desenhados por nós. Todos herdam dos padrões do Windows, então
// teclado (Tab, Espaço, Enter) e leitores de tela continuam funcionando.

/// <summary>Chave liga/desliga.</summary>
internal sealed class Toggle : CheckBox
{
    private readonly Theme _theme;

    public Toggle(Theme theme, bool value, Action<bool> changed)
    {
        _theme = theme;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = false;
        Size = LogicalToDeviceUnits(new Size(44, 24));
        Cursor = Cursors.Hand;
        Checked = value;
        CheckedChanged += (_, _) => changed(Checked);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float p = LogicalToDeviceUnits(2);
        var track = new RectangleF(p, p, Width - 2 * p - 1, Height - 2 * p - 1);
        using var path = Theme.Rounded(track, track.Height / 2);
        if (Checked)
        {
            using var fill = new SolidBrush(_theme.Accent);
            g.FillPath(fill, path);
        }
        else
        {
            using var pen = new Pen(_theme.Faint, LogicalToDeviceUnits(1) * 1.4f);
            g.DrawPath(pen, path);
        }
        float knob = track.Height - LogicalToDeviceUnits(Checked ? 6 : 8);
        float y = track.Y + (track.Height - knob) / 2, margin = y - track.Y;
        using var dot = new SolidBrush(Checked ? _theme.OnAccent : _theme.Faint);
        g.FillEllipse(dot, Checked ? track.Right - knob - margin : track.X + margin, y, knob, knob);

        if (Focused && ShowFocusCues) _theme.DrawFocus(this, g);
    }
}

/// <summary>Botão chapado. O principal é preenchido com a cor de destaque.</summary>
internal sealed class FlatButton : Button
{
    private readonly Theme _theme;
    private readonly bool _primary;
    private bool _over;

    public FlatButton(Theme theme, string text, Action click, bool primary = false)
    {
        (_theme, _primary) = (theme, primary);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Text = text;
        Cursor = Cursors.Hand;
        Height = LogicalToDeviceUnits(34);
        Margin = new Padding(0, 0, LogicalToDeviceUnits(8), 0);
        Click += (_, _) => click();
        FitWidth();
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitWidth(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitWidth(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _over = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _over = false; Invalidate(); }

    private void FitWidth() => Width = TextRenderer.MeasureText(Text, Font).Width + LogicalToDeviceUnits(28);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? _theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), LogicalToDeviceUnits(6));
        var back = !Enabled ? _theme.Back : _primary ? (_over ? ControlPaint.Light(_theme.Accent, 0.2f) : _theme.Accent) : _over ? _theme.Hover : _theme.Card;
        using var fill = new SolidBrush(back);
        g.FillPath(fill, path);
        if (!_primary || !Enabled)
        {
            using var pen = new Pen(_theme.Line);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, !Enabled ? _theme.Faint : _primary ? _theme.OnAccent : _theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) _theme.DrawFocus(this, g);
    }
}

/// <summary>Uma página do menu lateral.</summary>
internal sealed class NavItem : RadioButton
{
    private readonly Theme _theme;
    private bool _over;

    public NavItem(Theme theme, string text)
    {
        _theme = theme;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Text = text;
        AutoSize = false;
        Dock = DockStyle.Top;
        Height = LogicalToDeviceUnits(38);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _over = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _over = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_theme.Side);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Checked || _over)
        {
            using var path = Theme.Rounded(new RectangleF(0, 1, Width - 1, Height - 3), LogicalToDeviceUnits(6));
            using var fill = new SolidBrush(Checked ? _theme.Card : _theme.Hover);
            g.FillPath(fill, path);
        }
        using var bold = Checked ? new Font(Font, FontStyle.Bold) : null;
        var area = new Rectangle(LogicalToDeviceUnits(14), 0, Width - LogicalToDeviceUnits(14), Height);
        TextRenderer.DrawText(g, Text, bold ?? Font, area, _theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) _theme.DrawFocus(this, g);
    }
}

/// <summary>Um cartão com título, explicação e, à direita, o controle que muda a opção.</summary>
internal sealed class SettingRow : Panel
{
    private readonly Theme _theme;
    private readonly Control? _control;
    private readonly string _title;
    private string _description;

    public SettingRow(Theme theme, string title, string description, Control? control = null)
    {
        (_theme, _title, _description, _control) = (theme, title, description, control);
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Top;
        BackColor = theme.Back;
        if (control is null) return;
        control.AccessibleName = title;
        control.AccessibleDescription = description;
        Controls.Add(control);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Description
    {
        get => _description;
        set { _description = value; PerformLayout(); Invalidate(); }
    }

    private int Pad => LogicalToDeviceUnits(16);
    private int Gap => LogicalToDeviceUnits(8); // espaço até o próximo cartão
    private int TextWidth => Math.Max(50, Width - 2 * Pad - (_control is null ? 0 : _control.Width + Pad));

    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        using var bold = new Font(Font, FontStyle.Bold);
        int title = TextRenderer.MeasureText(_title, bold).Height;
        int text = _description == "" ? 0 : TextRenderer.MeasureText(_description, Font, new Size(TextWidth, 0), Wrap).Height + LogicalToDeviceUnits(2);
        int card = Math.Max(title + text, _control?.Height ?? 0) + 2 * LogicalToDeviceUnits(12);
        if (Height != card + Gap) Height = card + Gap;
        if (_control is not null) _control.Location = new Point(Width - Pad - _control.Width, (card - _control.Height) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 2, Height - Gap - 2), LogicalToDeviceUnits(8));
        using var fill = new SolidBrush(_theme.Card);
        using var pen = new Pen(_theme.Line);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        using var bold = new Font(Font, FontStyle.Bold);
        var titleSize = TextRenderer.MeasureText(_title, bold);
        int content = titleSize.Height + (_description == "" ? 0
            : TextRenderer.MeasureText(_description, Font, new Size(TextWidth, 0), Wrap).Height + LogicalToDeviceUnits(2));
        int y = (Height - Gap - content) / 2;
        TextRenderer.DrawText(g, _title, bold, new Point(Pad, y), _theme.Text, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _description, Font, new Rectangle(Pad, y + titleSize.Height + LogicalToDeviceUnits(2), TextWidth, Height), _theme.Faint, Wrap);
    }
}

/// <summary>Duas ou mais opções lado a lado, só uma marcada.</summary>
internal sealed class Choice : FlowLayoutPanel
{
    public Choice(Theme theme, string[] options, int selected, Action<int> changed)
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        BackColor = theme.Card;
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            var option = new Option(theme, options[i]) { Checked = i == selected };
            option.CheckedChanged += (_, _) => { if (option.Checked) changed(index); };
            Controls.Add(option);
        }
    }

    private sealed class Option : RadioButton
    {
        private readonly Theme _theme;

        public Option(Theme theme, string text)
        {
            _theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AutoSize = false;
            Cursor = Cursors.Hand;
            Margin = new Padding(LogicalToDeviceUnits(4), 0, 0, 0);
            Height = LogicalToDeviceUnits(32);
            FitWidth();
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitWidth(); }

        private void FitWidth()
        {
            using var bold = new Font(Font, FontStyle.Bold);
            Width = TextRenderer.MeasureText(Text, bold).Width + LogicalToDeviceUnits(20);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), LogicalToDeviceUnits(6));
            if (Checked)
            {
                using var fill = new SolidBrush(_theme.Accent);
                g.FillPath(fill, path);
            }
            else
            {
                using var pen = new Pen(_theme.Line);
                g.DrawPath(pen, path);
            }
            using var bold = Checked ? new Font(Font, FontStyle.Bold) : null;
            TextRenderer.DrawText(g, Text, bold ?? Font, ClientRectangle, Checked ? _theme.OnAccent : _theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues) _theme.DrawFocus(this, g);
        }
    }
}

/// <summary>Lista com busca. Delete remove os itens marcados.</summary>
internal sealed class ItemList<T> : Panel where T : notnull
{
    private readonly Theme _theme;
    private readonly ListBox _list;
    private readonly Func<T, (string Main, string Detail)> _describe;
    private readonly string _empty;
    private IReadOnlyList<T> _items = [];
    private string _filter = "";

    public event Action? SelectionChanged;
    public event Action? DeletePressed;

    public ItemList(Theme theme, string name, string empty, Func<T, (string, string)> describe)
    {
        (_theme, _empty, _describe) = (theme, empty, describe);
        Dock = DockStyle.Fill;
        BackColor = theme.Line; // aparece como borda de 1 pixel
        Padding = new Padding(1);
        _list = new ListBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = theme.Card, ForeColor = theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = LogicalToDeviceUnits(30), IntegralHeight = false,
            SelectionMode = SelectionMode.MultiExtended, AccessibleName = name,
        };
        _list.DrawItem += Draw;
        _list.SelectedIndexChanged += (_, _) => { _list.Invalidate(); SelectionChanged?.Invoke(); };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeletePressed?.Invoke(); };
        // Encolheu: o item escolhido continua à vista
        _list.SizeChanged += (_, _) =>
        {
            int visible = Math.Max(1, _list.ClientSize.Height / _list.ItemHeight);
            if (_list.SelectedIndex >= _list.TopIndex + visible) _list.TopIndex = _list.SelectedIndex - visible + 1;
        };
        Controls.Add(_list);
    }

    public IReadOnlyList<T> Selected => _list.SelectedItems.Cast<object>().OfType<T>().ToList();

    public void Select(T item)
    {
        int index = _list.Items.IndexOf(item);
        if (index < 0) return;
        _list.ClearSelected();
        _list.SelectedIndex = index;
    }

    public void Show(IReadOnlyList<T> items, string filter)
    {
        (_items, _filter) = (items, filter.Trim());
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in _items)
            if (_describe(item).Main.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)) _list.Items.Add(item);
        if (_list.Items.Count == 0) _list.Items.Add(_filter == "" ? _empty : "Nada encontrado.");
        _list.EndUpdate();
        SelectionChanged?.Invoke();
    }

    private void Draw(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool message = _list.Items[e.Index] is not T || (typeof(T) == typeof(string) && _items.Count(i => _describe(i).Main.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)) == 0);
        bool selected = !message && e.State.HasFlag(DrawItemState.Selected);
        using var back = new SolidBrush(selected ? _theme.Accent : _theme.Card);
        e.Graphics.FillRectangle(back, e.Bounds);
        var (main, detail) = message ? (_list.Items[e.Index].ToString()!, "") : _describe((T)_list.Items[e.Index]);
        var area = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(12), 0);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, main, Font, area, selected ? _theme.OnAccent : message ? _theme.Faint : _theme.Text, flags);
        TextRenderer.DrawText(e.Graphics, detail, Font, area, selected ? _theme.OnAccent : _theme.Faint, flags | TextFormatFlags.Right);
    }
}
