using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Corretor.Core;

namespace Corretor.App;

/// <summary>
/// Hooks globais de teclado e mouse. O Windows espera a resposta deles a cada tecla do
/// sistema inteiro, e remove em silêncio um hook que demora. Por isso aqui só traduzimos
/// a tecla e entregamos adiante: a ortografia roda em outra thread.
/// </summary>
internal sealed class InputHook(PopupState popup, Action<WorkItem> post, Func<nint, bool, bool> correctsBeforeLine, Func<nint, bool> shouldRest)
{
    private readonly KeyTranslator _translator = new();
    private readonly HashSet<uint> _swallowed = [];

    // Suas teclas que chegaram enquanto escrevíamos uma correção
    private readonly Queue<(Native.KBDLLHOOKSTRUCT Key, bool Up)> _held = new();
    private bool _writing;

    // Se a ortografia não responder nesse tempo, o Enter segue sem correção
    private const int MaxHold = 400; // ms
    private const int WM_RELEASE = Native.WM_APP + 1;
    private nuint _holdTimer;

    private sealed record Injection(Edit Edit, int MoveRight, long Sequence, bool SmartSpace, bool CanUndo)
    {
        public readonly ManualResetEventSlim Done = new();
        public bool Sent, TooSoon;
    }

    private volatile Injection? _injection;
    private long _sequence;

    // Depois que o hook libera uma tecla, o Windows ainda leva um instante para entregá-la ao app.
    // Escrever nesse intervalo poria a correção antes dela.
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(15);
    private long _lastKey; // relógio preciso: o TickCount só avança de 15 em 15 ms
    private bool _smartSpace, _canUndo;
    private uint _threadId;

    // Com o hook do mouse ligado, o Windows espera por nós a cada movimento. Só serve para saber se um clique
    // mudou o cursor de lugar, então só fica ligado enquanto você está escrevendo.
    private static readonly TimeSpan MouseRest = TimeSpan.FromMinutes(3);
    private const int MouseCheck = 20_000; // ms
    private nint _mouseHook, _module;
    private nuint _mouseTimer;
    private Native.HookProc? _onMouse;
    private bool _resting;

    /// <summary>Bloqueia até <see cref="Stop"/>. Hooks deste tipo exigem um loop de mensagens na thread.</summary>
    public void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        // As variáveis mantêm os delegates vivos: se o GC os coletasse, o Windows chamaria memória liberada
        Native.HookProc keyboard = OnKeyboard;
        _onMouse = OnMouse;
        _module = Native.GetModuleHandleW(null);

        nint keyboardHook = Install(Native.WH_KEYBOARD_LL, keyboard, _module);

        while (Native.GetMessageW(out var message, 0, 0, 0) > 0)
            if (message.message == Native.WM_APP) RunInjection();
            else if (message.message == Native.WM_TIMER && (nuint)message.wParam == _mouseTimer) CheckMouse();
            else if (message.message is WM_RELEASE or Native.WM_TIMER) ReleaseHeld();

        Native.UnhookWindowsHookEx(keyboardHook);
        StopMouse();
        GC.KeepAlive(keyboard);
    }

    private void WatchMouse()
    {
        if (_mouseHook != 0) return;
        _mouseHook = Native.SetWindowsHookExW(Native.WH_MOUSE_LL, _onMouse!, _module, 0);
        _mouseTimer = Native.SetTimer(0, 0, MouseCheck, 0);
    }

    private void CheckMouse()
    {
        if (SinceLastKey() > MouseRest || shouldRest(Native.GetForegroundWindow())) StopMouse();
    }

    private void StopMouse()
    {
        if (_mouseHook == 0) return;
        Native.UnhookWindowsHookEx(_mouseHook);
        Native.KillTimer(0, _mouseTimer);
        (_mouseHook, _mouseTimer) = (0, 0);
    }

    /// <summary>
    /// Digita a correção no app, a menos que você tenha digitado algo depois da tecla <paramref name="sequence"/>:
    /// nesse caso a conta de Backspaces estaria errada e retorna false.
    ///
    /// Só escreve quando a última tecla já teve tempo de chegar ao app. Roda na thread do hook de propósito. Como é ela que vê cada tecla sua antes do app,
    /// nenhuma pode se enfiar entre a conferência e o envio.
    /// </summary>
    /// <param name="smartSpace">Se a próxima tecla for uma letra, põe um espaço antes.</param>
    /// <param name="canUndo">Se a próxima tecla for Backspace, desfaz.</param>
    public bool TryType(Edit edit, long sequence, int moveRight = 0, bool smartSpace = false, bool canUndo = false)
    {
        while (true)
        {
            var wait = SettleTime - SinceLastKey();
            if (wait > TimeSpan.Zero) Thread.Sleep((int)wait.TotalMilliseconds + 1);

            var injection = new Injection(edit, moveRight, sequence, smartSpace, canUndo);
            _injection = injection;
            Native.PostThreadMessageW(_threadId, Native.WM_APP, 0, 0);
            injection.Done.Wait();
            if (!injection.TooSoon) return injection.Sent;
        }
    }

    private TimeSpan SinceLastKey() => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastKey));

    private void RunInjection()
    {
        if (_injection is not { } injection) return;
        _injection = null;
        injection.TooSoon = injection.Sequence == _sequence && SinceLastKey() < SettleTime;
        if (injection.Sequence == _sequence && !injection.TooSoon)
        {
            // Antes de escrever: as teclas seguradas já devem encontrar isto ligado
            (_smartSpace, _canUndo) = (injection.SmartSpace, injection.CanUndo);
            Write(() => TextInjector.Apply(injection.Edit, injection.MoveRight));
            injection.Sent = true;
        }
        injection.Done.Set();
    }

    /// <summary>
    /// Com um hook como este instalado, o Windows deixa teclas suas entrarem no meio das que enviamos.
    /// Então seguramos as que chegarem durante a escrita e devolvemos em seguida, na mesma ordem.
    /// </summary>
    private void Write(Action send)
    {
        if (_holdTimer != 0) Native.KillTimer(0, _holdTimer);
        _holdTimer = 0;
        _writing = true;
        try
        {
            send();
            while (_held.TryDequeue(out var held)) TextInjector.Replay(held.Key, held.Up);
        }
        finally { _writing = false; } // aconteça o que acontecer, o teclado não pode ficar preso
    }

    /// <summary>Segura esta tecla e as próximas até a ortografia terminar.</summary>
    private void Hold(Native.KBDLLHOOKSTRUCT key, nint window, NewLine kind)
    {
        _held.Enqueue((key, false));
        _writing = true;
        _holdTimer = Native.SetTimer(0, 0, MaxHold, 0);
        post(new WorkItem.BeforeNewLine(window, kind));
    }

    /// <summary>Terminou de olhar a última palavra: deixa a quebra de linha passar.</summary>
    public void Release() => Native.PostThreadMessageW(_threadId, WM_RELEASE, 0, 0);

    private void ReleaseHeld()
    {
        if (_holdTimer != 0) Write(() => { });
    }

    private void PostKey(KeyInput input, nint window) => post(new WorkItem.Key(input, window, ++_sequence));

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

        if (_writing && key.dwExtraInfo != TextInjector.ReplaySignature)
        {
            _held.Enqueue((key, wParam is Native.WM_KEYUP or Native.WM_SYSKEYUP));
            return 1;
        }

        // Pausado ou em um jogo: a tecla passa direto
        if (!_writing && _swallowed.Count == 0)
        {
            nint front = Native.GetForegroundWindow();
            if (shouldRest(front))
            {
                if (!_resting)
                {
                    _resting = true;
                    _smartSpace = _canUndo = false;
                    _translator.Reset();
                    StopMouse();
                    PostKey(new KeyInput(KeyKind.Break), front); // fecha a sugestão e esquece a palavra
                }
                return Native.CallNextHookEx(0, code, wParam, lParam);
            }
            _resting = false;
            WatchMouse();
        }

        if (key.vkCode == Native.VK_RETURN && key.dwExtraInfo != TextInjector.ReplaySignature && wParam == Native.WM_KEYDOWN
            && !Down(Native.VK_CONTROL) && !Down(Native.VK_MENU))
        {
            bool shift = Down(Native.VK_SHIFT);
            nint target = Native.GetForegroundWindow();
            bool corrects = correctsBeforeLine(target, shift);
            if (corrects || popup.AtShortcut)
            {
                Hold(key, target, !corrects ? NewLine.Plain : shift ? NewLine.Break : NewLine.Send);
                return 1;
            }
        }

        Interlocked.Exchange(ref _lastKey, Stopwatch.GetTimestamp());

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

        if (_canUndo && key.vkCode == Native.VK_BACK && !TextInjector.AnyModifierDown())
        {
            _canUndo = false;
            _swallowed.Add(key.vkCode);
            post(new WorkItem.Undo());
            return 1;
        }

        nint window = Native.GetForegroundWindow();
        var inputs = _translator.Translate(key.vkCode, key.scanCode, window).ToList();
        bool startsWord = _translator.AccentPending || inputs is [{ Kind: KeyKind.Char } first, ..] && char.IsLetterOrDigit(first.Char);

        bool addSpace = _smartSpace && startsWord;
        if (startsWord || inputs.Count > 0) _smartSpace = _canUndo = false; // qualquer outra tecla desliga; Shift sozinho não
        if (addSpace) PostKey(KeyInput.Of(' '), window);

        foreach (var input in inputs)
        {
            if (input.Kind == KeyKind.Char) popup.TextTyped(input.Char);
            PostKey(input, window);
        }
        if (!addSpace) return Native.CallNextHookEx(0, code, wParam, lParam);

        // O espaço precisa chegar antes da letra. Como a letra já está a caminho, seguramos ela e mandamos as duas em ordem.
        if (_writing) TextInjector.SpaceThen(key);
        else Write(() => TextInjector.SpaceThen(key));
        return 1;
    }

    private static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && wParam is Native.WM_LBUTTONDOWN or Native.WM_LBUTTONUP or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
        {
            // Um clique pode mover o cursor de texto para qualquer lugar, a não ser que seja na nossa janela
            var mouse = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if (!popup.IsOver(mouse.pt))
            {
                _translator.Reset();
                _smartSpace = _canUndo = false;
                // Soltar também conta: é quando uma seleção arrastada termina
                var kind = wParam is Native.WM_LBUTTONDOWN or Native.WM_LBUTTONUP ? KeyKind.Move : KeyKind.Break;
                PostKey(new KeyInput(kind), Native.GetForegroundWindow());
            }
        }
        return Native.CallNextHookEx(0, code, wParam, lParam);
    }
}
