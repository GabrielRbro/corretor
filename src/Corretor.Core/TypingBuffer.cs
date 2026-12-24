using System.Text;

namespace Corretor.Core;

/// <param name="Text">A palavra digitada.</param>
/// <param name="StartKnown">
/// False quando não vimos o que vem antes dela (ex.: primeira palavra depois de um clique).
/// Pode ser só o final de uma palavra: você clicou no meio de "computador" e digitou "s".
/// O modo automático não deve mexer nessas.
/// </param>
/// <param name="Position">Onde ela começa no que foi digitado; serve para achá-la de novo na hora de corrigir.</param>
public readonly record struct TypedWord(string Text, bool StartKnown, long Position);

/// <summary>O que "digitar" para corrigir: apagar tantos caracteres e escrever o texto.</summary>
public readonly record struct Edit(int Backspaces, string Insert);

/// <summary>
/// Reconstrói, a partir das teclas, o texto que está logo antes do cursor,
/// e devolve as palavras quando elas são "fechadas" por espaço, Enter ou Tab.
/// Guarda só um trecho curto, e só em memória.
/// </summary>
public sealed class TypingBuffer
{
    private const int MaxLength = 256;
    private readonly StringBuilder _text = new();

    // Quantos caracteres já saíram do começo do buffer. As posições só crescem, então
    // uma palavra de antes de um clique nunca é confundida com uma de depois.
    private long _dropped;

    // Até onde as palavras já foram entregues: em "voce, " a vírgula entrega e o espaço não repete
    private long _delivered;

    // Fecham a palavra na hora. Ficam de fora o hífen e o apóstrofo, que podem estar no meio dela (d'água).
    private const string Closers = ",.;:!?…\"“”«»()[]{}/";

    public bool EndsInLetter => _text.Length > 0 && char.IsLetter(_text[^1]);

    /// <summary>True se a próxima letra começa uma palavra.</summary>
    public bool AtWordStart => _text.Length == 0 || char.IsWhiteSpace(_text[^1]);

    // O app confirmou que não há nada grudado antes do que começamos a ver
    private bool _startConfirmed;

    /// <summary>A palavra que está sendo digitada foi vista desde a primeira letra.</summary>
    public void ConfirmStart() => _startConfirmed = true;

    public void Reset()
    {
        _startConfirmed = false;
        _dropped += _text.Length + 1;
        _text.Clear();
    }

    /// <summary>Se a palavra que contém a última letra digitada começa uma frase ou uma linha.</summary>
    public StartKind StartOfCurrent => SentenceStart.At(_text.ToString(), WordStart);

    public StartKind StartOf(TypedWord word) => IndexOf(word) is >= 0 and var i ? SentenceStart.At(_text.ToString(), i) : StartKind.None;

    /// <summary>Posição da palavra que está sendo digitada.</summary>
    public long CurrentPosition => _dropped + WordStart;

    /// <summary>Quantas letras ela já tem.</summary>
    public int CurrentLength => _text.Length - WordStart;

    private int WordStart
    {
        get
        {
            int i = _text.Length;
            while (i > 0 && char.IsLetter(_text[i - 1])) i--;
            return i;
        }
    }

    /// <summary>O que digitar para a letra nesta posição virar maiúscula, mesmo que você já esteja mais adiante.</summary>
    /// <returns>Null se ela não está mais lá ou já é maiúscula.</returns>
    public Edit? PlanCapital(long position)
    {
        long i = position - _dropped;
        if (i < 0 || i >= _text.Length || !char.IsLower(_text[(int)i])) return null;
        string before = _text.ToString((int)i, _text.Length - (int)i);
        return Difference(before, char.ToUpper(before[0]) + before[1..]);
    }

    public void CommitCapital(long position)
    {
        int i = (int)(position - _dropped);
        _text[i] = char.ToUpper(_text[i]);
    }

    /// <summary>
    /// Se o que foi digitado termina a palavra com esta expressão ("são paulo"), devolve o trecho todo.
    /// </summary>
    public TypedWord? Phrase(TypedWord word, string phrase)
    {
        int index = IndexOf(word) - (phrase.Length - word.Text.Length);
        if (IndexOf(word) < 0 || index < 0 || index > 0 && char.IsLetterOrDigit(_text[index - 1])) return null;
        string there = _text.ToString(index, phrase.Length);
        // Sem olhar acentos: quem digita rápido chega em "paulo" antes de "sao" ser corrigido
        return EditCost.RemoveAccents(there).Equals(EditCost.RemoveAccents(phrase), StringComparison.OrdinalIgnoreCase) ? new TypedWord(there, true, _dropped + index) : null;
    }

    /// <summary>As palavras antes desta, da mais próxima para a mais distante.</summary>
    public IReadOnlyList<string> Before(TypedWord word, int max) =>
        IndexOf(word) is >= 0 and var index ? WordExtractor.Previous(_text.ToString(), index, max) : [];

    /// <summary>
    /// A palavra logo antes do cursor, já terminada. Serve para quando você apaga o espaço e volta a encostar nela.
    /// </summary>
    public TypedWord? AtCaret
    {
        get
        {
            if (_text.Length == 0 || !char.IsLetter(_text[^1])) return null;
            var word = WordExtractor.At(_text.ToString(), _text.Length);
            return word is { } w ? w with { Position = w.Position + _dropped, StartKnown = w.Position > 0 || _startConfirmed } : null;
        }
    }

    /// <summary>True se a próxima letra ficaria grudada no texto e deveria ganhar um espaço antes.</summary>
    public static bool NeedsSpace(string text) =>
        text.Length > 0 && (char.IsLetterOrDigit(text[^1]) || ",.;:!?)]}\"”%".Contains(text[^1]));

    /// <summary>O que há da palavra até o cursor.</summary>
    public string From(TypedWord word) => IndexOf(word) is >= 0 and var i ? _text.ToString(i, _text.Length - i) : "";

    /// <summary>A palavra continua lá, igual, antes do cursor?</summary>
    public bool Contains(TypedWord word) => IndexOf(word) >= 0;

    /// <summary>True se, depois da palavra, só foi digitado espaço ou pontuação.</summary>
    public bool IsLast(TypedWord word)
    {
        int index = IndexOf(word);
        if (index < 0) return false;
        for (int i = index + word.Text.Length; i < _text.Length; i++)
            if (char.IsLetterOrDigit(_text[i])) return false;
        return true;
    }

    /// <summary>
    /// O que digitar no app para trocar a palavra. Não muda nada aqui: depois que o app
    /// receber as teclas, chame <see cref="Commit"/>.
    /// </summary>
    /// <param name="keepSpace">
    /// False para tirar os espaços depois da palavra, deixando o cursor colado nela.
    /// </param>
    /// <returns>Null se ela não está mais lá ou se não é seguro mexer.</returns>
    public Edit? Plan(TypedWord word, string replacement, bool keepSpace) =>
        IndexOf(word) is >= 0 and var index
            ? Difference(_text.ToString(index, _text.Length - index), After(word, index, replacement, keepSpace))
            : null;

    public void Commit(TypedWord word, string replacement, bool keepSpace)
    {
        int index = IndexOf(word);
        string after = After(word, index, replacement, keepSpace);
        _text.Length = index;
        _text.Append(after);
        _delivered = Math.Max(_delivered, _dropped + index + replacement.Length);
    }

    private string After(TypedWord word, int index, string replacement, bool keepSpace)
    {
        // "voce" -> "você", mas no texto já é "Voce": a maiúscula fica
        if (char.IsUpper(_text[index]) && char.IsLower(word.Text[0])) replacement = char.ToUpper(replacement[0]) + replacement[1..];
        int end = index + word.Text.Length;
        string after = replacement + _text.ToString(end, _text.Length - end);
        return keepSpace ? after : after.TrimEnd();
    }

    /// <summary>
    /// O mínimo a digitar para trocar um texto pelo outro, com o cursor no fim dele:
    /// de "voce " para "você" bastam dois Backspaces e um "ê".
    /// </summary>
    public static Edit? Difference(string before, string after)
    {
        int same = 0;
        while (same < before.Length && same < after.Length && before[same] == after[same]) same++;
        string removed = before[same..];

        // Emojis: um Backspace pode apagar vários caracteres de uma vez, e a conta não fecharia
        if (removed.Any(c => char.IsSurrogate(c) || c is '\u200D' or '\uFE0F')) return null;
        return new Edit(removed.Length, after[same..]);
    }

    private int IndexOf(TypedWord word)
    {
        long index = word.Position - _dropped;
        if (index < 0 || index + word.Text.Length > _text.Length) return -1;
        string there = WordExtractor.Normalize(_text.ToString((int)index, word.Text.Length));
        // A maiúscula automática pode ter entrado depois que a palavra foi lida
        if (!there.Equals(word.Text, StringComparison.OrdinalIgnoreCase)) return -1;

        // "casa" que virou "casaco" não é mais a mesma palavra
        int end = (int)index + word.Text.Length;
        return end < _text.Length && char.IsLetter(_text[end]) ? -1 : (int)index;
    }

    public IReadOnlyList<TypedWord> Process(KeyInput key)
    {
        switch (key.Kind)
        {
            case KeyKind.Break or KeyKind.Move:
                Reset();
                return [];

            case KeyKind.Backspace:
                // Por guardarmos o trecho todo (e não só a palavra atual), dá para apagar
                // o espaço, arrumar a palavra anterior e ela é verificada de novo.
                if (_text.Length > 1 && char.IsSurrogatePair(_text[^2], _text[^1])) _text.Length -= 2;
                else if (_text.Length > 0) _text.Length--;
                _delivered = Math.Min(_delivered, _dropped + WordStart); // a palavra pode mudar: entrega de novo
                return [];

            case KeyKind.Enter or KeyKind.Tab:
            {
                var words = CloseChunk();
                // Campo ou linha nova. O separador fica para sabermos que a próxima palavra começa do zero.
                Reset();
                _text.Append(key.Kind == KeyKind.Enter ? '\n' : '\t');
                return words;
            }

            default:
                if (char.IsWhiteSpace(key.Char))
                {
                    var words = CloseChunk();
                    Append(key.Char);
                    return words;
                }
                if (Closers.Contains(key.Char))
                {
                    var words = EndsInLetter ? CloseChunk() : [];
                    Append(key.Char);
                    return words;
                }
                Append(key.Char);
                return [];
        }
    }

    /// <summary>Espaço ou pontuação que termina uma palavra ou um atalho. A barra não: "/etc/mail" é um caminho.</summary>
    public static bool Ends(char c) => char.IsWhiteSpace(c) || c != '/' && Closers.Contains(c);

    /// <summary>Um erro mais atrás que o que você acabou de digitar revelou.</summary>
    /// <param name="ended">True se o último caractere é o espaço ou a pontuação que fechou a palavra.</param>
    /// <param name="closed">True se a última palavra está completa.</param>
    public (TypedWord Word, string Right)? InHindsight(bool ended, bool closed)
    {
        string text = _text.ToString(0, _text.Length - (ended ? 1 : 0));
        return Hindsight.Find(text, closed) is { } fix ? (new TypedWord(fix.Word, true, _dropped + fix.Index), fix.Right) : null;
    }

    /// <summary>
    /// O possível atalho que está sendo digitado, com o prefixo: "/mail". Só no começo de uma palavra,
    /// para "fulano@mail" e "site.com/mail" não contarem.
    /// </summary>
    public TypedWord? CurrentTrigger
    {
        get
        {
            int start = _text.Length;
            while (start > 0 && Shortcuts.IsNameChar(_text[start - 1])) start--;
            if (start == 0 || start == _text.Length || !Shortcuts.Prefixes.Contains(_text[start - 1])) return null;
            start--;
            if (start > 0 && !char.IsWhiteSpace(_text[start - 1]) && !"([{\"'“‘".Contains(_text[start - 1])) return null;
            return new TypedWord(_text.ToString(start, _text.Length - start), true, _dropped + start);
        }
    }

    /// <summary>Entrega a palavra em andamento como se ela tivesse terminado, sem digitar nada.</summary>
    public IReadOnlyList<TypedWord> Flush() => EndsInLetter ? CloseChunk() : [];

    private void Append(char c)
    {
        _text.Append(c);
        if (_text.Length <= MaxLength) return;
        _text.Remove(0, MaxLength / 2);
        _startConfirmed = false;
        _dropped += MaxLength / 2;
    }

    /// <summary>
    /// As palavras novas desde o último espaço. Olha o trecho inteiro, e não só a última palavra,
    /// para reconhecer URLs, e-mails e código.
    /// </summary>
    private List<TypedWord> CloseChunk()
    {
        int start = _text.Length;
        while (start > 0 && !char.IsWhiteSpace(_text[start - 1])) start--;
        if (start == _text.Length) return [];

        var words = WordExtractor.Extract(_text.ToString(start, _text.Length - start), startKnown: start > 0 || _startConfirmed, _dropped + start)
            .Where(w => w.Position >= _delivered).ToList();
        _delivered = _dropped + _text.Length;
        return words;
    }
}
