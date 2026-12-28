namespace Corretor.Core;

/// <summary>
/// Diz quanto uma sequência de palavras faz sentido em português. Combina três coisas:
/// quão comum é cada palavra, que tipo de palavra costuma vir depois de quais (artigo, substantivo, verbo...)
/// e que pares de palavras já apareceram juntos. A gramática é o que permite julgar frases nunca vistas.
/// </summary>
public sealed class Grammar
{
    private readonly record struct Reading(int Tag, double Chance, double TagShare); // um dos tipos que a palavra pode ter

    private const int Start = -1;
    private const int PairStrength = 30;  // quantas vezes um par precisa aparecer para valer mais que a gramática
    private const int MaxStates = 12;
    private const double Unknown = 2e-8;

    private readonly List<double> _tagCounts = [];
    private readonly Dictionary<long, int> _triples = [], _doubles = [], _doubleContexts = [];
    private readonly Dictionary<int, int> _singleContexts = [];
    private readonly Dictionary<string, (int Tag, int Count)[]> _words = [], _endings = [];
    private readonly Dictionary<(string, string), int> _pairs = [];
    private readonly Dictionary<string, int> _firsts = [];
    private readonly Dictionary<string, double> _chances = [];
    private readonly Dictionary<string, Reading[]> _readings = []; // já calculadas
    private readonly double _total;

    public Grammar(string path, FrequencyList frequencies)
    {
        var wordCounts = new Dictionary<string, int>();
        foreach (string line in File.ReadLines(path))
        {
            string[] p = line.Split(' ');
            switch (p[0])
            {
                case "T": _tagCounts.Add(int.Parse(p[2])); break;
                case "S":
                {
                    int a = int.Parse(p[1]), b = int.Parse(p[2]), c = int.Parse(p[3]), n = int.Parse(p[4]);
                    _triples[Key(a, b, c)] = n;
                    Add(_doubleContexts, Key(a, b, 0), n);
                    Add(_doubles, Key(0, b, c), n);
                    Add(_singleContexts, b, n);
                    break;
                }
                case "W":
                    _words[p[1]] = Counts(p);
                    wordCounts[p[1]] = _words[p[1]].Sum(t => t.Count);
                    break;
                case "F": _endings[p[1]] = Counts(p); break;
                case "P":
                    _pairs[(p[1], p[2])] = int.Parse(p[3]);
                    Add(_firsts, p[1], int.Parse(p[3]));
                    break;
            }
        }
        _total = _tagCounts.Sum();

        // Metade legendas de filmes (conversa), metade textos anotados (escrita)
        double spoken = frequencies.Entries.Sum(e => frequencies.Count(e.Word));
        foreach (var e in frequencies.Entries)
            _chances.TryAdd(e.Word.ToLowerInvariant(), 0.5 * frequencies.Count(e.Word) / spoken);
        foreach (var (word, n) in wordCounts)
            _chances[word] = _chances.GetValueOrDefault(word) + 0.5 * n / _total;

        static (int, int)[] Counts(string[] p) =>
            p[2..].Select(x => x.Split(':')).Select(x => (int.Parse(x[0]), int.Parse(x[1]))).ToArray();
        static void Add<T>(Dictionary<T, int> d, T key, int n) where T : notnull => d[key] = d.GetValueOrDefault(key) + n;
    }

    private static long Key(int a, int b, int c) => ((a + 1L) << 40) | ((b + 1L) << 20) | (c + 1L);

    /// <summary>
    /// Logaritmo da chance das palavras a partir de <paramref name="from"/>, dadas as anteriores.
    /// Só serve para comparar versões da mesma frase: a maior faz mais sentido.
    /// </summary>
    /// <param name="words">Em minúsculas. A pontuação conta como palavra.</param>
    public double Score(IReadOnlyList<string> words, int from = 0)
    {
        List<(int A, int B, double Chance)> states = [(Start, Start, 1)];
        string previous = "^";
        double result = 0;
        for (int i = 0; i < words.Count; i++)
        {
            var next = new Dictionary<(int, int), double>();
            double fit = 0;
            var readings = ReadingsOf(words[i]);
            foreach (var (a, b, chance) in states)
            foreach (var r in readings)
            {
                double x = chance * Follows(a, b, r.Tag) * r.Chance / r.TagShare;
                next[(b, r.Tag)] = next.GetValueOrDefault((b, r.Tag)) + x;
                fit += x;
            }
            if (i >= from)
            {
                double alone = (_chances.GetValueOrDefault(words[i]) + Unknown) * Math.Max(fit, 1e-9);
                result += Math.Log((_pairs.GetValueOrDefault((previous, words[i])) + PairStrength * alone)
                    / (_firsts.GetValueOrDefault(previous) + PairStrength));
            }

            var best = next.OrderByDescending(s => s.Value).Take(MaxStates).ToList();
            double sum = Math.Max(best.Sum(s => s.Value), 1e-300);
            states = best.Select(s => (s.Key.Item1, s.Key.Item2, s.Value / sum)).ToList();
            previous = words[i];
        }
        return result;
    }

    /// <summary>A chance de um tipo de palavra depois de outros dois. Sem exemplos suficientes, olha só o último.</summary>
    private double Follows(int a, int b, int c)
    {
        double p = (_tagCounts[c] + 0.1) / _total;
        p = (_doubles.GetValueOrDefault(Key(0, b, c)) + 10 * p) / (_singleContexts.GetValueOrDefault(b) + 10);
        return (_triples.GetValueOrDefault(Key(a, b, c)) + 10 * p) / (_doubleContexts.GetValueOrDefault(Key(a, b, 0)) + 10);
    }

    private Reading[] ReadingsOf(string word)
    {
        if (_readings.TryGetValue(word, out var known)) return known;

        var chances = new Dictionary<int, double>();
        double seen = 0;
        if (_words.TryGetValue(word, out var counts))
        {
            seen = counts.Sum(c => c.Count);
            foreach (var (tag, n) in counts) chances[tag] = n / (seen + 1);
        }
        if (seen < 20)
        {
            // Palavra rara: o final dela diz muito (-ando, -mente, -ões)
            (int Tag, int Count)[]? like = null;
            for (int size = Math.Min(4, word.Length); size > 0 && like is null; size--) _endings.TryGetValue(word[^size..], out like);
            like ??= [(0, 1)];
            double sum = like.Sum(c => c.Count);
            foreach (var (tag, n) in like) chances[tag] = chances.GetValueOrDefault(tag) + n / sum / (seen + 1);
        }
        return _readings[word] = chances.OrderByDescending(c => c.Value).Take(8)
            .Select(c => new Reading(c.Key, c.Value, _tagCounts[c.Key] / _total)).ToArray();
    }
}
