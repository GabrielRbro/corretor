using System.Collections.Concurrent;
using Corretor.Core;

namespace Corretor.App;

/// <summary>
/// O centro do programa: consome a fila em uma thread própria, verifica as palavras,
/// manda mostrar as sugestões e aplica a que você escolher.
/// </summary>
internal sealed class Corrector(Settings settings, SpellEngine engine, PersonalDictionary personal, PopupState state)
{
    private const int MaxSuggestions = 3;
    private const int TouchDelay = 200; // ms parado em uma palavra até olharmos para ela

    private readonly BlockingCollection<WorkItem> _queue = [];
    private readonly TypingBuffer _buffer = new();
    private SuggestionPopup _popup = null!;
    private FocusGuard _guard = null!;
    private CaretLocator _caret = null!;
    private CaretTextReader _reader = null!;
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

    public void Start(SuggestionPopup popup)
    {
        _popup = popup;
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
                case WorkItem.Key key: OnKey(key.Input, key.Window); break;
                case WorkItem.Accept accept when _current?.Id == accept.PopupId: OnAccept(accept.Index); break;
                case WorkItem.Apply apply: Apply(apply); break;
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
                && engine.FindMistake(word.Text, _buffer.Before(word, PortugueseContext.Words), MaxSuggestions) is { } suggestions
                && !TypedMore())
                Show(word, suggestions, touched: false);
    }

    /// <summary>Quem digita rápido já está na palavra seguinte quando a sugestão fica pronta.</summary>
    private bool TypedMore() => _queue.Any(i => i is WorkItem.Key { Input: { Kind: KeyKind.Char } k } && char.IsLetterOrDigit(k.Char));

    /// <summary>Você clicou ou andou com as setas até uma palavra: se ela estiver errada, oferece a correção.</summary>
    private void Touch()
    {
        if (Paused || Native.GetForegroundWindow() != _window || !_guard.CanRead(_window)) return;
        if (_reader.Read(_window) is not { } at || WordExtractor.At(at.Text, at.Caret) is not { } word) return;

        var previous = WordExtractor.Previous(at.Text, (int)word.Position, PortugueseContext.Words);
        if (engine.FindMistake(word.Text, previous, MaxSuggestions) is { } suggestions && _queue.Count == 0)
            Show(word, suggestions, touched: true);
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
        else Apply(new WorkItem.Apply(word, suggestions[index]));
    }

    private void Apply(WorkItem.Apply item)
    {
        // Se você digitou algo no meio tempo, primeiro processa essas teclas, para a conta fechar
        if (_queue.Any(i => i is WorkItem.Key))
        {
            _queue.Add(item);
            return;
        }

        bool last = _buffer.IsLast(item.Word);
        if (Native.GetForegroundWindow() != _window || _buffer.Replace(item.Word, item.Replacement) is not { } edit) return;
        TextInjector.Apply(edit);
        state.SmartSpace = settings.SmartSpace && last && _buffer.NeedsSpace;
        _justCorrected = item.Word with { Text = item.Replacement };
        engine.Learn(item.Word.Text, item.Replacement);
    }

    private void ApplyTouched(TypedWord word, string replacement)
    {
        // Confere de novo: o texto pode ter mudado enquanto a janela estava aberta
        if (Native.GetForegroundWindow() != _window || _reader.Read(_window) is not { } at
            || WordExtractor.At(at.Text, at.Caret) is not { } now || now.Text != word.Text) return;

        string original = at.Text.Substring((int)now.Position, now.Text.Length);
        if (TypingBuffer.Difference(original, replacement) is not { } edit) return;
        TextInjector.Apply(edit, moveRight: (int)now.Position + now.Text.Length - at.Caret);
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
