using System.Text.RegularExpressions;

namespace Corretor.Core;

/// <summary>
/// Erros que só aparecem com o que vem depois: em "até as 12:00", é a hora que mostra que "as" é "às".
/// </summary>
public static partial class Hindsight
{
    /// <param name="Index">Onde está a palavra, no texto recebido.</param>
    /// <param name="Rights">Da mais para a menos provável.</param>
    /// <param name="IsSure">Dá para corrigir sem perguntar.</param>
    /// <param name="Key">
    /// Com que nome guardar uma recusa. Na concordância é "do jogos", e não "do":
    /// recusar uma vez não pode calar todas as outras.
    /// </param>
    public sealed record Fix(int Index, string Word, IReadOnlyList<string> Rights, bool IsSure, string Key);

    // Em todas, o grupo "w" é a palavra a trocar, e o texto termina no que acabou de ser digitado.

    // Hora completa: vale sem esperar o espaço
    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>as) \d{1,2}(:\d{2}|h)$", RegexOptions.IgnoreCase)]
    private static partial Regex Time();

    // Só em números: "as duas horas seguintes" costuma ser duração
    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>as) (1?\d|2[0-3]) horas$", RegexOptions.IgnoreCase)]
    private static partial Regex Hours();

    // Espera a palavra seguinte: "às vezes eu", mas "as vezes que eu fui"
    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>as) vezes,? (?!(que|em|de)$)\p{L}+$", RegexOptions.IgnoreCase)]
    private static partial Regex Sometimes();

    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>as) (pressas|escondidas|cegas|avessas)$", RegexOptions.IgnoreCase)]
    private static partial Regex Manner();

    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>esta) (?!(quando|segundo|mundo|fundo)$)(\p{L}{2,}ndo|bem|mal|muito|tão|meio|pronto|certo|errado|com|sem|no|na|nos|nas|em|tudo|ok)$", RegexOptions.IgnoreCase)]
    private static partial Regex Is();

    [GeneratedRegex(@"(?<![\p{L}\d])(?<w>da) (pra|para)$", RegexOptions.IgnoreCase)]
    private static partial Regex Possible();

    [GeneratedRegex(@"(?<![\p{L}\d])(isso|isto|aquilo) (?<w>e) (muito|um|uma|bom|ruim|verdade|bem|mentira|normal)$", RegexOptions.IgnoreCase)]
    private static partial Regex ThatIs();

    // "entre as 8h", "desde as 8h" e "para as 8h" são sem crase
    private static readonly HashSet<string>
        NoCrase = [.. "entre desde para pra após durante sobre com contra por todas perante".Split(' ')],
        BeforeSometimes = [.. "todas de para quantas entre foram eram são".Split(' ')],
        BeforeNoun = [.. "com para pra por de em sobre entre sem contra até desde após durante e ou que como é sendo toda".Split(' ')];

    public static string WithCaseOf(string model, string s) => char.IsUpper(model[0]) ? char.ToUpper(s[0]) + s[1..] : s;

    /// <param name="text">O que foi digitado até aqui.</param>
    /// <param name="closed">False no meio de uma palavra, quando só a hora já dá para reconhecer.</param>
    public static Fix? Find(string text, bool closed)
    {
        if (Match(Time(), "às", NoCrase) is { } time) return time;
        if (!closed) return null;
        return Match(Hours(), "às", NoCrase) ?? Match(Sometimes(), "às", BeforeSometimes) ?? Match(Manner(), "às", [])
            ?? Match(Is(), "está", BeforeNoun) ?? Match(Possible(), "dá", []) ?? Match(ThatIs(), "é", []);

        Fix? Match(Regex rule, string right, HashSet<string> notAfter)
        {
            var match = rule.Match(text);
            if (!match.Success) return null;
            var w = match.Groups["w"];
            var before = WordExtractor.Previous(text, w.Index, 6);
            if (before.Count > 0 && notAfter.Contains(before[0])) return null;
            // "entre as 10h e as 12h"
            if (right == "às" && before.Contains("entre")) return null;
            return new Fix(w.Index, w.Value, [WithCaseOf(w.Value, right)], true, w.Value);
        }
    }
}
