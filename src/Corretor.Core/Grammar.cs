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
    private const int MaxStates = 12;
    private const double Unknown = 2e-8;

    private readonly List<double> _tagCounts = [];
    private readonly Dictionary<long, int> _triples = [], _doubles = [], _doubleContexts = [];
    private readonly Dictionary<int, int> _singleContexts = [];
    private readonly Dictionary<string, (int Tag, int Count)[]> _words = [], _endings = [];
    private readonly PhraseModel _phrases;
    private readonly Func<string, bool> _isName;
    private readonly FrequencyList _spoken;
    private readonly Dictionary<string, Reading[]> _readings = []; // já calculadas
    private readonly double _total;

    public Grammar(string folder, FrequencyList frequencies)
    {
        _phrases = new PhraseModel(Path.Combine(folder, "frases.bin"));
        _isName = frequencies.IsName;
        _spoken = frequencies;
        foreach (string line in File.ReadLines(Path.Combine(folder, "gramatica.txt")))
        {
            string[] p = line.Split(' ');
            switch (p[0])
            {
                case "T":
                    if (p[1].StartsWith("VERBF") || p[1].StartsWith("AUXF")) _finite.Add(_tagCounts.Count);
                    _kinds.Add(new[] { "NOUN", "DET", "PRON", "ADJ", "VERB", "ADP", "ADV", "NUM" }.FirstOrDefault(p[1].StartsWith) ?? (p[1].StartsWith("PROPN") ? "NOUN" : p[1]));
                    _tagCounts.Add(int.Parse(p[2]));
                    break;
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
                    break;
                case "F": _endings[p[1]] = Counts(p); break;
            }
        }
        _total = _tagCounts.Sum();

        static (int, int)[] Counts(string[] p) =>
            p[2..].Select(x => x.Split(':')).Select(x => (int.Parse(x[0]), int.Parse(x[1]))).ToArray();
        static void Add<T>(Dictionary<T, int> d, T key, int n) where T : notnull => d[key] = d.GetValueOrDefault(key) + n;
    }

    // Metade legendas de filmes (conversa), metade textos anotados (escrita)
    private double Alone(string word) =>
        0.5 * _spoken.Chance(word) + (_words.TryGetValue(word, out var tags) ? 0.5 * tags.Sum(t => t.Count) / _total : 0);

    private static long Key(int a, int b, int c) => ((a + 1L) << 40) | ((b + 1L) << 20) | (c + 1L);

    /// <summary>
    /// Logaritmo da chance das palavras a partir de <paramref name="from"/>, dadas as anteriores.
    /// Só serve para comparar versões da mesma frase: a maior faz mais sentido.
    /// </summary>
    /// <param name="words">Em minúsculas. A pontuação conta como palavra.</param>
    public double Score(IReadOnlyList<string> words, int from = 0) => Continue(After(words.Take(from)), words.Skip(from));

    /// <summary>O que já foi escrito antes, pronto para comparar várias continuações sem refazer a conta.</summary>
    public sealed class Context
    {
        internal (int A, int B, double Chance)[] States = [(Start, Start, 1)];
        internal int First, Second;
    }

    public Context After(IEnumerable<string> words)
    {
        var context = new Context { First = _phrases.Start, Second = _phrases.Start };
        foreach (string word in words) context = Next(context, word, out _);
        return context;
    }

    /// <summary>Logaritmo da chance de estas palavras virem em seguida.</summary>
    public double Continue(Context context, IEnumerable<string> words)
    {
        double result = 0;
        foreach (string word in words)
        {
            context = Next(context, word, out double chance);
            result += Math.Log(chance);
        }
        return result;
    }

    private Context Next(Context context, string word, out double chance)
    {
        var readings = ReadingsOf(word);
        var next = new List<(int A, int B, double Chance)>(context.States.Length * readings.Length);
        double fit = 0;
        foreach (var r in readings)
        foreach (var (a, b, before) in context.States)
        {
            double x = before * Follows(a, b, r.Tag) * r.Chance / r.TagShare;
            fit += x;
            int same = next.FindIndex(n => n.A == b && n.B == r.Tag);
            if (same < 0) next.Add((b, r.Tag, x));
            else next[same] = (b, r.Tag, next[same].Chance + x);
        }

        int id = _phrases.IdOf(word, _isName);
        double alone = (Alone(word) + Unknown) * Math.Max(fit, 1e-9);
        chance = _phrases.Chance(context.First, context.Second, id, alone);
        // O modelo sabe a chance de vir um nome ali, não a de vir este nome
        if (id == _phrases.AnyName) chance *= _spoken.ShareOfNames(word);

        next.Sort((x, y) => y.Chance.CompareTo(x.Chance));
        if (next.Count > MaxStates) next.RemoveRange(MaxStates, next.Count - MaxStates);
        double sum = Math.Max(next.Sum(s => s.Chance), 1e-300);
        return new Context { States = next.Select(s => (s.A, s.B, s.Chance / sum)).ToArray(), First = context.Second, Second = id };
    }

    /// <summary>A chance de um tipo de palavra depois de outros dois. Sem exemplos suficientes, olha só o último.</summary>
    private double Follows(int a, int b, int c)
    {
        double p = (_tagCounts[c] + 0.1) / _total;
        p = (_doubles.GetValueOrDefault(Key(0, b, c)) + 10 * p) / (_singleContexts.GetValueOrDefault(b) + 10);
        return (_triples.GetValueOrDefault(Key(a, b, c)) + 10 * p) / (_doubleContexts.GetValueOrDefault(Key(a, b, 0)) + 10);
    }

    private Dictionary<string, int>? _plainTags;

    private readonly HashSet<int> _finite = [];
    private readonly List<string> _kinds = [];

    /// <summary>A classe da palavra, sem gênero nem número: NOUN, DET, PRON, ADJ, VERB...</summary>
    public string KindOf(string word) => char.IsLetter(word[0]) ? _isName(word) ? "NOUN" : _kinds[TagOf(word)] : word;

    /// <summary>O verbo que faz a frase andar: "é", "fala", "foram". Infinitivo e gerúndio não contam.</summary>
    public bool IsFiniteVerb(int tag) => _finite.Contains(tag);

    /// <summary>O tipo mais provável de uma palavra, mesmo sem os acentos.</summary>
    public int TagOf(string word)
    {
        if (_words.TryGetValue(word, out var exact)) return exact.MaxBy(t => t.Count).Tag;
        string plain = EditCost.RemoveAccents(word);
        _plainTags ??= _words.GroupBy(w => EditCost.RemoveAccents(w.Key))
            .ToDictionary(g => g.Key, g => g.SelectMany(w => w.Value).GroupBy(t => t.Tag).MaxBy(t => t.Sum(x => x.Count))!.Key);
        if (_plainTags.TryGetValue(plain, out int tag)) return tag;
        for (int size = Math.Min(4, plain.Length); size > 0; size--)
            if (_endings.TryGetValue(plain[^size..], out var like)) return like[0].Tag;
        return 0;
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
