namespace Corretor.Core;

public enum DiaryKind { Undone, Rewritten }

/// <param name="Typed">O que você digitou.</param>
/// <param name="Left">O que o corretor deixou no lugar; igual a Typed se ele não mexeu.</param>
/// <param name="Final">O que ficou, por sua decisão.</param>
/// <param name="Context">Poucas palavras em volta, com a palavra entre colchetes.</param>
public sealed record DiaryEntry(DiaryKind Kind, string Typed, string Left, string Final, string Context)
{
    public string Line => string.Join('\t', Kind, Typed, Left, Final, Context);

    public string Describe() => Kind == DiaryKind.Undone ? $"{Typed}  →  {Left}, e você desfez"
        : Typed == Left ? $"{Typed}  →  {Final}, consertado por você"
        : $"{Typed}  →  {Left}, e você trocou por {Final}";
}

/// <summary>
/// Os casos em que o corretor errou ou deixou passar, para você rever e mandar a quem mantém o programa.
/// Guarda trechos do que você digita, então só é usado se você ligar.
/// </summary>
public sealed class ErrorDiary
{
    private const int MaxEntries = 500;

    private readonly string? _path;
    private readonly Lock _lock = new();
    private readonly List<DiaryEntry> _entries = [];

    /// <param name="path">Null para não gravar nada (testes).</param>
    public ErrorDiary(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        foreach (string line in File.ReadLines(path))
            if (line.Split('\t') is [var kind, var typed, var left, var final, var context] && Enum.TryParse(kind, out DiaryKind k))
                _entries.Add(new(k, typed, left, final, context));
    }

    /// <summary>Do mais novo para o mais antigo.</summary>
    public IReadOnlyList<DiaryEntry> All
    {
        get { lock (_lock) return _entries.AsEnumerable().Reverse().ToList(); }
    }

    public void Add(DiaryEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
            Save();
        }
    }

    public void Remove(IEnumerable<DiaryEntry> entries)
    {
        lock (_lock)
        {
            foreach (var e in entries) _entries.Remove(e);
            Save();
        }
    }

    public static string ToText(IEnumerable<DiaryEntry> entries) =>
        string.Join(Environment.NewLine, entries.Select(e => $"{e.Describe()}   ({e.Context})"));

    /// <summary>Até 3 palavras antes e 2 depois. Números, e-mails e endereços viram "…": não fazem falta para entender o erro.</summary>
    /// <param name="before">Da mais próxima para a mais distante.</param>
    /// <param name="after">O texto que vem depois da palavra.</param>
    public static string Around(IReadOnlyList<string> before, string word, string after)
    {
        var next = after.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetterOrDigit)).Take(2);
        return string.Join(' ', [.. before.Take(3).Reverse().Select(Hide), $"[{word}]", .. next.Select(Hide)]);

        static string Hide(string w) => w.Any(c => char.IsDigit(c) || "@/\\_".Contains(c)) || w.Trim('.').Contains('.') ? "…" : w;
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            if (_entries.Count == 0) File.Delete(_path);
            else File.WriteAllLines(_path, _entries.Select(e => e.Line));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Grava na próxima mudança
        }
    }
}

/// <summary>Percebe quando você volta, apaga e reescreve uma palavra que já tinha terminado.</summary>
public sealed class Rewrites
{
    private const int MaxWords = 20;
    private const double MaxCost = 1.6; // mais diferente que isso, você mudou de ideia, não consertou

    private readonly List<(long Position, string Typed, string Left)> _words = [];

    /// <returns>O que você tinha digitado e o que o corretor deixou, se esta palavra é um conserto; senão, null.</returns>
    public (string Typed, string Left)? Finish(TypedWord word)
    {
        int i = _words.FindIndex(w => w.Position == word.Position);
        (string Typed, string Left)? old = i < 0 ? null : (_words[i].Typed, _words[i].Left);
        // O que vinha depois foi apagado para chegar até aqui
        _words.RemoveAll(w => w.Position >= word.Position);
        _words.Add((word.Position, word.Text, word.Text));
        if (_words.Count > MaxWords) _words.RemoveAt(0);

        return old is { } o && word.Text.Length >= 3 && o.Left.Length >= 3
            && !o.Left.Equals(word.Text, StringComparison.OrdinalIgnoreCase)
            && EditCost.Between(o.Left, word.Text) <= MaxCost ? o : null;
    }

    /// <summary>O corretor trocou (ou desfez) a palavra que começa nesta posição.</summary>
    public void Changed(TypedWord word, string left)
    {
        int moved = left.Length - word.Text.Length;
        for (int i = 0; i < _words.Count; i++)
        {
            var w = _words[i];
            if (w.Position == word.Position) _words[i] = w with { Left = left };
            else if (w.Position > word.Position) _words[i] = w with { Position = w.Position + moved };
        }
        // "pore xemplo" virou "por exemplo": já não dá para dizer qual pedaço era qual
        if (word.Text.Contains(' ') || left.Contains(' ')) _words.RemoveAll(w => w.Position >= word.Position && w.Position < word.Position + left.Length);
    }
}
