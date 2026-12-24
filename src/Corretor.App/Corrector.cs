using System.Collections.Concurrent;
using Corretor.Core;

namespace Corretor.App;

/// <summary>
/// O centro do programa: consome a fila em uma thread própria, verifica as palavras,
/// manda mostrar as sugestões e aplica a que você escolher.
/// </summary>
internal sealed class Corrector(Settings settings, SpellEngine engine, PersonalDictionary personal)
{
    private const int MaxSuggestions = 3;
    private const int TouchDelay = 200; // ms parado em uma palavra até olharmos para ela

    private readonly BlockingCollection<WorkItem> _queue = [];
    private readonly TypingBuffer _buffer = new();
    private SuggestionPopup _popup = null!;
    private FocusGuard _guard = null!;
    private CaretLocator _caret = null!;
    private CaretTextReader _reader = null!;
    private InputHook _hook = null!;
    private long _sequence; // última tecla que já entrou no buffer
    private (TypedWord Word, string Original)? _undo;
    private long _lastKey = Environment.TickCount64;

    private nint _window;
    private bool _skipping; // em um campo que não devemos ler, até o próximo espaço
    // Touched: a palavra não foi digitada agora; você voltou a encostar nela
    private sealed record Shown(int Id, TypedWord Word, IReadOnlyList<string> Suggestions, bool Touched);
    private Shown? _current;
    private bool _moved;
    private TypedWord _justCorrected; // não reclama de novo do que você acabou de escolher
    private int _lastId;

    public volatile bool Paused;

    public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastKey));

    /// <summary>Como o cursor foi achado da última vez, para diagnóstico.</summary>
    public string Diagnostic { get; private set; } = "";

    public void Post(WorkItem item) => _queue.Add(item);

    public void Start(SuggestionPopup popup, InputHook hook)
    {
        (_popup, _hook) = (popup, hook);
        new Thread(Run) { IsBackground = true, Name = "Ortografia" }.Start();
    }

    private void Run()
    {
        var automation = (IUIAutomation)new CUIAutomation();
        _guard = new FocusGuard(settings, automation);
        _caret = new CaretLocator(automation);

        _reader = new CaretTextReader(automation);

        while (true)
        {
            // Depois de um clique ou seta, espera você parar antes de olhar a palavra
            if (!_queue.TryTake(out var item, _moved ? TouchDelay : Timeout.Infinite))
            {
                _moved = false;
                Touch();
                continue;
            }
            switch (item)
            {
                case WorkItem.Key key:
                    _sequence = key.Sequence;
                    OnKey(key.Input, key.Window);
                    break;
                case WorkItem.Accept accept when _current?.Id == accept.PopupId: OnAccept(accept.Index); break;
                case WorkItem.Apply apply: Apply(apply); break;
                case WorkItem.Undo: Undo(); break;
                case WorkItem.AddWord add when _current?.Id == add.PopupId:
                    personal.Add(_current!.Word.Text);
                    HidePopup();
                    break;
                case WorkItem.Dismiss: HidePopup(); break;
            }
        }
    }

    private void OnKey(KeyInput key, nint window)
    {
        Interlocked.Exchange(ref _lastKey, Environment.TickCount64);
        _moved = key.Kind == KeyKind.Move && !Paused;

        if (window != _window || Paused)
        {
            _buffer.Reset();
            _skipping = false;
            _window = window;
            HidePopup();
            if (Paused) return;
        }

        if (_skipping)
        {
            if (key.Kind == KeyKind.Backspace || key.Kind == KeyKind.Char && !char.IsWhiteSpace(key.Char)) return;
            _skipping = false;
        }

        // Pergunta a cada palavra: alguns programas pulam sozinhos para o campo de senha
        if (key.Kind == KeyKind.Char && !char.IsWhiteSpace(key.Char) && _buffer.AtWordStart && !_guard.CanRead(window))
        {
            _buffer.Reset();
            _skipping = true;
            HidePopup();
            return;
        }

        bool returning = key.Kind == KeyKind.Backspace && _buffer.AtWordStart;
        var words = _buffer.Process(key);

        // Mudou a palavra ou começou a próxima: a sugestão ficou para trás
        if (_current is { } shown && (shown.Touched || !_buffer.IsLast(shown.Word))) HidePopup();

        // Apagou o espaço e voltou a encostar na palavra: olha para ela de novo
        if (returning && _current is null && _buffer.AtCaret is { } again) words = [again];

        foreach (var word in words)
            // Depois de Enter ou Tab a palavra já ficou para trás, em outra linha ou campo
            if (_buffer.IsLast(word) && word != _justCorrected
                && engine.FindMistake(word.Text, _buffer.Before(word, PortugueseContext.Words), MaxSuggestions) is { } mistake)
            {
                // Sozinho só em palavra recém-fechada e vista desde o começo; ao voltar em uma, é você quem manda
                if (settings.AutoCorrect && mistake.IsSure && word.StartKnown && !returning)
                    Apply(new WorkItem.Apply(word, mistake.Suggestions[0], Automatic: true));
                else if (!TypedMore())
                    Show(word, mistake.Suggestions, touched: false);
            }
    }

    /// <summary>Quem digita rápido já está na palavra seguinte quando a sugestão fica pronta.</summary>
    private bool TypedMore() => _queue.Any(i => i is WorkItem.Key { Input: { Kind: KeyKind.Char } k } && char.IsLetterOrDigit(k.Char));

    /// <summary>Você clicou ou andou com as setas até uma palavra: se ela estiver errada, oferece a correção.</summary>
    private void Touch()
    {
        if (Paused || Native.GetForegroundWindow() != _window || !_guard.CanRead(_window)) return;
        if (_reader.Read(_window) is not { } at || WordExtractor.At(at.Text, at.Caret) is not { } word) return;

        var previous = WordExtractor.Previous(at.Text, (int)word.Position, PortugueseContext.Words);
        if (engine.FindMistake(word.Text, previous, MaxSuggestions) is { } mistake && _queue.Count == 0)
            Show(word, mistake.Suggestions, touched: true);
    }

    private void Show(TypedWord word, IReadOnlyList<string> suggestions, bool touched)
    {
        var caret = _caret.Locate(_window);
        int id = ++_lastId;
        _current = new Shown(id, word, suggestions, touched);
        Diagnostic = $"Último cursor: {_caret.LastMethod}";
        _popup.BeginInvoke(() => _popup.ShowFor(id, word.Text, suggestions, caret));
    }

    private void OnAccept(int index)
    {
        var (_, word, suggestions, touched) = _current!;
        HidePopup();
        if (touched) ApplyTouched(word, suggestions[index]);
        else Apply(new WorkItem.Apply(word, suggestions[index], Automatic: false));
    }

    private void Apply(WorkItem.Apply item)
    {
        var (word, replacement, automatic) = item;
        if (Native.GetForegroundWindow() != _window || _buffer.Plan(word, replacement, keepSpace: automatic) is not { } edit) return;

        bool smartSpace = !automatic && settings.SmartSpace && _buffer.IsLast(word)
            && TypingBuffer.NeedsSpace(replacement + _buffer.From(word)[word.Text.Length..].TrimEnd());

        if (!_hook.TryType(edit, _sequence, smartSpace: smartSpace, canUndo: automatic))
        {
            // Você digitou algo no meio tempo: processa essas teclas e tenta de novo, para a conta fechar
            _queue.Add(item);
            return;
        }
        _buffer.Commit(word, replacement, keepSpace: automatic);
        _justCorrected = word with { Text = replacement };
        if (automatic) _undo = (_justCorrected, word.Text);
        else engine.Learn(word.Text, replacement);
    }

    private void Undo()
    {
        if (_undo is not { } undo) return;
        _undo = null;
        if (_buffer.Plan(undo.Word, undo.Original, keepSpace: true) is not { } edit || !_hook.TryType(edit, _sequence)) return;
        _buffer.Commit(undo.Word, undo.Original, keepSpace: true);
        _justCorrected = undo.Word with { Text = undo.Original };
        engine.Refuse(undo.Original);
    }

    private void ApplyTouched(TypedWord word, string replacement)
    {
        // Confere de novo: o texto pode ter mudado enquanto a janela estava aberta
        if (Native.GetForegroundWindow() != _window || _reader.Read(_window) is not { } at
            || WordExtractor.At(at.Text, at.Caret) is not { } now || now.Text != word.Text) return;

        string original = at.Text.Substring((int)now.Position, now.Text.Length);
        if (TypingBuffer.Difference(original, replacement) is not { } edit) return;
        if (!_hook.TryType(edit, _sequence, moveRight: (int)now.Position + now.Text.Length - at.Caret)) return;
        _buffer.Reset();
        engine.Learn(word.Text, replacement);
    }

    private void HidePopup()
    {
        if (_current is null) return;
        _current = null;
        _popup.BeginInvoke(_popup.HidePopup);
    }
}
