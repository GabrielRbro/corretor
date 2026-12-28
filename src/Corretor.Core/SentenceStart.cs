namespace Corretor.Core;

public enum StartKind
{
    /// <summary>No meio de uma frase.</summary>
    None,
    /// <summary>Depois de ponto, interrogação ou exclamação.</summary>
    Sentence,
    /// <summary>Primeira palavra de uma linha.</summary>
    Line,
    /// <summary>Não vimos o que vem antes.</summary>
    Unknown,
}

/// <summary>Descobre se uma palavra começa uma frase ou uma linha.</summary>
public static class SentenceStart
{
    private const string Opening = "\"'“‘«([{*_¿¡", Closing = "\"'”’»)]}*_", Bullets = "-–—*•>";

    // Depois destas, o ponto não termina a frase: "o Sr. Silva", "ex. disso"
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "sr", "sra", "srs", "sras", "srta", "dr", "dra", "drs", "prof", "profa", "eng", "exmo", "exma", "av", "tel", "cel",
        "ex", "obs", "pág", "pag", "págs", "vol", "cap", "fig", "art", "núm", "num", "nº", "aprox", "máx", "mín", "min", "max",
        "etc", "ref", "cf", "vs", "ltda", "cia", "jr", "seg", "qtd", "mr", "mrs", "ms", "st", "inc", "no", "approx", "dept",
    };

    /// <param name="end">Onde a palavra começa.</param>
    public static StartKind At(string text, int end)
    {
        int i = end;
        while (i > 0 && Opening.Contains(text[i - 1])) i--;
        if (i == 0) return StartKind.Unknown;
        if (!char.IsWhiteSpace(text[i - 1])) return StartKind.None;

        i = SkipSpaces(text, i);
        if (i == 0) return StartKind.Unknown;
        if (IsNewLine(text[i - 1])) return StartKind.Line;
        if (text[i - 1] == '\t') return StartKind.None; // Tab leva a outro campo, e ali pode ser um e-mail ou usuário

        // "- comprar pão" no começo da linha
        if (Bullets.Contains(text[i - 1]) && SkipSpaces(text, i - 1) is var before && before > 0 && IsNewLine(text[before - 1])) return StartKind.Line;

        while (i > 0 && Closing.Contains(text[i - 1])) i--;
        if (i == 0) return StartKind.None;
        if (text[i - 1] is '!' or '?') return StartKind.Sentence;
        if (text[i - 1] != '.') return StartKind.None;

        i--;
        if (i > 0 && text[i - 1] == '.') return StartKind.None; // "bom... sei lá": reticências costumam continuar a frase
        int stop = i;
        while (i > 0 && char.IsLetter(text[i - 1])) i--;
        string last = text[i..stop];
        // "J. Silva" e "p. ex.": uma letra só é inicial. Sem letras ("em 2024."), é fim de frase mesmo.
        return last.Length == 1 || Abbreviations.Contains(last) ? StartKind.None : StartKind.Sentence;
    }

    private static int SkipSpaces(string text, int i)
    {
        while (i > 0 && char.IsWhiteSpace(text[i - 1]) && !IsNewLine(text[i - 1]) && text[i - 1] != '\t') i--;
        return i;
    }

    private static bool IsNewLine(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>
    /// Onde começa, no texto do app, a palavra cuja primeira letra você acabou de digitar. O app pode demorar a responder:
    /// o texto pode ainda não ter essa letra, ou já ter mais uma ou duas palavras.
    /// </summary>
    /// <param name="before">O texto do app até o cursor.</param>
    /// <param name="typed">A letra e tudo que você digitou depois dela, até agora.</param>
    public static int WordTyped(string before, string typed)
    {
        int arrived = Math.Min(typed.Length, before.Length);
        while (arrived > 0 && !before.EndsWith(typed[..arrived], StringComparison.OrdinalIgnoreCase)) arrived--;
        int i = before.Length - arrived;
        while (i > 0 && char.IsLetter(before[i - 1])) i--;
        return i;
    }
}
