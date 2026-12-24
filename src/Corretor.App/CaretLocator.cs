using System.Runtime.InteropServices;

namespace Corretor.App;

/// <summary>
/// Descobre em que ponto da tela está o cursor de texto. Não existe um jeito que sirva
/// para todos os apps, então tentamos vários, do mais exato para o mais aproximado.
/// </summary>
internal sealed class CaretLocator(IUIAutomation automation)
{
    private const uint OBJID_CARET = 0xFFFFFFF8;
    private const int UIA_TextPatternId = 10014, UIA_BoundingRectanglePropertyId = 30001;

    /// <summary>Qual método funcionou da última vez. Aparece no menu da bandeja, para diagnóstico.</summary>
    public string LastMethod { get; private set; } = "";

    public Rectangle Locate(nint window)
    {
        (string Name, Func<nint, Rectangle?> Find)[] methods =
        [
            ("cursor do Windows", FromSystemCaret),    // apps clássicos
            ("acessibilidade (MSAA)", FromMsaa),       // Chrome, Edge, Electron
            ("seleção de texto (UIA)", FromSelection), // apps modernos
            ("campo em foco", FromFocusedElement),     // sem o cursor, pelo menos perto do campo
        ];

        foreach (var (name, find) in methods)
        {
            try
            {
                if (find(window) is not { } r || !IsPlausible(r)) continue;
                LastMethod = name;
                return r;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or NotImplementedException
                                          or ArgumentException or UnauthorizedAccessException)
            {
                // Este app não oferece este método
            }
        }

        LastMethod = "canto da janela";
        Native.GetWindowRect(window, out var bounds);
        return new Rectangle(bounds.Left + 40, bounds.Bottom - 120, 1, 1);
    }

    private static bool IsPlausible(Rectangle r) =>
        r.Height is > 2 and < 300 && SystemInformation.VirtualScreen.IntersectsWith(r with { Width = Math.Max(r.Width, 1) })
        && r.Location != Point.Empty;

    public static Native.GUITHREADINFO FocusInfo(nint window)
    {
        var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
        Native.GetGUIThreadInfo(Native.GetWindowThreadProcessId(window, out _), ref info);
        return info;
    }

    private static Rectangle? FromSystemCaret(nint window)
    {
        var info = FocusInfo(window);
        if (info.hwndCaret == 0) return null;
        var r = info.rcCaret.ToRectangle();
        var corner = r.Location;
        Native.ClientToScreen(info.hwndCaret, ref corner);
        return new Rectangle(corner, r.Size);
    }

    private static Rectangle? FromMsaa(nint window)
    {
        nint focus = FocusInfo(window).hwndFocus;
        int result = Native.AccessibleObjectFromWindow(focus != 0 ? focus : window, OBJID_CARET,
            typeof(Accessibility.IAccessible).GUID, out var caret);
        if (result != 0 || caret is null) return null;
        caret.accLocation(out int x, out int y, out int w, out int h, 0);
        return new Rectangle(x, y, w, h);
    }

    private Rectangle? FromSelection(nint window)
    {
        automation.GetFocusedElement(out var element);
        if (element is null) return null;
        element.GetCurrentPattern(UIA_TextPatternId, out object? pattern);
        if (pattern is not IUIAutomationTextPattern text) return null;
        text.GetSelection(out var ranges);
        if (ranges is null) return null;
        ranges.GetLength(out int count);
        if (count == 0) return null;
        ranges.GetElement(0, out var range);
        if (range is null) return null;

        range.GetBoundingRectangles(out double[]? r);
        if (r is not { Length: >= 4 })
        {
            // O cursor em si não tem largura; pegamos o caractere logo antes dele
            range.MoveEndpointByUnit(endpoint: 0, unit: 0, count: -1, out _);
            range.GetBoundingRectangles(out r);
        }
        if (r is not { Length: >= 4 }) return null;
        int last = r.Length - 4; // esquerda, topo, largura, altura
        return new Rectangle((int)(r[last] + r[last + 2]), (int)r[last + 1], 1, (int)r[last + 3]);
    }

    private Rectangle? FromFocusedElement(nint window)
    {
        automation.GetFocusedElement(out var element);
        if (element is null) return null;
        element.GetCurrentPropertyValue(UIA_BoundingRectanglePropertyId, out object value);
        return value is double[] { Length: 4 } r
            ? new Rectangle((int)r[0] + 8, (int)r[1], 1, (int)r[3])
            : null;
    }
}
