using System.Runtime.InteropServices;

namespace Corretor.App;

/// <summary>
/// Lê o texto em volta do cursor direto do app. Só é usado quando você clica ou anda com as setas,
/// porque aí as teclas digitadas não bastam para saber em que palavra o cursor está.
/// </summary>
internal sealed class CaretTextReader(IUIAutomation automation)
{
    private const int Before = 80, After = 40, MaxSelected = 40; // seleção maior não é uma palavra
    private const int UIA_TextPatternId = 10014, UIA_ValueIsReadOnlyPropertyId = 30046;
    private const int UIA_ControlTypePropertyId = 30003, UIA_AriaPropertiesPropertyId = 30102, UIA_DocumentControlTypeId = 50030;

    /// <param name="Text">O trecho em volta do cursor.</param>
    /// <param name="Caret">Onde o cursor está, dentro do trecho.</param>
    /// <param name="Selected">Quantos caracteres estão selecionados a partir dali.</param>
    /// <param name="MultiLine">Campo de texto livre. Usuário, busca e e-mail costumam ter uma linha só.</param>
    public readonly record struct Snapshot(string Text, int Caret, bool MultiLine, int Selected);

    /// <returns>Null se o app não informa, se há muito texto selecionado ou se o campo não é editável.</returns>
    public Snapshot? Read(nint window)
    {
        try
        {
            return FromEdit(window) ?? FromAutomation(window);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or NotImplementedException
                                      or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Caixas de texto clássicas do Windows
    private static Snapshot? FromEdit(nint window)
    {
        nint focus = CaretLocator.FocusInfo(window).hwndFocus;
        if (focus == 0 || !Native.ClassName(focus).Equals("Edit", StringComparison.OrdinalIgnoreCase)) return null;

        nint selection = Native.SendMessageTimeoutW(focus, Native.EM_GETSEL, 0, 0, Native.SMTO_ABORTIFHUNG, 200, out nint range) == 0 ? -1 : range;
        int start = (int)(selection & 0xFFFF), end = (int)(selection >> 16 & 0xFFFF);
        if (selection < 0 || end - start > MaxSelected) return null;

        var buffer = new char[0x10000];
        if (Native.SendMessageTimeoutW(focus, Native.WM_GETTEXT, buffer.Length, buffer, Native.SMTO_ABORTIFHUNG, 200, out nint length) == 0
            || end > length) return null;
        int from = Math.Max(0, start - Before), to = Math.Min((int)length, end + After);
        return new Snapshot(new string(buffer, from, to - from), start - from,
            (Native.GetWindowLongW(focus, Native.GWL_STYLE) & Native.ES_MULTILINE) != 0, end - start);
    }

    private Snapshot? FromAutomation(nint window)
    {
        automation.GetFocusedElement(out var element);
        if (element is null) return null;
        element.GetCurrentPropertyValue(UIA_ValueIsReadOnlyPropertyId, out object readOnly);
        if (readOnly is true) return null; // uma página que você está só lendo

        element.GetCurrentPattern(UIA_TextPatternId, out object? pattern);
        if (pattern is not IUIAutomationTextPattern text) return null;
        text.GetSelection(out var ranges);
        if (ranges is null) return null;
        ranges.GetLength(out int count);
        if (count != 1) return null;
        ranges.GetElement(0, out var caret);
        if (caret is null) return null;
        caret.GetText(MaxSelected + 1, out string? selected);
        selected ??= "";
        if (selected.Length > MaxSelected) return null;

        const int start = 0, end = 1, character = 0;
        caret.Clone(out var left);
        left.MoveEndpointByUnit(start, character, -Before, out _);
        left.GetText(-1, out string? before);
        before = before is null || before.Length < selected.Length ? "" : before[..^selected.Length];
        caret.Clone(out var right);
        right.MoveEndpointByUnit(end, character, After, out _);
        right.GetText(-1, out string? after); // inclui a seleção

        element.GetCurrentPropertyValue(UIA_ControlTypePropertyId, out object type);
        element.GetCurrentPropertyValue(UIA_AriaPropertiesPropertyId, out object aria);
        nint focus = CaretLocator.FocusInfo(window).hwndFocus;
        bool multiLine = type is UIA_DocumentControlTypeId || aria is string s && s.Contains("multiline=true")
            || Native.ClassName(focus).Contains("edit", StringComparison.OrdinalIgnoreCase)
            && (Native.GetWindowLongW(focus, Native.GWL_STYLE) & Native.ES_MULTILINE) != 0;
        return new Snapshot(before + (after ?? selected), before.Length, multiLine, selected.Length);
    }
}
