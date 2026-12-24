using System.ComponentModel;
using System.Runtime.InteropServices;
using Corretor.Core;

namespace Corretor.App;

/// <summary>
/// Hooks globais de teclado e mouse. O Windows espera a resposta deles a cada tecla do
/// sistema inteiro, e remove em silêncio um hook que demora. Por isso aqui só traduzimos
/// a tecla e entregamos adiante: a ortografia roda em outra thread.
/// </summary>
internal sealed class InputHook(PopupState popup, Action<WorkItem> post)
{
    private readonly KeyTranslator _translator = new();
    private readonly HashSet<uint> _swallowed = [];
    private uint _threadId;

    /// <summary>Bloqueia até <see cref="Stop"/>. Hooks deste tipo exigem um loop de mensagens na thread.</summary>
    public void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        // As variáveis mantêm os delegates vivos: se o GC os coletasse, o Windows chamaria memória liberada
        Native.HookProc keyboard = OnKeyboard, mouse = OnMouse;
        nint module = Native.GetModuleHandleW(null);

        nint keyboardHook = Install(Native.WH_KEYBOARD_LL, keyboard, module);
        nint mouseHook = Install(Native.WH_MOUSE_LL, mouse, module);

        while (Native.GetMessageW(out _, 0, 0, 0) > 0) { }

        Native.UnhookWindowsHookEx(keyboardHook);
        Native.UnhookWindowsHookEx(mouseHook);
        GC.KeepAlive(keyboard);
        GC.KeepAlive(mouse);
    }

    public void Stop() => Native.PostThreadMessageW(_threadId, Native.WM_QUIT, 0, 0);

    private static nint Install(int kind, Native.HookProc proc, nint module)
    {
        nint hook = Native.SetWindowsHookExW(kind, proc, module, 0);
        return hook != 0 ? hook : throw new Win32Exception();
    }

    private nint OnKeyboard(int code, nint wParam, nint lParam)
    {
        if (code < 0) return Native.CallNextHookEx(0, code, wParam, lParam);
        var key = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);

        // As teclas que nós mesmos mandamos para corrigir não contam
        if (key.dwExtraInfo == TextInjector.Signature) return Native.CallNextHookEx(0, code, wParam, lParam);

        if (wParam is Native.WM_KEYUP or Native.WM_SYSKEYUP)
            // O app não viu essa tecla descer, então também não deve vê-la subir
            return _swallowed.Remove(key.vkCode) ? 1 : Native.CallNextHookEx(0, code, wParam, lParam);

        if (_swallowed.Contains(key.vkCode)) return 1; // repetição de uma tecla que ficou para nós

        if (popup.CommandFor(key.vkCode) is { } command)
        {
            _swallowed.Add(key.vkCode);
            post(command);
            return 1; // diferente de zero: a tecla não chega ao app
        }

        nint window = Native.GetForegroundWindow();
        var inputs = _translator.Translate(key.vkCode, key.scanCode, window).ToList();
        bool startsWord = _translator.AccentPending || inputs is [{ Kind: KeyKind.Char } first, ..] && char.IsLetterOrDigit(first.Char);

        bool addSpace = popup.SmartSpace && startsWord;
        if (startsWord || inputs.Count > 0) popup.SmartSpace = false; // qualquer outra tecla desliga; Shift sozinho não
        if (addSpace) post(new WorkItem.Key(KeyInput.Of(' '), window));

        foreach (var input in inputs)
        {
            if (input.Kind == KeyKind.Char) popup.TextTyped(input.Char);
            post(new WorkItem.Key(input, window));
        }
        if (!addSpace) return Native.CallNextHookEx(0, code, wParam, lParam);

        // O espaço precisa chegar antes da letra. Como a letra já está a caminho, seguramos ela e mandamos as duas em ordem.
        TextInjector.SpaceThen(key);
        return 1;
    }

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && wParam is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
        {
            // Um clique pode mover o cursor de texto para qualquer lugar, a não ser que seja na nossa janela
            var mouse = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if (!popup.IsOver(mouse.pt))
            {
                _translator.Reset();
                popup.SmartSpace = false;
                var kind = wParam == Native.WM_LBUTTONDOWN ? KeyKind.Move : KeyKind.Break;
                post(new WorkItem.Key(new KeyInput(kind), Native.GetForegroundWindow()));
            }
        }
        return Native.CallNextHookEx(0, code, wParam, lParam);
    }
}
