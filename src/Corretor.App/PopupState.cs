namespace Corretor.App;

/// <summary>
/// O que o hook precisa saber sobre a janela de sugestões para decidir, na hora,
/// se uma tecla é para ela ou para o app.
/// </summary>
internal sealed class PopupState
{
    private sealed record Shown(int Id, int Count, Rectangle Bounds);

    // Escritas pela interface, lidas pelo hook
    private volatile Shown? _shown;

    private const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;

    public void Show(int id, int count, Rectangle bounds) => _shown = new Shown(id, count, bounds);

    public void Hide() => _shown = null;

    /// <summary>
    /// Você começou outra palavra, então a sugestão ficou para trás. Vale já nesta tecla,
    /// sem esperar a janela sumir: um Tab logo em seguida é do app.
    /// </summary>
    public void TextTyped(char c)
    {
        if (char.IsLetterOrDigit(c)) _shown = null;
        AtShortcut = false; // se ainda for, a outra thread liga de novo em seguida
    }

    /// <summary>O que está digitado é exatamente um atalho de texto: até o Enter precisa esperar por ele.</summary>
    public volatile bool AtShortcut;

    public bool IsOver(Point p) => _shown is { } s && s.Bounds.Contains(p);

    public WorkItem? CommandFor(uint vk)
    {
        if (_shown is not { } shown) return null;
        bool ctrl = Down(VK_CONTROL), other = Down(VK_SHIFT) || Down(VK_MENU);
        if (other) return null;

        if (ctrl)
        {
            if (vk == '0') return new WorkItem.AddWord(shown.Id);
            int index = (int)vk - '1';
            return index >= 0 && index < shown.Count ? new WorkItem.Accept(shown.Id, index) : null;
        }
        return vk switch
        {
            VK_TAB when shown.Count > 0 => new WorkItem.Accept(shown.Id, 0),
            VK_ESCAPE => new WorkItem.Dismiss(ByUser: true),
            _ => null,
        };
    }

    private static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
}
