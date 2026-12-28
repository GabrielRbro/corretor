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
        Missing = 0.8,     // qando / quando
        MissingVowel = 0.5, // qndo / quando: muita gente come vogais
        FirstLetter = 0.3, // a mais: quase ninguém erra a primeira letra
        Separator = 0.4,   // guardachuva / guarda-chuva
        Shuffled = 0.7,    // asm / mas
        Other = 1;

    public static double Between(string typed, string word)
    {
        typed = typed.ToLowerInvariant();
        word = word.ToLowerInvariant();
        if (typed == word) return 0;
        string a = RemoveAccents(typed), b = RemoveAccents(word);

        var d = new double[a.Length + 1, b.Length + 1];
        for (int i = 1; i <= a.Length; i++) d[i, 0] = d[i - 1, 0] + Remove(a, i - 1);
        for (int j = 1; j <= b.Length; j++) d[0, j] = d[0, j - 1] + Insert(b, j - 1);

        for (int i = 1; i <= a.Length; i++)
        for (int j = 1; j <= b.Length; j++)
        {
            double replace = a[i - 1] == b[j - 1] ? (typed[i - 1] == word[j - 1] ? 0 : Accent)
                : b[j - 1] == '-' ? 2
                : AreNeighbors(a[i - 1], b[j - 1]) ? Neighbor
                : Other;
            double best = Math.Min(d[i - 1, j - 1] + replace,
                Math.Min(d[i - 1, j] + Remove(a, i - 1), d[i, j - 1] + Insert(b, j - 1)));
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] && a[i - 1] != a[i - 2])
                best = Math.Min(best, d[i - 2, j - 2] + Swap);
            d[i, j] = best;
        }

        double cost = d[a.Length, b.Length];
        if (a[0] != b[0]) cost += FirstLetter;

        // Palavra curta com as letras certas na ordem errada: os dedos foram mais rápidos que a ordem
        bool shuffled = a.Length is >= 3 and <= 6 && a.Length == b.Length && a.Order().SequenceEqual(b.Order());
        return shuffled ? Math.Min(cost, Shuffled) : cost;
    }

    /// <summary>Uma letra a mais em <paramref name="a"/>.</summary>
    private static double Remove(string a, int i)
    {
        if (i > 0 && a[i] == a[i - 1]) return Double;
        bool bumped = i > 0 && AreNeighbors(a[i], a[i - 1]) || i + 1 < a.Length && AreNeighbors(a[i], a[i + 1]);
        return bumped ? ExtraNeighbor : Other;
    }

    /// <summary>Uma letra que faltou.</summary>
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
    public static string RemoveAccents(string s) =>
        s.All(char.IsAscii) ? s
        : string.Concat(s.Select(c => char.IsAscii(c) ? c : c.ToString().Normalize(NormalizationForm.FormD)[0]));

    public static uint LettersOf(string plain)
    {
        uint bits = 0;
        foreach (char c in plain) bits |= 1u << (c is >= 'a' and <= 'z' ? c - 'a' : 26);
        return bits;
    }

    public static int DifferentLetters(uint a, uint b) => BitOperations.PopCount(a ^ b);
}
