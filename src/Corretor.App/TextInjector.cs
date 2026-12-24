using System.Runtime.InteropServices;
using Corretor.Core;

namespace Corretor.App;

/// <summary>Corrige o texto do jeito que funciona em qualquer app: apagando e digitando.</summary>
internal static class TextInjector
{
    /// <summary>Marca as teclas que nós enviamos, para o hook não confundi-las com as suas.</summary>
    public const nuint Signature = 0x436F7272; // "Corr"

    /// <summary>Marca as teclas suas que seguramos e devolvemos: estas o hook trata como suas.</summary>
    public const nuint ReplaySignature = Signature + 1;

    private const ushort VK_BACK = 0x08, VK_RIGHT = 0x27, VK_RETURN = 0x0D, VK_PACKET = 0xE7, VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1;
    // Ctrl, Shift e Alt, esquerdos e direitos
    private static readonly ushort[] Modifiers = [0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5];

    public static bool AnyModifierDown() => Modifiers.Any(vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);

    /// <param name="moveRight">Quantas letras andar antes, quando o cursor está no meio da palavra.</param>
    public static void Apply(Edit edit, int moveRight = 0)
    {
        var inputs = new List<Native.INPUT>();

        // Quem escolheu com Ctrl+2 ainda está com o Ctrl apertado, e Ctrl+Backspace apagaria a palavra toda
        var held = Modifiers.Where(vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0).ToList();
        foreach (ushort vk in held) inputs.Add(Key(vk, 0, Native.KEYEVENTF_KEYUP));

        for (int i = 0; i < moveRight; i++)
        {
            inputs.Add(Key(VK_RIGHT, 0x4D, Native.KEYEVENTF_EXTENDEDKEY));
            inputs.Add(Key(VK_RIGHT, 0x4D, Native.KEYEVENTF_EXTENDEDKEY | Native.KEYEVENTF_KEYUP));
        }
        for (int i = 0; i < edit.Backspaces; i++)
        {
            inputs.Add(Key(VK_BACK, 0x0E, 0));
            inputs.Add(Key(VK_BACK, 0x0E, Native.KEYEVENTF_KEYUP));
        }
        foreach (char c in edit.Insert)
        {
            if (c == '\n')
            {
                // Um Enter enviaria a mensagem em muitos apps
                inputs.AddRange([Key(VK_LSHIFT, 0x2A, 0), Key(VK_RETURN, 0x1C, 0), Key(VK_RETURN, 0x1C, Native.KEYEVENTF_KEYUP), Key(VK_LSHIFT, 0x2A, Native.KEYEVENTF_KEYUP)]);
                continue;
            }
            inputs.Add(Key(0, c, Native.KEYEVENTF_UNICODE));
            inputs.Add(Key(0, c, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
        }

        // No Shift+Enter, o Shift ainda precisa valer para o Enter que vem depois
        foreach (ushort vk in held)
            if (vk is VK_LSHIFT or VK_RSHIFT) inputs.Add(Key(vk, 0, 0));
        Send(inputs);
    }

    /// <summary>Digita um espaço e repete a tecla que você acabou de apertar (inclusive se for um acento).</summary>
    public static void SpaceThen(Native.KBDLLHOOKSTRUCT key)
    {
        Send([Key(0, ' ', Native.KEYEVENTF_UNICODE), Key(0, ' ', Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP), Again(key, up: false, Signature)]);
    }

    /// <summary>Devolve ao Windows uma tecla sua que seguramos.</summary>
    public static void Replay(Native.KBDLLHOOKSTRUCT key, bool up) => Send([Again(key, up, ReplaySignature)]);

    private static Native.INPUT Again(Native.KBDLLHOOKSTRUCT key, bool up, nuint signature)
    {
        uint flags = (up ? Native.KEYEVENTF_KEYUP : 0) | (key.flags & Native.KEYEVENTF_EXTENDEDKEY);
        // VK_PACKET (emoji, teclado virtual) traz o caractere no lugar do scan code
        var input = key.vkCode == VK_PACKET
            ? Key(0, (ushort)key.scanCode, flags | Native.KEYEVENTF_UNICODE)
            : Key((ushort)key.vkCode, (ushort)key.scanCode, flags);
        input.data.keyboard.dwExtraInfo = signature;
        return input;
    }

    private static void Send(List<Native.INPUT> inputs) =>
        Native.SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Native.INPUT>());

    private static Native.INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        type = 1,
        data = new() { keyboard = new() { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Signature } },
    };
}
