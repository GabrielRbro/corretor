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

    /// <summary>True se a próxima letra começa uma palavra.</summary>
    public bool AtWordStart => _text.Length == 0 || char.IsWhiteSpace(_text[^1]);

    public void Reset()
    {
        _dropped += _text.Length + 1;
        _text.Clear();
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
            return word is { } w ? w with { Position = w.Position + _dropped, StartKnown = w.Position > 0 } : null;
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
    }

    private string After(TypedWord word, int index, string replacement, bool keepSpace)
    {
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
        if (there != word.Text) return -1;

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
                return [];

            case KeyKind.Enter or KeyKind.Tab:
            {
                var words = CloseChunk();
                // Campo ou linha nova. O separador fica para sabermos que a próxima palavra começa do zero.
                Reset();
                _text.Append('\n');
                return words;
            }

            default:
                if (char.IsWhiteSpace(key.Char))
                {
                    var words = CloseChunk();
                    Append(key.Char);
                    return words;
                }
                if (key.Char == '/')
                {
                    // "inteligente/automatico": a barra fecha a primeira palavra; a segunda fecha no espaço
                    var words = _text.Length > 0 && char.IsLetter(_text[^1]) ? CloseChunk() : [];
                    Append('/');
                    return words;
                }
                Append(key.Char);
                return [];
        }
    }

    private void Append(char c)
    {
        _text.Append(c);
        if (_text.Length <= MaxLength) return;
        _text.Remove(0, MaxLength / 2);
        _dropped += MaxLength / 2;
    }

    /// <summary>
    /// Pega o trecho desde o último espaço. Só decidimos aqui, e não na pontuação,
    /// porque em "google." ainda não dá para saber se vem um espaço ou "com".
    /// </summary>
    private List<TypedWord> CloseChunk()
    {
        int start = _text.Length;
        while (start > 0 && !char.IsWhiteSpace(_text[start - 1])) start--;
        if (start == _text.Length) return [];

        string chunk = _text.ToString(start, _text.Length - start);
        int slash = chunk.LastIndexOf('/');
        var words = WordExtractor.Extract(chunk, startKnown: start > 0, _dropped + start);
        // O que vem antes da barra já saiu quando ela foi digitada
        return slash < 0 ? words : words.Where(w => w.Position > _dropped + start + slash).ToList();
    }
}
