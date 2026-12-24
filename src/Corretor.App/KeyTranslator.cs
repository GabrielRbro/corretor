using Corretor.Core;

namespace Corretor.App;

/// <summary>Transforma o código de uma tecla no caractere que ela produz no layout em uso.</summary>
internal sealed class KeyTranslator
{
    private const int VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_PACKET = 0xE7;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    // "Não altere o estado do teclado" (Windows 10 1607+). Sem isso, o hook estragaria
    // os acentos em todos os programas.
    private const uint KeepKeyboardState = 0x4;

    // Esta thread não recebe teclas pelo caminho normal, então o GetKeyState dela pode ficar
    // desatualizado. Lemos o Caps Lock uma vez e depois acompanhamos a tecla.
    private bool _capsLock = (Native.GetKeyState(VK_CAPITAL) & 1) != 0;

    private readonly DeadKeyComposer _composer = new();
    private readonly byte[] _state = new byte[256];
    private readonly char[] _buffer = new char[8];

    public void Reset() => _composer.Reset();

    /// <summary>True logo depois de uma tecla de acento, enquanto a letra não vem.</summary>
    public bool AccentPending => _composer.IsPending;

    public IEnumerable<KeyInput> Translate(uint vk, uint scan, nint window)
    {
        // Dentro do hook, "Down" ainda é o estado anterior: se já estava pressionada, é só repetição
        if (vk == VK_CAPITAL && !Down(VK_CAPITAL)) _capsLock = !_capsLock;
        if (IsModifierOrMedia(vk)) return [];

        // Emojis, teclado virtual e afins mandam o caractere pronto no lugar do scan code
        if (vk == VK_PACKET) return [KeyInput.Of((char)scan)];

        bool ctrl = Down(VK_CONTROL), alt = Down(VK_MENU);

        // Setas, Home, End, Page Up e Down (com Ctrl também). Com Shift é seleção de texto.
        if (vk is >= 0x21 and <= 0x28 && !alt && !Down(VK_SHIFT))
        {
            _composer.Reset();
            return [new KeyInput(KeyKind.Move)];
        }

        // AltGr aparece como Ctrl+Alt juntos, e esse digita texto. Só um deles é atalho.
        if (ctrl != alt || Down(VK_LWIN) || Down(VK_RWIN)) return Break();

        switch (vk)
        {
            case VK_BACK: return _composer.Cancel() ? [] : [new KeyInput(KeyKind.Backspace)];
            case VK_RETURN: _composer.Reset(); return [new KeyInput(KeyKind.Enter)];
            case VK_TAB: _composer.Reset(); return [new KeyInput(KeyKind.Tab)];
        }

        _state[VK_SHIFT] = Pressed(Down(VK_SHIFT));
        _state[VK_CONTROL] = Pressed(ctrl);
        _state[VK_MENU] = Pressed(alt);
        _state[VK_CAPITAL] = (byte)(_capsLock ? 1 : 0);

        nint layout = Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(window, out _));
        int count = Native.ToUnicodeEx(vk, scan, _state, _buffer, _buffer.Length, KeepKeyboardState, layout);

        if (count == 0) return Break(); // setas, Home, Delete, F5...
        string text = count < 0
            ? _composer.PressDead(_buffer[0])
            : _composer.Press(new string(_buffer, 0, count));

        return text.Any(char.IsControl) ? Break() : text.Select(KeyInput.Of).ToArray();
    }

    private KeyInput[] Break()
    {
        _composer.Reset();
        return [new KeyInput(KeyKind.Break)];
    }

    private static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    private static byte Pressed(bool down) => (byte)(down ? 0x80 : 0);

    private static bool IsModifierOrMedia(uint vk) => vk
        is VK_SHIFT or VK_CONTROL or VK_MENU or VK_CAPITAL or VK_LWIN or VK_RWIN
        or 0x90 or 0x91               // Num Lock, Scroll Lock
        or (>= 0xA0 and <= 0xB7);     // Shift/Ctrl/Alt esquerdo e direito, volume, mídia
}
