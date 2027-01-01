namespace Corretor.Core;

/// <summary>Separa as palavras de um trecho sem espaços: "(olá,mundo)!" vira "olá" e "mundo".</summary>
public static class WordExtractor
{
    private const int MaxAcronymLength = 5;

    public static List<TypedWord> Extract(string chunk, bool startKnown, long position = 0)
    {
        var words = new List<TypedWord>();
        if (LooksTechnical(chunk)) return words;

        int i = 0;
        while (i < chunk.Length)
        {
            if (!char.IsLetter(chunk[i])) { i++; continue; }

            int start = i;
            while (i < chunk.Length && (char.IsLetter(chunk[i]) || IsInnerJoiner(chunk, i))) i++;

            string word = Normalize(chunk[start..i]);
            if (word.Length > 1 && !IsAcronym(word))
                words.Add(new TypedWord(word, startKnown || start > 0, position + start));
        }
        return words;
    }

    /// <summary>
    /// As palavras antes da posição <paramref name="end"/>, na mesma frase, em minúsculas,
    /// da mais próxima para a mais distante.
    /// </summary>
    public static IReadOnlyList<string> Previous(string text, int end, int max, bool commas = false)
    {
        var words = new List<string>();
        int i = end;
        while (words.Count < max)
        {
            while (i > 0 && !char.IsLetterOrDigit(text[i - 1]))
            {
                if (".!?;:\n\r\t/".Contains(text[--i])) return words;
                if (commas && text[i] == ',') words.Add(",");
            }
            if (i == 0) return words;
            int stop = i;
            while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '-' or '\'' or '’')) i--;
            words.Add(text[i..stop].ToLowerInvariant());
        }
        return words;
    }

    /// <summary>A palavra em que o cursor está encostado, ou null.</summary>
    public static TypedWord? At(string text, int caret)
    {
        int start = caret, end = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        foreach (var word in Extract(text[start..end], startKnown: true, start))
            if (word.Position <= caret && caret <= word.Position + word.Text.Length) return word;
        return null;
    }

    /// <summary>O acento agudo solto e o apóstrofo curvo contam como apóstrofo. O tamanho não muda.</summary>
    public static string Normalize(string word) => word.Replace('’', '\'').Replace('´', '\'');

    // Hífen e apóstrofo só fazem parte da palavra entre letras: guarda-chuva, d'água, don't
    private static bool IsInnerJoiner(string s, int i) =>
        s[i] is '-' or '\'' or '’' or '´'
        && i > 0 && char.IsLetter(s[i - 1])
        && i + 1 < s.Length && char.IsLetter(s[i + 1]);

    /// <summary>URLs, e-mails, caminhos, código, números: não são texto para corrigir.</summary>
    private static bool LooksTechnical(string s)
    {
        // "inteligente/automatico" é texto; "/ajuda", "https:/", "src/app/main/teste" não
        int slashes = s.Count(c => c == '/');
        if (slashes > 0 && (s[0] == '/' || slashes > 2 || s.Contains(":/") || s.Contains("//"))) return true;

        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsDigit(s[i]) || "@\\_#=<>{}|$&*+`".Contains(s[i])) return true;

            // Ponto ou dois-pontos entre letras: google.com, std::string
            if (s[i] is '.' or ':' && i > 0 && i + 1 < s.Length
                && char.IsLetter(s[i - 1]) && (char.IsLetter(s[i + 1]) || s[i + 1] == ':'))
                return true;
        }
        return false;
    }

    private static bool IsAcronym(string w) => w.Length <= MaxAcronymLength && w.All(char.IsUpper);

}
