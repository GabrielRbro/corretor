using System.Numerics;
using System.Text;

namespace Corretor.Core;

/// <summary>
/// Quanto "custa" alguém querer digitar uma palavra e sair outra. É a distância de
/// Damerau-Levenshtein com pesos: os erros que as pessoas realmente cometem custam menos.
/// </summary>
public static class EditCost
{
    private const double
        Accent = 0.15,     // voce / você
        Swap = 0.5,        // qaundo / quando
        Double = 0.4,      // cachoro / cachorro
        Neighbor = 0.6,    // tecla do lado: quandp / quando
        ExtraNeighbor = 0.5, // esbarrou na do lado: nãoi / não
        Missing = 0.6,     // qando / quando
        ExtraOther = 0.75, // uma letra a mais, longe das vizinhas: possivecl / possível
        MissingVowel = 0.5, // qndo / quando: muita gente come vogais
        FirstLetter = 0.3, // a mais: quase ninguém erra a primeira letra
        Separator = 0.4,   // guardachuva / guarda-chuva
        Shuffled = 0.6,    // asm / mas
        Other = 1;

    /// <param name="habits">Os erros que esta pessoa comete muito custam menos.</param>
    public static double Between(string typed, string word, TypingHabits? habits = null)
    {
        typed = typed.ToLowerInvariant();
        word = word.ToLowerInvariant();
        return Between(typed, RemoveAccents(typed), word, RemoveAccents(word), double.MaxValue, habits);
    }

    /// <summary>O mesmo, com tudo já em minúsculas e sem acentos calculados. Para comparar com milhares de palavras.</summary>
    /// <param name="max">Acima disso não interessa: desiste cedo e devolve infinito.</param>
    public static double Between(string typed, string a, string word, string b, double max, TypingHabits? habits)
    {
        if (typed == word) return 0;
        // Trocar a ordem das duas primeiras ("eltras") não é errar a primeira letra
        bool turned = a.Length > 1 && b.Length > 1 && a[0] == b[1] && a[1] == b[0];
        double extra = a[0] != b[0] && !turned ? FirstLetter : 0;
        // Palavra curta com as letras certas na ordem errada: os dedos foram mais rápidos que a ordem
        double shuffled = a.Length is >= 3 and <= 6 && a.Length == b.Length && SameLetters(a, b) ? Shuffled : double.PositiveInfinity;

        // Só três linhas da tabela por vez, na pilha: aqui passa a lista inteira de palavras a cada erro
        int width = b.Length + 1;
        if (width > 64) return double.PositiveInfinity;
        Span<double> before = stackalloc double[width], last = stackalloc double[width], row = stackalloc double[width];
        for (int j = 1; j < width; j++) last[j] = last[j - 1] + Insert(b, j - 1, habits);
        double lastBest = 0;
        for (int i = 1; i <= a.Length; i++)
        {
            double remove = Remove(a, i - 1, habits);
            double best = row[0] = last[0] + remove;
            for (int j = 1; j < width; j++)
            {
                double cost = Math.Min(last[j - 1] + Replace(typed, word, a, b, i - 1, j - 1, habits),
                    Math.Min(last[j] + remove, row[j - 1] + Insert(b, j - 1, habits)));
                if (IsSwap(a, b, i, j)) cost = Math.Min(cost, before[j - 2] + Turn(a, i, habits));
                row[j] = cost;
                if (cost < best) best = cost;
            }
            // Uma troca de ordem pula uma linha, por isso olha as duas últimas
            if (Math.Min(best, lastBest) + extra > max) return shuffled <= max ? shuffled : double.PositiveInfinity;
            lastBest = best;
            var free = before;
            before = last;
            last = row;
            row = free;
        }
        return Math.Min(last[b.Length] + extra, shuffled);
    }

    private static bool SameLetters(string a, string b)
    {
        Span<int> counts = stackalloc int[128];
        foreach (char c in a) if (c < 128) counts[c]++;
        foreach (char c in b) if (c >= 128 || --counts[c] < 0) return false;
        return true;
    }

    /// <summary>O custo só das letras, sem contar acentos: esquecer um acento quase nunca deixa dúvida.</summary>
    public static double OfLetters(string typed, string word, TypingHabits? habits = null) =>
        Between(RemoveAccents(typed), RemoveAccents(word), habits);

    /// <summary>d[i, j] é o custo entre as primeiras i letras digitadas e as primeiras j da palavra.</summary>
    private static double[,] Table(string typed, string word, string a, string b, TypingHabits? habits)
    {
        var d = new double[a.Length + 1, b.Length + 1];
        for (int i = 1; i <= a.Length; i++) d[i, 0] = d[i - 1, 0] + Remove(a, i - 1, habits);
        for (int j = 1; j <= b.Length; j++) d[0, j] = d[0, j - 1] + Insert(b, j - 1, habits);

        for (int i = 1; i <= a.Length; i++)
        for (int j = 1; j <= b.Length; j++)
        {
            double best = Math.Min(d[i - 1, j - 1] + Replace(typed, word, a, b, i - 1, j - 1, habits),
                Math.Min(d[i - 1, j] + Remove(a, i - 1, habits), d[i, j - 1] + Insert(b, j - 1, habits)));
            if (IsSwap(a, b, i, j)) best = Math.Min(best, d[i - 2, j - 2] + Turn(a, i, habits));
            d[i, j] = best;
        }
        return d;
    }

    /// <summary>Os erros de letra que levam da palavra certa ao que foi digitado. Acento esquecido não conta.</summary>
    public static IReadOnlyList<TypingError> Errors(string typed, string word)
    {
        string a = RemoveAccents(typed.ToLowerInvariant()), b = RemoveAccents(word.ToLowerInvariant());
        var errors = new List<TypingError>();
        if (a == b) return errors;
        var d = Table(a, b, a, b, null);
        int i = a.Length, j = b.Length;
        while (i > 0 || j > 0)
        {
            // Refaz o caminho de trás para a frente: de onde veio o menor custo?
            if (i > 0 && j > 0 && Same(d[i, j], d[i - 1, j - 1] + Replace(a, b, a, b, i - 1, j - 1, null)))
            {
                if (a[--i] != b[--j]) errors.Add(new(ErrorKind.Replaced, a[i], b[j]));
            }
            else if (IsSwap(a, b, i, j) && Same(d[i, j], d[i - 2, j - 2] + Swap))
            {
                errors.Add(new(ErrorKind.Swapped, a[i - 2], a[i - 1]));
                (i, j) = (i - 2, j - 2);
            }
            else if (i > 0 && Same(d[i, j], d[i - 1, j] + Remove(a, i - 1, null)))
            {
                i--;
                errors.Add(new(ErrorKind.Extra, a[i], a[i]));
            }
            else
            {
                j--;
                errors.Add(new(ErrorKind.Missing, b[j], b[j]));
            }
        }
        return errors;

        static bool Same(double x, double y) => Math.Abs(x - y) < 1e-9;
    }

    private static bool IsSwap(string a, string b, int i, int j) =>
        i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] && a[i - 1] != a[i - 2];

    private static double Turn(string a, int i, TypingHabits? habits) => Swap * (habits?.Factor(ErrorKind.Swapped, a[i - 2], a[i - 1]) ?? 1);

    private static double Replace(string typed, string word, string a, string b, int i, int j, TypingHabits? habits) =>
        a[i] == b[j] ? (typed[i] == word[j] ? 0 : Accent)
        : b[j] == '-' ? 2
        : (AreNeighbors(a[i], b[j]) ? Neighbor : Other) * (habits?.Factor(ErrorKind.Replaced, a[i], b[j]) ?? 1);

    /// <summary>Uma letra a mais em <paramref name="a"/>.</summary>
    private static double Remove(string a, int i, TypingHabits? habits) => Remove(a, i) * (habits?.Factor(ErrorKind.Extra, a[i], a[i]) ?? 1);

    private static double Remove(string a, int i)
    {
        if (i > 0 && a[i] == a[i - 1]) return Double;
        bool bumped = i > 0 && AreNeighbors(a[i], a[i - 1]) || i + 1 < a.Length && AreNeighbors(a[i], a[i + 1]);
        return bumped ? ExtraNeighbor : ExtraOther;
    }

    /// <summary>Uma letra que faltou.</summary>
    private static double Insert(string b, int j, TypingHabits? habits) => Insert(b, j) * (habits?.Factor(ErrorKind.Missing, b[j], b[j]) ?? 1);

    private static double Insert(string b, int j) =>
        b[j] is '-' or ' ' or '\'' ? Separator : j > 0 && b[j] == b[j - 1] ? Double
        : "aeiou".Contains(b[j]) ? MissingVowel : Missing;

    private static readonly Dictionary<char, (double X, double Y)> Keys = Keyboard();

    private static Dictionary<char, (double, double)> Keyboard()
    {
        // Cada fileira começa um pouco mais para a direita que a de cima
        (string Letters, double Offset)[] rows = [("qwertyuiop", 0), ("asdfghjkl", 0.25), ("zxcvbnm", 0.75)];
        return rows.SelectMany((row, y) => row.Letters.Select((c, x) => (c, (x + row.Offset, (double)y))))
            .ToDictionary(k => k.c, k => k.Item2);
    }

    // Pontuação e números do ABNT2, na mesma grade das letras
    private static readonly Dictionary<char, (double X, double Y)> OtherKeys = new()
    {
        [','] = (7.75, 2), ['.'] = (8.75, 2), [';'] = (9.75, 2), ['ç'] = (9.25, 1), ['~'] = (10.25, 1), ['^'] = (10.25, 1),
        [']'] = (11.25, 1), ['´'] = (10, 0), ['`'] = (10, 0), ['['] = (11, 0),
        ['1'] = (-0.5, -1), ['2'] = (0.5, -1), ['3'] = (1.5, -1), ['4'] = (2.5, -1), ['5'] = (3.5, -1),
        ['6'] = (4.5, -1), ['7'] = (5.5, -1), ['8'] = (6.5, -1), ['9'] = (7.5, -1), ['0'] = (8.5, -1),
    };

    /// <summary>As letras em volta de uma tecla que não é letra: as que alguém queria quando ela saiu.</summary>
    public static IEnumerable<char> LettersNear(char key) =>
        OtherKeys.TryGetValue(key, out var p) ? Keys.Where(k => IsClose(k.Value, p)).Select(k => k.Key) : [];

    public static bool IsNear(char key, char letter) =>
        OtherKeys.TryGetValue(key, out var p) && Keys.TryGetValue(RemoveAccents(letter.ToString())[0], out var q) && IsClose(p, q);

    private static bool IsClose((double X, double Y) p, (double X, double Y) q) =>
        (p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y) < 1.6;

    private static bool AreNeighbors(char a, char b)
    {
        if (a == b || !Keys.TryGetValue(a, out var p) || !Keys.TryGetValue(b, out var q)) return false;
        return IsClose(p, q);
    }

    /// <summary>Sem acentos, com o mesmo número de letras.</summary>
    public static string RemoveAccents(string s)
    {
        if (s.All(char.IsAscii)) return s;
        // Um caractere de cada vez, para as posições continuarem batendo; metades de emoji ficam como estão
        return string.Concat(s.Select(c => char.IsSurrogate(c) ? c : c.ToString().Normalize(NormalizationForm.FormD)[0]));
    }

    public static uint LettersOf(string plain)
    {
        uint bits = 0;
        foreach (char c in plain) bits |= 1u << (c is >= 'a' and <= 'z' ? c - 'a' : 26);
        return bits;
    }

    public static int DifferentLetters(uint a, uint b) => BitOperations.PopCount(a ^ b);
}
