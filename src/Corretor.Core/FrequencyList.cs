namespace Corretor.Core;

/// <summary>As palavras mais usadas de um idioma, com quantas vezes cada uma aparece em legendas de filmes.</summary>
public sealed class FrequencyList
{
    // Letras presentes na palavra, um bit por letra: descarta candidatas distantes sem comparar tudo
    public readonly record struct Entry(string Word, string Plain, uint Letters, double Rarity, bool IsName);

    private readonly Dictionary<string, double> _counts = new(StringComparer.OrdinalIgnoreCase);

    public Entry[] Entries { get; }

    public FrequencyList(string path)
    {
        var lines = File.ReadLines(path)
            .Select(l => l.Split(' '))
            .Select(p => (Word: p[0], Count: double.Parse(p[1])))
            .ToList();
        double top = lines.Max(l => l.Count);

        Entries = lines.Select(l =>
        {
            string plain = EditCost.RemoveAccents(l.Word.ToLowerInvariant());
            return new Entry(l.Word, plain, EditCost.LettersOf(plain), Math.Log(top / l.Count), char.IsUpper(l.Word[0]));
        }).ToArray();
        foreach (var (word, count) in lines)
        {
            _counts.TryAdd(word, count);
            if (char.IsUpper(word[0])) _names.TryAdd(word, word);
        }
    }

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public bool IsName(string word) => _names.ContainsKey(word);

    /// <summary>O nome próprio com a maiúscula no lugar, ou null.</summary>
    public string? NameOf(string word) => _names.GetValueOrDefault(word);
    public bool Contains(string word) => _counts.ContainsKey(word);
    public double Count(string word) => _counts.GetValueOrDefault(word);

    /// <summary>0 para a palavra mais comum do idioma, uns 11 para as mais raras da lista, null fora dela.</summary>
    public double? Rarity(string word) =>
        _counts.TryGetValue(word, out double count) ? Math.Log(_counts.Values.First() / count) : null;
}
