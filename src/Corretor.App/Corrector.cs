using System.Collections.Concurrent;
using Corretor.Core;

namespace Corretor.App;

/// <summary>
/// O centro do programa: consome a fila em uma thread própria, verifica as palavras,
/// manda mostrar as sugestões e aplica a que você escolher.
/// </summary>
internal sealed class Corrector(Settings settings, SpellEngine engine, PersonalDictionary personal, Shortcuts shortcuts, ErrorDiary diary, PopupState state)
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
    private (TypedWord Word, string Original, bool IsShortcut, string Key)? _undo;
    // Desfeita, mas ainda não sabemos se foi recusa ou só um Backspace: depende do que você fizer em seguida
    private (TypedWord Word, string Key, string Correction)? _undone;
    // A última correção automática e o que estava escrito: "pore" pode ter virado "por" antes de chegar o "xemplo"
    private (TypedWord Word, string Original)? _lastAutomatic;
    // Errada, mas com mais de uma correção possível: a próxima palavra pode desempatar
    private (TypedWord Word, IReadOnlyList<string> Previous)? _doubt;
    private TypedWord? _kept;
    private long _capitalized = -1; // onde pusemos a última maiúscula de começo de frase
    private long _lastKey = Environment.TickCount64;

    private nint _window;
    // O hook pergunta por ele a cada Enter, sem poder esperar: por isso fica guardado
    private volatile App _app = new(0, "");
    private sealed record App(nint Window, string Name);
    private bool AutoCorrect => settings.CorrectsAloneIn(_app.Name);
    private readonly Rewrites _rewrites = new();
    private bool _skipping; // em um campo que não devemos ler, até o próximo espaço
    // Touched: a palavra não foi digitada agora; você voltou a encostar nela
    private sealed record Shown(int Id, TypedWord Word, IReadOnlyList<string> Suggestions, bool Touched, bool IsShortcut = false, bool IsBehind = false, string? Key = null);
    private Shown? _current;
    private bool _moved;
    private TypedWord? _justCorrected; // não reclama de novo do que você acabou de escolher
    private int _lastId;

    public volatile bool Paused;

    public TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastKey));

    /// <summary>Como o cursor foi achado da última vez, para diagnóstico.</summary>
    public string Diagnostic { get; private set; } = "";

    /// <summary>Vale a pena segurar este Enter para olhar a última palavra? Chamado pela thread do hook.</summary>
    public bool CorrectsBeforeLine(nint window, bool shift)
    {
        if (Paused || _app is not { } app || app.Window != window) return false;
        return shift ? settings.CorrectsAloneIn(app.Name) || settings.CapitalizeNames : settings.CorrectsBeforeEnter(app.Name);
    }

    /// <summary>Não há o que fazer nesta janela: pausado, ou é um jogo. Chamado pela thread do hook.</summary>
    public bool ShouldRest(nint window) => Paused || settings.PauseInGames && GameDetector.IsGame(window);

    // Correções que esperam você terminar a tecla. Se outra, antes delas no texto, muda o tamanho, elas acompanham.
    private readonly Dictionary<int, WorkItem> _waiting = [];
    private int _lastWaiting;

    private void Later(WorkItem item)
    {
        _waiting[++_lastWaiting] = item;
        _queue.Add(new WorkItem.Retry(_lastWaiting));
    }

    /// <summary>Um trecho foi trocado: o que vem depois dele andou.</summary>
    private void Moved(TypedWord word, string replacement)
    {
        _rewrites.Changed(word, replacement);
        int moved = replacement.Length - word.Text.Length;
        if (moved == 0) return;
        foreach (var (id, item) in _waiting.ToList())
            _waiting[id] = item switch
            {
                WorkItem.Apply a => a with { Word = Shift(a.Word) },
                WorkItem.Revert r => r with { Word = Shift(r.Word) },
                WorkItem.Capitalize c when c.Position > word.Position => new WorkItem.Capitalize(c.Position + moved),
                _ => item,
            };
        if (_doubt is { } doubt) _doubt = doubt with { Word = Shift(doubt.Word) };
        if (_kept is { } kept) _kept = Shift(kept);
        if (_undone is { } undone) _undone = undone with { Word = Shift(undone.Word) };
        if (_capitalized > word.Position) _capitalized += moved;

        TypedWord Shift(TypedWord w) => w.Position > word.Position ? w with { Position = w.Position + moved } : w;
    }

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
            if (item is WorkItem.Retry retry && _waiting.Remove(retry.Id, out var waited)) item = waited;
            switch (item)
            {
                case WorkItem.Key key:
                    _sequence = key.Sequence;
                    OnKey(key.Input, key.Window);
                    break;
                case WorkItem.Accept accept when _current?.Id == accept.PopupId: OnAccept(accept.Index); break;
                case WorkItem.Apply apply: Apply(apply); break;
                case WorkItem.Capitalize capitalize: Capitalize(capitalize); break;
                case WorkItem.Undo: Undo(); break;
                case WorkItem.Revert revert: Revert(revert); break;
                case WorkItem.BeforeNewLine line:
                    // Uma palavra ainda sem correção certa fica como está: a sugestão não teria onde aparecer
                    if (line.Window == _window && !_skipping && !Paused && !ExpandShortcut(_buffer.CurrentTrigger) && line.Kind != NewLine.Plain)
                    {
                        if (line.Kind == NewLine.Send)
                        {
                            CorrectBeforeSending();
                            _hook.Release();
                            break;
                        }
                        var last = _buffer.Flush();
                        if (last.Count == 0 || !FixSpacing(ended: false, canSuggest: false))
                        {
                            last = SettleDoubt(last);
                            Evaluate(last, returning: false, canSuggest: false);
                            LookBehind(ended: false, closed: true, canSuggest: false, '\n');
                        }
                    }
                    _hook.Release();
                    break;
                case WorkItem.AddWord add when _current?.Id == add.PopupId && !_current.IsShortcut && !_current.IsBehind:
                    personal.Add(_current!.Word.Text);
                    engine.ForgetRefusals(_current.Word.Text);
                    _undone = null;
                    HidePopup();
                    break;
                case WorkItem.Dismiss dismiss:
                    if (dismiss.ByUser) _doubt = null; // Esc: é para deixar como está
                    HidePopup();
                    break;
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
            _app = new App(window, FocusGuard.AppOf(window));
            HidePopup();
            if (Paused) return;
        }

        if (_skipping)
        {
            if (key.Kind == KeyKind.Backspace || key.Kind == KeyKind.Char && !char.IsWhiteSpace(key.Char)) return;
            _skipping = false;
        }

        // Pergunta a cada palavra: alguns programas pulam sozinhos para o campo de senha
        if (key.Kind == KeyKind.Char && !char.IsWhiteSpace(key.Char) && _buffer.AtWordStart && !_guard.CanRead(window, _app.Name))
        {
            _buffer.Reset();
            _skipping = true;
            HidePopup();
            return;
        }

        bool newWord = _buffer.AtWordStart;
        bool returning = key.Kind == KeyKind.Backspace && !_buffer.EndsInLetter;
        if (key.Kind == KeyKind.Enter) SettleUndo(); // o buffer vai esquecer a linha
        var trigger = key.Kind == KeyKind.Char && TypingBuffer.Ends(key.Char) ? _buffer.CurrentTrigger : null;
        var words = _buffer.Process(key);

        if (key.Kind == KeyKind.Char && char.IsLetter(key.Char)) CheckStart(newWord);
        if (key.Kind == KeyKind.Backspace) ForgetErased();
        if (words.Count > 0) SettleUndo();
        else if (key.Kind == KeyKind.Char) RevertInsideAddress();
        NoteRewrites(words);

        // Mudou a palavra ou começou a próxima: a sugestão ficou para trás
        if (_current is { } shown && (shown.Touched || !_buffer.Contains(shown.Word)
            || (shown.IsBehind ? key.Kind != KeyKind.Char || char.IsLetterOrDigit(key.Char) : !_buffer.IsLast(shown.Word)))) HidePopup();

        // Apagou o espaço e voltou a encostar na palavra: olha para ela de novo
        if (returning && _current is null && _buffer.AtCaret is { } again) words = [again];

        if (ExpandShortcut(trigger)) return;
        if (_buffer.CurrentTrigger is { } typing) OfferShortcuts(typing);
        else
        {
            if (key.Kind == KeyKind.Char) words = FixPunctuation(words);
            bool closing = words.Count > 0 && key.Kind == KeyKind.Char && TypingBuffer.Ends(key.Char);
            if (closing && FixSpacing(ended: true, canSuggest: true)) return;
            if (closing) words = SettleDoubt(words);
            if (returning) _doubt = null;
            Evaluate(words, returning, canSuggest: true);
            if (key.Kind == KeyKind.Char)
            {
                bool ended = TypingBuffer.Ends(key.Char);
                LookBehind(ended, closed: ended && key.Char != ':', canSuggest: true, key.Char);
            }
        }
    }

    /// <summary>"oi , tudo bem", "sério ?", "oi  tudo".</summary>
    /// <returns>As mesmas palavras, na posição em que ficaram.</returns>
    private IReadOnlyList<TypedWord> FixPunctuation(IReadOnlyList<TypedWord> words)
    {
        if (!settings.Punctuation || !AutoCorrect) return words;
        var (text, start) = _buffer.Behind(ended: false);
        if (Punctuation.Find(text) is not { } fix || engine.ResistanceOf(PunctuationKey + fix.Typed) != Resistance.None) return words;
        var loose = new TypedWord(fix.Typed, true, start + fix.Index);
        if (loose == _justCorrected) return words; // você acabou de desfazer
        Apply(new WorkItem.Apply(loose, fix.Right, Automatic: true, RefusalKey: PunctuationKey + fix.Typed));
        if (_justCorrected != loose with { Text = fix.Right }) return words; // ficou para depois
        int moved = fix.Right.Length - fix.Typed.Length;
        return words.Select(w => w.Position > loose.Position ? w with { Position = w.Position + moved } : w).ToList();
    }

    private const string PunctuationKey = "pontuação ";

    /// <summary>"pore xemplo" e "acham,os". Vem antes de olhar a palavra sozinha: "xemplo" viraria "exemplo" e sobraria o "pore".</summary>
    private bool FixSpacing(bool ended, bool canSuggest)
    {
        var (text, start) = _buffer.Behind(ended);
        Hindsight.Fix? fix = null;
        string typed = "";
        // Primeiro com o que você digitou de verdade, antes da correção automática da palavra anterior
        if (_lastAutomatic is { } last && _buffer.Contains(last.Word) && last.Word.Position - start is >= 0 and var at
            && at + last.Word.Text.Length <= text.Length)
        {
            int i = (int)at, length = last.Word.Text.Length;
            string raw = text[..i] + last.Original + text[(i + length)..];
            if (engine.FixSpacing(raw) is { } found && found.Index <= i && found.Index + found.Word.Length >= i + last.Original.Length)
                (fix, typed) = (found, text.Substring(found.Index, found.Word.Length - last.Original.Length + length));
        }
        if (fix is null && engine.FixSpacing(text) is { } direct) (fix, typed) = (direct, direct.Word);
        if (fix is null) return false;

        var word = new TypedWord(typed, true, start + fix.Index);
        if (word == _justCorrected || typed == fix.Rights[0]) return false;
        if (AutoCorrect && fix.IsSure)
            Apply(new WorkItem.Apply(word, fix.Rights[0], Automatic: true, RefusalKey: fix.Key, Original: fix.Word));
        // Se já veio mais uma palavra depois, a sugestão apareceu na hora dela
        else if (canSuggest && fix.Index + typed.Length == text.Length && !TypedMore())
            Show(word, fix.Rights, touched: false, behind: fix);
        else return false;
        return true;
    }

    /// <summary>"amanhca eu": sozinha, podia ser "amanhã" ou "amanheça"; com a palavra seguinte, dá para saber.</summary>
    /// <returns>As mesmas palavras, na posição em que ficaram.</returns>
    private IReadOnlyList<TypedWord> SettleDoubt(IReadOnlyList<TypedWord> words)
    {
        if (_doubt is not { } doubt || words.Count == 0) return words;
        _doubt = null;
        var (word, previous) = doubt;
        var next = words[0];
        // Só se vier logo depois, na mesma frase
        long end = word.Position + word.Text.Length;
        if (!AutoCorrect || !_buffer.Contains(word) || word == _justCorrected || next.Position != end + 1 || _buffer.From(word)[word.Text.Length] != ' '
            || engine.Reconsider(word.Text, previous, next.Text) is not { } right) return words;
        if (settings.CapitalizeNames) right = engine.NameCase(right) ?? right;

        Apply(new WorkItem.Apply(word, right, Automatic: true));
        if (_buffer.Contains(next) || right.Length == word.Text.Length) return words;
        int moved = right.Length - word.Text.Length;
        return words.Select(w => w with { Position = w.Position + moved }).ToList();
    }

    /// <summary>"até as 12:00": a hora mostra que o "as" lá atrás era "às".</summary>
    private void LookBehind(bool ended, bool closed, bool canSuggest, char closer = ' ', bool certain = false)
    {
        var (text, start) = _buffer.Behind(ended);
        if (engine.InHindsight(text, closed, closer, certain) is not { } fix || certain && !fix.IsSure) return;
        var word = new TypedWord(fix.Word, true, start + fix.Index);
        if (word == _justCorrected || word == _kept) return;
        // Já há uma sugestão na tela: só passa por cima se for para resolver a mesma palavra de vez
        if (_current is { } shown && !(AutoCorrect && fix.IsSure && shown.Word.Position == word.Position)) return;

        if (AutoCorrect && fix.IsSure)
        {
            HidePopup();
            Apply(new WorkItem.Apply(word, fix.Rights[0], Automatic: true, RefusalKey: fix.Key));
        }
        else if (canSuggest && !TypedMore())
            Show(word, fix.Rights, touched: false, behind: fix);
    }

    /// <summary>"/mail" seguido de espaço ou pontuação vira o texto cadastrado.</summary>
    private bool ExpandShortcut(TypedWord? trigger)
    {
        if (trigger is not { } word || shortcuts.Find(word.Text) is not { } shortcut) return false;
        HidePopup();
        Apply(new WorkItem.Apply(word, shortcut.Text, Automatic: true, IsShortcut: true));
        return true;
    }

    /// <summary>Enquanto você digita "/ma", mostra os atalhos que começam assim. Tab completa.</summary>
    private void OfferShortcuts(TypedWord typing)
    {
        var matches = shortcuts.StartingWith(typing.Text).Take(MaxSuggestions).ToList();
        state.AtShortcut = matches.Count > 0 && matches[0].Name.Length == typing.Text.Length - 1 && _queue.Count == 0;
        if (matches.Count == 0) { HidePopup(); return; }
        if (TypedMore()) return;

        var caret = _caret.Locate(_window);
        int id = ++_lastId;
        _current = new Shown(id, typing, matches.Select(m => m.Text).ToList(), Touched: false, IsShortcut: true);
        var labels = matches.Select(m => $"{typing.Text[0]}{m.Name}   {Preview(m.Text)}").ToList();
        _popup.BeginInvoke(() => _popup.ShowFor(id, null, labels, caret));
    }

    public static string Preview(string text)
    {
        string line = text.ReplaceLineEndings(" ");
        return line.Length <= 48 ? line : line[..47] + "…";
    }

    /// <param name="returning">Você voltou à palavra apagando, em vez de terminá-la agora.</param>
    private void Evaluate(IReadOnlyList<TypedWord> words, bool returning, bool canSuggest, bool onlyObvious = false)
    {
        foreach (var word in words)
            // Depois de Enter ou Tab a palavra já ficou para trás, em outra linha ou campo
            if (!_buffer.IsLast(word) || word == _justCorrected) continue;
            else if (settings.CapitalizeNames && !returning && FindCompound(word) is { } compound)
                Apply(new WorkItem.Apply(compound.Typed, compound.Name, Automatic: true));
            else if (engine.FindMistake(word.Text, _buffer.Before(word, PortugueseContext.Words), MaxSuggestions,
                         _buffer.StartOf(word) != StartKind.None) is { } found)
            {
                var mistake = found;
                if (settings.CapitalizeNames) // "joao" vira "João" de uma vez
                    mistake = mistake with { Suggestions = mistake.Suggestions.Select(s => engine.NameCase(s) ?? s).ToList() };

                // Sozinho só em palavra recém-fechada e vista desde o começo; ao voltar em uma, é você quem manda
                bool obvious = !onlyObvious || mistake.Suggestions.Count == 1 || mistake.Chance >= 0.97
                    || mistake.Suggestions.Count > 0 && EditCost.RemoveAccents(mistake.Suggestions[0]).Equals(EditCost.RemoveAccents(word.Text), StringComparison.OrdinalIgnoreCase);
                if (AutoCorrect && mistake.IsSure && obvious && word.StartKnown && !returning)
                    Apply(new WorkItem.Apply(word, mistake.Suggestions[0], Automatic: true));
                else
                {
                    if (AutoCorrect && word.StartKnown && !returning && mistake.Suggestions.Count > 1)
                        _doubt = (word, _buffer.Before(word, PortugueseContext.Words));
                    if (canSuggest && !TypedMore()) Show(word, mistake.Suggestions, touched: false);
                }
            }
            else if (settings.CapitalizeNames && word.StartKnown && !returning && engine.NameCase(word.Text) is { } name)
                Apply(new WorkItem.Apply(word, name, Automatic: true));
    }

    private (TypedWord Typed, string Name)? FindCompound(TypedWord word)
    {
        foreach (string name in SpellEngine.Compounds)
            if (name.EndsWith(word.Text, StringComparison.OrdinalIgnoreCase) && _buffer.Phrase(word, name) is { } typed
                && typed.Text != name && engine.ResistanceOf(typed.Text) == Resistance.None) return (typed, name);
        return null;
    }

    /// <summary>
    /// Em um app de conversa, Enter envia: não há como ver nem desfazer. Então só mexe se havia uma única correção
    /// possível, ou se só faltava o acento.
    /// </summary>
    private void CorrectBeforeSending()
    {
        // ":smi", "@gab" e "/gif" abrem listas do próprio app, e o Enter é para elas
        if (_buffer.Behind(ended: false).Text.Split((char[]?)null).Last() is [':' or '@' or '/' or '#', ..]) return;
        var last = _buffer.Flush();
        NoteRewrites(last);
        if (last.Count == 0) return;
        if (!FixSpacing(ended: false, canSuggest: false))
        {
            Evaluate(last, returning: false, canSuggest: false, onlyObvious: true);
            LookBehind(ended: false, closed: true, canSuggest: false, '\n', certain: true); // "onde voce esta"
        }
        _undo = null; // você não viu a correção: deixar passar não quer dizer que gostou
        HidePopup();
    }

    /// <summary>Você digitou uma letra: se é minúscula e abre uma frase ou uma linha, vira maiúscula na hora.</summary>
    private void CheckStart(bool newWord)
    {
        long position = _buffer.CurrentPosition;
        // Só na primeira letra da palavra ("(a" também conta), e nunca duas vezes no mesmo lugar:
        // se você apagou a maiúscula e digitou minúscula, é minúscula que você quer
        if (_buffer.CurrentLength != 1 || position == _capitalized) return;

        var start = _buffer.StartOfCurrent;
        // Primeira palavra depois de um clique: pergunta ao app se o campo está vazio ali
        if (start == StartKind.Unknown && newWord && (AutoCorrect || settings.CapitalizeSentences || settings.CapitalizeLines || settings.CapitalizeNames))
            start = AskStart();

        if (start == StartKind.Sentence && settings.CapitalizeSentences || start == StartKind.Line && settings.CapitalizeLines)
            Capitalize(new WorkItem.Capitalize(position));
    }

    private StartKind AskStart()
    {
        if (_reader.Read(_window) is not { MultiLine: true } at) return StartKind.None;
        // Navegadores põem marcas invisíveis em campos vazios
        string before = at.Text[..at.Caret].Replace("\uFEFF", "").Replace("\u200B", "").Replace("\uFFFC", "");
        string typed = _buffer.Behind(ended: false).Text;
        typed = typed[^_buffer.CurrentLength..] + string.Concat(_queue.OfType<WorkItem.Key>().TakeWhile(k => k.Input.Kind == KeyKind.Char).Select(k => k.Input.Char));
        int i = SentenceStart.WordTyped(before, typed);
        if (i == 0 || !char.IsLetterOrDigit(before[i - 1])) _buffer.ConfirmStart();
        var start = SentenceStart.At(before, i);
        return start == StartKind.Unknown ? StartKind.Line : start; // nada antes: é o começo do texto
    }

    private void Capitalize(WorkItem.Capitalize item)
    {
        if (Native.GetForegroundWindow() != _window || _buffer.PlanCapital(item.Position) is not { } edit) return;
        if (!_hook.TryType(edit, _sequence))
        {
            Later(item);
            return;
        }
        _buffer.CommitCapital(item.Position);
        _capitalized = item.Position;
    }

    /// <summary>Quem digita rápido já está na palavra seguinte quando a sugestão fica pronta.</summary>
    private bool TypedMore() => _queue.Any(i => i is WorkItem.Key { Input: { Kind: KeyKind.Char } k } && char.IsLetterOrDigit(k.Char));

    /// <summary>Você clicou ou andou com as setas até uma palavra: se ela estiver errada, oferece a correção.</summary>
    private void Touch()
    {
        if (Paused || Native.GetForegroundWindow() != _window || !_guard.CanRead(_window, _app.Name)) return;
        if (_reader.Read(_window) is not { } at || TouchedWord(at) is not { } word) return;

        var previous = WordExtractor.Previous(at.Text, (int)word.Position, PortugueseContext.Words);
        bool startsSentence = SentenceStart.At(at.Text, (int)word.Position) != StartKind.None;
        if (engine.FindMistake(word.Text, previous, MaxSuggestions, startsSentence) is { } mistake && _queue.Count == 0)
            Show(word, mistake.Suggestions, touched: true);
    }

    /// <summary>A palavra em que o cursor encostou ou a que está selecionada, se for uma só.</summary>
    private static TypedWord? TouchedWord(CaretTextReader.Snapshot at)
    {
        if (at.Selected == 0) return WordExtractor.At(at.Text, at.Caret);
        string selected = at.Text.Substring(at.Caret, at.Selected);
        int start = at.Caret + selected.Length - selected.TrimStart().Length;
        return WordExtractor.At(at.Text, start) is { } word && word.Position == start && word.Text.Length == selected.Trim().Length ? word : null;
    }

    private void Show(TypedWord word, IReadOnlyList<string> suggestions, bool touched, Hindsight.Fix? behind = null)
    {
        var caret = _caret.Locate(_window);
        int id = ++_lastId;
        _current = new Shown(id, word, suggestions, touched, IsBehind: behind is not null, Key: behind?.Key);
        Diagnostic = $"Último cursor: {_caret.LastMethod}";
        // "as" já é uma palavra certa: não faz sentido oferecer o dicionário
        _popup.BeginInvoke(() => _popup.ShowFor(id, behind is null ? word.Text : null, suggestions, caret));
    }

    private void OnAccept(int index)
    {
        var (_, word, suggestions, touched, isShortcut, behind, key) = _current!;
        HidePopup();
        if (touched) ApplyTouched(word, suggestions[index]);
        else Apply(new WorkItem.Apply(word, suggestions[index], Automatic: false, isShortcut, KeepSpace: behind, key));
    }

    private void Apply(WorkItem.Apply item)
    {
        var (word, replacement, automatic, isShortcut, keepSpace, refusalKey, original) = item;
        keepSpace |= automatic;
        if (Native.GetForegroundWindow() != _window || _buffer.Plan(word, replacement, keepSpace) is not { } edit) return;

        bool smartSpace = !keepSpace && settings.SmartSpace && _buffer.IsLast(word)
            && TypingBuffer.NeedsSpace(replacement + _buffer.From(word)[word.Text.Length..].TrimEnd());

        if (!_hook.TryType(edit, _sequence, smartSpace: smartSpace, canUndo: automatic && !replacement.Any(char.IsSurrogate)))
        {
            // Você digitou algo no meio tempo: processa essas teclas e tenta de novo, para a conta fechar
            Later(item);
            return;
        }
        _buffer.Commit(word, replacement, keepSpace);
        Moved(word, replacement);
        var corrected = word with { Text = replacement };
        _justCorrected = corrected;
        if (automatic)
        {
            _undo = (corrected, original ?? word.Text, isShortcut, refusalKey ?? word.Text);
            _lastAutomatic = isShortcut || refusalKey?.StartsWith(PunctuationKey) == true ? null : (corrected, original ?? word.Text);
        }
        else if (refusalKey is not null) engine.Keep(refusalKey);
        else if (!isShortcut) engine.Learn(word.Text, replacement);
    }

    private void Undo()
    {
        if (_undo is not { } undo) return;
        _undo = null;
        Revert(new WorkItem.Revert(undo.Word, undo.Original, ByUser: !undo.IsShortcut, undo.Key));
    }

    private void Revert(WorkItem.Revert item)
    {
        if (_buffer.Plan(item.Word, item.Original, keepSpace: true) is not { } edit) return;
        if (!_hook.TryType(edit, _sequence))
        {
            Later(item); // você já digitou a próxima letra: processa e tenta de novo
            return;
        }
        _buffer.Commit(item.Word, item.Original, keepSpace: true);
        Moved(item.Word, item.Original);
        var original = item.Word with { Text = item.Original };
        if (item.ByUser) _kept = original; // a frase é olhada de novo a cada palavra: esta já está decidida
        _justCorrected = original;
        if (!item.ByUser) return;

        _lastAutomatic = null;
        _undone = (original, item.RefusalKey ?? item.Original, item.Word.Text);
        // Se era isso mesmo que você queria escrever, é a hora de ensinar
        if (_buffer.IsLast(original)) Show(original, [item.Word.Text], touched: false);
    }

    /// <summary>Você apagou e reescreveu uma palavra já terminada: é um erro que nos escapou ou que nós fizemos.</summary>
    private void NoteRewrites(IReadOnlyList<TypedWord> words)
    {
        foreach (var word in words)
            if (_rewrites.Finish(word) is { } old) Note(DiaryKind.Rewritten, word, old.Typed, old.Left);
    }

    private void Note(DiaryKind kind, TypedWord word, string typed, string left)
    {
        if (!settings.Diary) return;
        string from = _buffer.From(word);
        string after = from.Length > word.Text.Length ? from[word.Text.Length..] : "";
        diary.Add(new DiaryEntry(kind, typed, left, word.Text, ErrorDiary.Around(_buffer.Before(word, 3), word.Text, after)));
    }

    /// <summary>Apagou a palavra: o que decidimos sobre ela não vale para a mesma palavra digitada ali de novo.</summary>
    private void ForgetErased()
    {
        if (_justCorrected is { } last && !_buffer.Contains(last)) _justCorrected = null;
        if (_undone is { } undone && !_buffer.Contains(undone.Word)) _undone = null;
        if (_undo is { } undo && !_buffer.Contains(undo.Word)) _undo = null;
    }

    /// <summary>
    /// Você já terminou outra palavra: agora dá para saber o que achou da última correção automática.
    /// Se desfez e deixou como estava, é uma recusa. Se deixou a correção, desconta uma recusa antiga.
    /// </summary>
    private void SettleUndo()
    {
        if (_undone is { } undone && _buffer.Contains(undone.Word))
        {
            engine.Refuse(undone.Key);
            Note(DiaryKind.Undone, undone.Word, undone.Word.Text, undone.Correction);
        }
        else if (_undo is { IsShortcut: false } undo && _buffer.Contains(undo.Word))
        {
            engine.Keep(undo.Key);
            engine.Practice(undo.Original, undo.Word.Text);
        }
        (_undone, _undo) = (null, null);
    }

    /// <summary>
    /// "nao." foi corrigido no ponto, mas depois veio "txt": era nome de arquivo, site ou e-mail. Volta como estava.
    /// </summary>
    private void RevertInsideAddress()
    {
        if (_undo is { } undo && _buffer.From(undo.Word) is var text && text.Length == undo.Word.Text.Length + 2
            && text[^2] is '.' or ':' or '/' && char.IsLetterOrDigit(text[^1]))
        {
            _undo = null;
            Revert(new WorkItem.Revert(undo.Word, undo.Original, ByUser: false));
        }
    }

    private void ApplyTouched(TypedWord word, string replacement)
    {
        // Confere de novo: o texto pode ter mudado enquanto a janela estava aberta
        if (Native.GetForegroundWindow() != _window || _reader.Read(_window) is not { } at
            || TouchedWord(at) is not { } now || now.Text != word.Text) return;

        if (at.Selected > 0)
        {
            // Escrever por cima troca a seleção; o que mais estava nela (o espaço do duplo clique) volta junto
            string selected = at.Text.Substring(at.Caret, at.Selected);
            int from = (int)now.Position - at.Caret;
            if (_hook.TryType(new Edit(0, selected[..from] + replacement + selected[(from + now.Text.Length)..]), _sequence))
                engine.Learn(word.Text, replacement);
            _buffer.Reset();
            return;
        }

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
