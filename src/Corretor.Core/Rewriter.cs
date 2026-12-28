using System.Text.RegularExpressions;

namespace Corretor.Core;

/// <summary>
/// Erros que não estão dentro de uma palavra, mas na divisão entre elas: "pore xemplo", "acham,os", "exem plo".
/// E palavras certas trocadas por outras parecidas: "preciso de mas tempo". Monta as versões possíveis da frase
/// e deixa a <see cref="Grammar"/> dizer qual faz mais sentido.
/// </summary>
/// <param name="known">A palavra bem escrita, se é comum (acento esquecido é perdoado); senão, null.</param>
/// <param name="exists">A palavra existe, em qualquer idioma ligado, mesmo que rara.</param>
public sealed partial class Rewriter(Grammar grammar, Func<string, string?> known, Func<string, bool> exists)
{
    private const int Context = PortugueseContext.Words;

    // Quanto pesa um erro de digitação perto do sentido da frase, na escala da gramática
    private const double EditWeight = 6;
    private const double SureGain = 6;

    [GeneratedRegex(@"\p{L}[\p{L}'’\-]*|[,.;:!?()]|\d+")]
    private static partial Regex Token();

    [GeneratedRegex(@"^(?<a>\p{L}+)(?<x>[,.;:!?\[\]´`~^0-9])(?<b>\p{L}+)$")]
    private static partial Regex Intruder();

    private sealed record Version(string Text, string[] Words, double EditCost);

    /// <summary>As palavras e a pontuação antes de uma posição, na mesma frase, em ordem.</summary>
    private static List<string> Before(string text, int end)
    {
        var tokens = Token().Matches(text[Math.Max(0, end - 60)..end]).Select(m => m.Value.ToLowerInvariant()).ToList();
        int stop = tokens.FindLastIndex(t => t is "." or "!" or "?");
        return tokens.Skip(Math.Max(stop + 1, tokens.Count - Context)).ToList();
    }

    /// <summary>"acham,os" e "pore xemplo".</summary>
    /// <param name="text">O que foi digitado, terminando em uma palavra completa.</param>
    public Hindsight.Fix? Spacing(string text)
    {
        int start = text.Length;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        while (start < text.Length && "([{\"“‘«".Contains(text[start])) start++;
        string chunk = text[start..];

        if (Intruder().Match(chunk) is { Success: true } m && m.Groups["a"].Value.Skip(1).All(char.IsLower))
            return Decide(text, start, chunk, Untangle(m.Groups["a"].Value, m.Groups["x"].Value[0], m.Groups["b"].Value), touching: true);

        if (Resolved(text, start, chunk) is { } resolved) return resolved;

        // Duas palavras com um espaço só no meio
        if (chunk.Length == 0 || !chunk.All(char.IsLetter) || start < 2 || text[start - 1] != ' ') return null;
        int first = start - 1;
        while (first > 0 && char.IsLetter(text[first - 1])) first--;
        if (first == start - 1 || first > 0 && !char.IsWhiteSpace(text[first - 1]) && !"([{\"“‘«".Contains(text[first - 1])) return null;
        string left = text[first..(start - 1)];
        // Siglas, nomes e palavras que existem: não há o que consertar
        if (chunk.Any(char.IsUpper) || left.Skip(1).Any(char.IsUpper) || exists(left) && exists(chunk)) return null;
        return Decide(text, first, text[first..], Regroup(left.ToLowerInvariant(), chunk), touching: false);
    }

    /// <summary>"eles acham,os" não diz se é "achamos" ou "acham, os". "eles acham,os jogos" diz.</summary>
    private Hindsight.Fix? Resolved(string text, int start, string after)
    {
        if (start < 2 || text[start - 1] != ' ' || !after.All(char.IsLetter) || !exists(after)) return null;
        int first = start - 1;
        while (first > 0 && !char.IsWhiteSpace(text[first - 1])) first--;
        string chunk = text[first..(start - 1)];
        return Intruder().Match(chunk) is { Success: true } m && m.Groups["a"].Value.Skip(1).All(char.IsLower)
            ? Decide(text, first, chunk, Untangle(m.Groups["a"].Value, m.Groups["x"].Value[0], m.Groups["b"].Value), touching: true, after.ToLowerInvariant())
            : null;
    }

    /// <summary>O caractere entrou sem querer, entrou no lugar de uma letra, ou faltou o espaço depois dele.</summary>
    private IEnumerable<Version> Untangle(string left, char x, string right)
    {
        left = left.ToLowerInvariant();
        if (left.Length + right.Length < 3) yield break;
        string end = right.ToLowerInvariant();

        if (left.Length + end.Length >= 4 && Common(left + end) is { } joined) yield return new(joined, [joined], EditCost.IsNear(x, left[^1]) || EditCost.IsNear(x, end[0]) ? 0.5 : 0.9);
        foreach (char letter in EditCost.LettersNear(x))
            if (Common(left + letter + end) is { } replaced) yield return new(replaced, [replaced], 0.6);

        // "fim.agora" pode ser um endereço; "fim.Agora" não
        if (",;:!?".Contains(x) || x == '.' && char.IsUpper(right[0]))
            if (Common(left) is { } a && Common(end) is { } b)
                yield return new($"{a}{x} {(char.IsUpper(right[0]) ? char.ToUpper(b[0]) + b[1..] : b)}", [a, x.ToString(), b], 0.4);
    }

    /// <summary>A divisão entre as duas palavras ficou uma letra fora do lugar, ou sobrou um espaço.</summary>
    private IEnumerable<Version> Regroup(string left, string right)
    {
        if (left.Length > 1) foreach (var v in Pairs(left[..^1], left[^1] + right)) yield return v;
        if (right.Length > 1) foreach (var v in Pairs(left + right[0], right[1..])) yield return v;
        if (left.Length + right.Length >= 4 && Common(left + right) is { } joined) yield return new(joined, [joined], 0.6);

        // Duas palavras de verdade saindo de uma que não existe já é prova forte: aqui valem até as raras
        IEnumerable<Version> Pairs(string a, string b) =>
            from x in Forms(a) from y in Forms(b) select new Version($"{x} {y}", [x, y], 0.5);

        IEnumerable<string> Forms(string word)
        {
            string? common = Common(word);
            if (common is not null) yield return common;
            if (word.Length >= 4 && common != word && exists(word)) yield return word;
        }
    }

    private static readonly HashSet<string> SingleLetters = ["a", "e", "o", "é", "à"];

    private string? Common(string word) => word.Length == 1 ? (SingleLetters.Contains(word) ? word : null) : known(word);

    private Hindsight.Fix? Decide(string text, int index, string typed, IEnumerable<Version> versions, bool touching, string? after = null)
    {
        var before = Before(text, index);
        string[] next = after is null ? [] : [after];
        var ranked = versions.DistinctBy(v => v.Text)
            .Select(v => (v.Text, Score: grammar.Score([.. before, .. v.Words, .. next], before.Count) - v.EditCost * EditWeight - Clash(before, v.Words[0])))
            .OrderByDescending(v => v.Score).ToList();
        if (ranked.Count == 0) return null;

        // Quanto melhora em relação a deixar como está
        double asIs = grammar.Score([.. before, .. typed.ToLowerInvariant().Split(' '), .. next], before.Count);
        double gain = ranked[0].Score - asIs;
        // Vírgula colada na letra seguinte nunca está certa; ponto e número podem ser endereço ou código
        bool wrong = touching && typed.Any(c => ",;:!?".Contains(c));
        if (gain < 0 && !wrong) return null;
        bool sure = (gain >= SureGain || wrong) && (ranked.Count == 1 || ranked[0].Score - ranked[1].Score >= (after is not null ? 0.5 : touching ? 1.5 : 2.5));
        return new Hindsight.Fix(index, typed, ranked.Take(3).Select(r => Hindsight.WithCaseOf(typed, r.Text)).ToList(), sure, typed.ToLowerInvariant());
    }

    /// <summary>"eles achamos" e "nós acham" não existem: o sujeito logo antes decide sozinho.</summary>
    private static double Clash(List<string> before, string verb) => before.LastOrDefault() switch
    {
        "eu" or "ele" or "ela" or "você" or "vc" or "eles" or "elas" or "vocês" or "vcs" when verb.EndsWith("mos") => 12,
        "nós" when verb.EndsWith("am") || verb.EndsWith("em") => 12,
        _ => 0,
    };

    // Palavras que existem e se confundem, e quanto a outra precisa fazer mais sentido para trocar.
    // Os números vêm de textos corretos: são os que quase nunca mexem no que já estava certo.
    private static readonly Dictionary<string, (string Right, double Gain)[]> Confusions = new()
    {
        ["esta"] = [("está", 2.5)], ["da"] = [("dá", 4)], ["pais"] = [("país", 2.5)], ["la"] = [("lá", 3)],
        ["mas"] = [("mais", 5)], ["mais"] = [("mas", 5)], ["nos"] = [("nós", 5)], ["as"] = [("às", 5.5)],
        ["e"] = [("é", 8)], ["a"] = [("há", 5.5)], ["tem"] = [("têm", 5.5)], ["vem"] = [("vêm", 5.5)],
        ["sem"] = [("cem", 5)], ["cem"] = [("sem", 4)], ["traz"] = [("trás", 3)], ["trás"] = [("traz", 3)],
        ["mal"] = [("mau", 5)], ["mau"] = [("mal", 5)], ["por"] = [("pôr", 4)],
        ["analise"] = [("análise", 2.5)], ["pratica"] = [("prática", 3)], ["critica"] = [("crítica", 3)], ["publica"] = [("pública", 3)],
    };

    // Depois destas, "mas" quase sempre era "mais". Depois de um adjetivo não: "bonito mas caro" está certo.
    private static readonly HashSet<string> BeforeMore =
    [
        "de", "do", "da", "o", "a", "os", "as", "um", "no", "na", "com", "por", "sem", "que", "cada", "vez", "é", "era", "foi", "são", "ser", "está", "estão",
        "ficou", "ficar", "fica", "muito", "bem", "pouco", "ainda", "nada", "nunca", "nem", "tem", "ter", "tenho", "temos", "quero", "quer", "preciso", "precisa",
    ];

    /// <summary>"preciso de mas tempo", "ele esta aqui", "isso e bom": quem decide é a palavra seguinte.</summary>
    /// <param name="text">O que foi digitado, terminando na palavra seguinte à duvidosa.</param>
    public Hindsight.Fix? Confusion(string text)
    {
        int next = text.Length;
        while (next > 0 && char.IsLetter(text[next - 1])) next--;
        if (next == text.Length || next < 2 || text[next - 1] != ' ') return null;
        int start = next - 1;
        while (start > 0 && char.IsLetter(text[start - 1])) start--;
        if (start == next - 1 || start > 0 && !char.IsWhiteSpace(text[start - 1])
            || start > 1 && text[start - 2] == '-') return null; // "colocá - la"

        string typed = text[start..(next - 1)], word = typed.ToLowerInvariant(), after = text[next..].ToLowerInvariant();
        if (!Confusions.TryGetValue(word, out var options) || typed.Skip(1).Any(char.IsUpper) || !exists(after)) return null;

        var before = Before(text, start);
        double asIs = grammar.Score([.. before, word, after], before.Count);
        string last = before.LastOrDefault() ?? "";
        if (word == "mas" && !BeforeMore.Contains(last)) return null;
        double discount = word == "e" && last is ("isso" or "isto" or "aquilo") ? 3 : 0;
        foreach (var (right, gain) in options)
            if (grammar.Score([.. before, right, after], before.Count) - asIs >= gain - discount)
                return new Hindsight.Fix(start, typed, [Hindsight.WithCaseOf(typed, right)], true, $"{word} {after}");
        return null;
    }
}
