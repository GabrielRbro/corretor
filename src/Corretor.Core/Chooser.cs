using System.Collections.Frozen;

namespace Corretor.Core;

/// <summary>
/// Decide entre palavras que existem e se confundem: "e" ou "é", "a" ou "há", "manda" ou "mandar".
/// Cada dúvida tem um pequeno classificador (regressão logística) que olha três palavras para trás, duas para a
/// frente e a pontuação. Os pesos são treinados por ferramentas/TreinarDuvidas.
/// </summary>
public sealed class Chooser
{
    public const int Size = 1 << 20;      // pesos, um byte cada
    public const float Scale = 1 / 16f;

    /// <summary>"~": ainda não foi digitado.</summary>
    public const string Unknown = "~";
    private const string Start = "^", End = "$";

    private static readonly string[][] Groups =
    [
        ["e", "é"], ["a", "à", "há"], ["as", "às"], ["da", "dá", "dar"], ["esta", "está"], ["la", "lá"], ["nos", "nós"], ["mas", "mais"],
        ["tem", "têm"], ["vem", "vêm"], ["pais", "país"], ["por", "pôr"], ["sem", "cem"], ["traz", "trás"], ["mal", "mau"], ["vê", "ver"],
        ["de", "dê"], ["vez", "fez"], ["analise", "análise"], ["pratica", "prática"], ["critica", "crítica"], ["publica", "pública"],
    ];

    // Duas dúvidas valem para qualquer verbo: o R que some ("vou compra") e o U que some ("ela fico brava")
    private const string LostR = "+r", LostU = "+u";

    private static readonly FrozenDictionary<string, string[]> GroupOf =
        Groups.SelectMany(g => g.Select(w => (w, g))).ToFrozenDictionary(x => x.w, x => x.g);

    private readonly sbyte[] _weights;
    private readonly Func<string, int> _tagOf;
    private readonly Func<string, bool> _isName, _isVerb;
    private readonly Func<int, bool> _isFinite;

    /// <summary>Quantas palavras para trás interessam: a frase até ali, para saber se ela já tem verbo.</summary>
    public const int Reach = 14;

    /// <param name="tagOf">O tipo mais provável de uma palavra (artigo, verbo...).</param>
    /// <param name="isFinite">Se o tipo é de verbo conjugado.</param>
    /// <param name="isVerb">É um infinitivo ("mandar") ou um passado em -ou ("mandou") conhecido.</param>
    public Chooser(sbyte[] weights, Func<string, int> tagOf, Func<int, bool> isFinite, Func<string, bool> isName, Func<string, bool> isVerb) =>
        (_weights, _tagOf, _isFinite, _isName, _isVerb) = (weights, tagOf, isFinite, isName, isVerb);

    /// <summary>As formas entre as quais esta palavra pode estar trocada, com o nome da dúvida. Null se não há dúvida.</summary>
    public (string Name, string[] Forms)? FormsOf(string word)
    {
        if (GroupOf.TryGetValue(word, out var group)) return (group[0], group);
        if (word.Length < 3) return null;
        if ("aei".Contains(word[^1]) && _isVerb(word + "r")) return (LostR, [word, word + "r"]);
        if (word[^1] == 'o' && _isVerb(word + "u")) return (LostU, [word, word + "u"]);
        return null;
    }

    /// <summary>Só para treinar: a dúvida em que esta palavra, certa, é a resposta.</summary>
    public (string Name, string[] Forms)? DoubtAnsweredBy(string word) =>
        FormsOf(word) ?? (word.Length > 3 && word[^1] is 'r' or 'u' && FormsOf(word[..^1]) is { } shorter && shorter.Forms.Contains(word) ? shorter : null);

    /// <summary>As duas palavras (ou sinais) depois da posição. Depois do fim da frase não há mais nada a saber.</summary>
    public static (string First, string Second) After(string text, int position)
    {
        string first = Next(ref position);
        return (first, ".!?;:".Contains(first) ? End : Next(ref position));

        string Next(ref int i)
        {
            while (i < text.Length && text[i] is ' ' or '"' or '“' or '”' or '(') i++;
            if (i >= text.Length) return Unknown;
            if (text[i] is '\n' or '\r') return End;
            if (!char.IsLetterOrDigit(text[i])) return text[i++].ToString();
            int start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or '\'' && i + 1 < text.Length && char.IsLetter(text[i + 1]))) i++;
            return text[start..i].ToLowerInvariant();
        }
    }

    /// <param name="before">Até <see cref="Reach"/> palavras anteriores, da mais próxima para a mais distante; vírgulas contam.</param>
    /// <returns>A chance de cada forma, na ordem de Forms, para quem escreve certo.</returns>
    public double[] Chances(string name, string[] forms, IReadOnlyList<string> before, string first, string second)
    {
        Span<int> features = stackalloc int[MaxFeatures];
        int count = Features(name, forms[0], before, first, second, features);
        var scores = new double[forms.Length];
        for (int c = 0; c < forms.Length; c++)
            for (int i = 0; i < count; i++) scores[c] += _weights[Slot(features[i], c)] * Scale;
        double top = scores.Max(), sum = 0;
        for (int c = 0; c < scores.Length; c++) sum += scores[c] = Math.Exp(scores[c] - top);
        for (int c = 0; c < scores.Length; c++) scores[c] /= sum;
        return scores;
    }

    public static int Slot(int feature, int form) => (feature + form * 40503) & (Size - 1);

    public const int MaxFeatures = 48;

    public int Features(string name, string word, IReadOnlyList<string> before, string first, string second, Span<int> into)
    {
        string p1 = At(0), p2 = At(1), p3 = At(2), n1 = Plain(first), n2 = Plain(second);
        int t1 = TagAt(0), t2 = TagAt(1), u1 = Tag(first), u2 = Tag(second);
        int n = 0;
        int seed = Hash(17, name);
        Add(into, 0, "");
        Add(into, 1, p1); Add(into, 2, p2); Add(into, 3, p2, p1); Add(into, 4, p3, p2, p1);
        Add(into, 5, n1); Add(into, 6, n2); Add(into, 7, n1, n2); Add(into, 8, p1, n1); Add(into, 9, p2, p1, n1);
        AddTags(into, 10, t1, -9, -9); AddTags(into, 11, u1, -9, -9); AddTags(into, 12, u2, -9, -9); AddTags(into, 13, t1, u1, -9);
        AddTags(into, 14, t2, t1, -9); AddTags(into, 15, u1, u2, -9); AddTags(into, 16, t1, u1, u2); AddTags(into, 17, t2, t1, u1);
        AddMixed(into, 18, p1, u1, u2); AddMixed(into, 19, n1, t1, t2); AddMixed(into, 20, p1, u1, -9); AddMixed(into, 21, n1, t1, -9);
        AddMixed(into, 27, n1, u2, t1);

        // Onde a frase está: já tem verbo? há quantas palavras? passou uma vírgula depois dele? e é uma oração com "que"?
        int verb = -1, comma = -1, that = -1;
        for (int i = 0; i < before.Count; i++)
        {
            if (verb < 0 && _isFinite(TagAt(i))) verb = i;
            if (comma < 0 && before[i] == ",") comma = i;
            if (that < 0 && before[i] is "que" or "quem" or "onde" or "quando" or "se" or "porque" or "como") that = i;
        }
        int clause = verb < 0 ? 0 : that >= 0 && that < verb ? 1 : comma >= 0 && comma < verb ? 2 : 3;
        int far = Math.Min(verb, 4), start = Math.Min(before.Count, 5);
        AddTags(into, 28, clause, far, -9); AddTags(into, 29, clause, u1, -9); AddTags(into, 30, clause, t1, u1); AddTags(into, 31, clause, start, u1);
        AddMixed(into, 32, n1, clause, t1); AddTags(into, 33, clause, u1, u2); AddTags(into, 34, clause * 8 + far + 1, t1, u1); AddMixed(into, 35, p1, clause, u1);
        if (name[0] == '+')
        {
            string w = EditCost.RemoveAccents(word);
            Add(into, 22, w); Add(into, 23, w, p1); Add(into, 24, w, n1);
            AddMixed(into, 25, w, t1, -9); AddMixed(into, 26, w, u1, -9);
        }
        return n;

        string At(int i) => i < before.Count ? Plain(before[i]) : Start;
        int TagAt(int i) => i < before.Count ? Tag(before[i]) : Tag(Start);
        int Tag(string s) => char.IsLetter(s[0]) ? _isName(s) ? -2 : _tagOf(s) : char.IsDigit(s[0]) ? -3 : -10 - s[0];
        void Add(Span<int> f, int kind, string a, string b = "", string c = "") => f[n++] = Hash(Hash(Hash(seed * 31 + kind, a), b), c);
        void AddTags(Span<int> f, int kind, int a, int b, int c) => f[n++] = Mix(Mix(Mix(seed * 31 + kind, a), b), c);
        void AddMixed(Span<int> f, int kind, string a, int b, int c) => f[n++] = Mix(Mix(Hash(seed * 31 + kind, a), b), c);
    }

    // Sem acento: quem esquece o de "é" também esquece o das palavras em volta
    private string Plain(string word) => char.IsDigit(word[0]) ? "#" : !char.IsLetter(word[0]) ? word
        : word is "tom" or "mary" or "maria" or "john" || _isName(word) ? "@" : EditCost.RemoveAccents(word);

    private static int Hash(int h, string s)
    {
        foreach (char c in s) h = (h ^ c) * 16777619;
        return Mix(h, s.Length);
    }

    private static int Mix(int h, int x)
    {
        h = (h ^ x) * 16777619;
        return h ^ (int)((uint)h >> 15);
    }
}
