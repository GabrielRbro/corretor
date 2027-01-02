using System.Text.RegularExpressions;

namespace Corretor.Core;

/// <summary>Espaços e sinais sobrando: "oi , tudo", "sério ?", "casa,, e", "fim ..", "oi  tudo".</summary>
public static partial class Punctuation
{
    /// <param name="Index">Onde começa, no texto.</param>
    /// <param name="Typed">O trecho errado.</param>
    /// <param name="Right">O que fica no lugar.</param>
    public readonly record struct Fix(int Index, string Typed, string Right);

    // Os sinais só se aproximam de algo escrito na mesma linha. Mais de 2 espaços é alinhamento, não descuido.
    private const string Written = @"(?<=[\p{L}\p{N})\]""”»'’%!?])";

    // "sério ?" na hora em que o sinal é digitado. Dois-pontos e ponto e vírgula ficam de fora: ":)" e ";)"
    [GeneratedRegex(Written + @" {1,2}(?<keep>[,?!])$")]
    private static partial Regex Apart();

    // "casa,," e "casa, ,"
    [GeneratedRegex(Written + @" ?(?<keep>,) ?,$")]
    private static partial Regex TwoCommas();

    // "fim ." só quando vem o espaço: antes disso poderia ser ".net" ou "..."
    [GeneratedRegex(@"(?<=[\p{L}\p{N})\]""”»]) {1,2}(?<keep>\.)(?= $)")]
    private static partial Regex DotApart();

    // "fim.. " tem um a mais; "fim... " são reticências. Depois de número pode ser um intervalo.
    [GeneratedRegex(@"(?<=\p{L}[)\]""”»]?)\.(?<keep>\.)(?= $)")]
    private static partial Regex TwoDots();

    // "oi  tudo ", quando a segunda palavra termina
    [GeneratedRegex(@"(?<=[\p{L}\p{N},.!?;:)”»])(?<keep> ) {1,2}(?=\p{L}[\p{L}'’-]*[\s,.!?]$)")]
    private static partial Regex TwoSpaces();

    /// <param name="text">O que foi digitado, terminando na última tecla.</param>
    public static Fix? Find(string text)
    {
        if (text.Length < 3) return null;
        Regex[] rules = text[^1] switch
        {
            ',' => [TwoCommas(), Apart(), TwoSpaces()],
            '?' or '!' => [Apart(), TwoSpaces()],
            ' ' => [DotApart(), TwoDots(), TwoSpaces()],
            '.' or '\n' => [TwoSpaces()],
            _ => [],
        };
        foreach (var rule in rules)
            if (rule.Match(text) is { Success: true } m) return new Fix(m.Index, m.Value, m.Groups["keep"].Value);
        return null;
    }
}
