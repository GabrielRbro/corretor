namespace Corretor.Core;

/// <summary>
/// O que as palavras anteriores dizem sobre a próxima: gênero, número e quais costumam vir juntas.
/// </summary>
public sealed class PortugueseContext
{
    /// <summary>Quantas palavras para trás olhamos.</summary>
    public const int Words = 3;

    // Gender: m, f ou - (não varia ou não se sabe). Number: s, p ou -.
    // Noun: aparece como substantivo nos textos. NotNoun: quase nunca é um ("alguns", "são", "cinco").
    private readonly record struct Form(char Gender, char Number, bool IsAlsoVerb, string Plural, bool Noun = false, bool NotNoun = false);

    // Um artigo ou parecido, com as quatro formas dele: do, da, dos, das
    private readonly record struct Determiner(string[] Forms, char Gender, char Number);

    private readonly Dictionary<string, Determiner> _determiners = [];
    private readonly Dictionary<string, (string[] Forms, bool Participle)> _adjectives = [];

    // Quanto mais longe, menos pesa
    private static readonly double[] Closeness = [1, 0.6, 0.4];
    private const double Disagreement = 0.3;

    private readonly Dictionary<string, Form> _forms = [];
    private readonly Dictionary<(string, string), int> _pairs = [];

    public PortugueseContext(string folder)
    {
        foreach (string line in File.ReadLines(Path.Combine(folder, "concordancia.txt")))
        {
            string[] p = line.Split(' ');
            _forms[p[0]] = new Form(p[1][0], p[2][0], p[3].Contains('v'), p.Length > 4 ? p[4] : "", p[3].Contains('n'), p[3].Contains('a'));
        }
        foreach (string line in File.ReadLines(Path.Combine(folder, "pares_pt.txt")))
        {
            string[] p = line.Split(' ');
            _pairs[(p[0], p[1])] = int.Parse(p[2]);
        }
        foreach (string line in File.ReadLines(Path.Combine(folder, "adjetivos.txt")))
        {
            string[] p = line.Split(' ');
            foreach (string f in p[..4]) _adjectives.TryAdd(f, (p[..4], p.Length > 4));
        }
        foreach (string line in Families.Split('|'))
        {
            string[] f = line.Split(' ');
            for (int i = 0; i < 4; i++) _determiners[f[i]] = new Determiner(f, "mf"[i % 2], "sp"[i / 2]);
        }
        Determiners("m s", "o um do no ao pelo meu teu seu nosso este esse aquele deste desse neste nesse todo outro nenhum algum muito");
        Determiners("f s", "uma da na à pela minha tua sua nossa esta essa aquela desta dessa nesta nessa toda outra nenhuma alguma muita");
        Determiners("m p", "os uns dos nos aos pelos meus teus seus nossos estes esses aqueles destes desses nestes nesses todos outros alguns muitos poucos vários dois");
        Determiners("f p", "as umas das nas às pelas minhas tuas suas nossas estas essas aquelas destas dessas nestas nessas todas outras algumas muitas poucas várias duas");
        Determiners("- p", "três quatro cinco seis sete oito nove dez");
        Determiners("m s", "ele"); Determiners("f s", "ela"); Determiners("m p", "eles"); Determiners("f p", "elas");
        // Listadas também como substantivo ("um não", "o são"), mas quase nunca usadas assim
        foreach (string w in "não sim só são fez bastante mais menos mal bem foi era tem vai ser ter".Split(' ')) _forms.Remove(w);
        // "a" fica de fora: pode ser artigo ou preposição

        void Determiners(string form, string words)
        {
            foreach (string w in words.Split(' ')) _forms[w] = new Form(form[0], form[2], false, "");
        }
    }

    /// <summary>
    /// Ajuste no custo de uma sugestão: negativo se combina com o que veio antes, positivo se destoa.
    /// </summary>
    /// <param name="previous">Palavras anteriores, em minúsculas, da mais próxima para a mais distante.</param>
    public double Cost(string candidate, IReadOnlyList<string> previous)
    {
        if (previous.Count == 0) return 0;
        candidate = candidate.ToLowerInvariant();

        double cost = -Math.Min(0.35, 0.09 * Math.Log(1 + _pairs.GetValueOrDefault((previous[0], candidate))));

        if (!_forms.TryGetValue(candidate, out var c)) return cost;
        double weight = c.IsAlsoVerb ? 0.5 : 1; // "casa" pode ser do verbo casar
        for (int i = 0; i < Math.Min(previous.Count, Words); i++)
        {
            // "casa de campo bonita": depois de uma preposição, a ligação com o que vem antes é mais fraca
            if (Prepositions.Contains(previous[i])) weight *= 0.4;
            if (!_forms.TryGetValue(previous[i], out var p)) continue;
            double w = Closeness[i] * weight * Disagreement;
            if (Differ(p.Gender, c.Gender)) cost += w;
            if (Differ(p.Number, c.Number)) cost += w;
        }
        return cost;
    }

    private const string Families = "o a os as|um uma uns umas|do da dos das|no na nos nas|ao à aos às|pelo pela pelos pelas"
        + "|meu minha meus minhas|teu tua teus tuas|seu sua seus suas|nosso nossa nossos nossas"
        + "|este esta estes estas|esse essa esses essas|aquele aquela aqueles aquelas|deste desta destes destas|desse dessa desses dessas"
        + "|daquele daquela daqueles daquelas|neste nesta nestes nestas|nesse nessa nesses nessas|naquele naquela naqueles naquelas"
        + "|outro outra outros outras|algum alguma alguns algumas|nenhum nenhuma nenhuns nenhumas|num numa nuns numas";

    private static int FormIndex(char gender, char number) => (gender == 'f' ? 1 : 0) + (number == 'p' ? 2 : 0);

    /// <summary>
    /// "do jogos" -> "dos jogos", "uma problema" -> "um problema". Quem manda é o substantivo:
    /// é mais fácil escorregar no artigo do que escrever um plural inteiro sem querer.
    /// </summary>
    /// <param name="text">O que foi digitado até aqui, terminando no substantivo.</param>
    public Hindsight.Fix? Agree(string text, Func<string, bool> isName)
    {
        int start = text.Length;
        while (start > 0 && (char.IsLetter(text[start - 1]) || text[start - 1] == '-')) start--;
        string noun = text[start..];
        if (noun.Length < 2 || !char.IsLower(noun[0]) || start < 2 || text[start - 1] != ' ') return null;

        int from = start - 1;
        while (from > 0 && char.IsLetter(text[from - 1])) from--;
        // "caixa-do jogos", "x2do": não é uma palavra inteira
        if (from > 0 && !char.IsWhiteSpace(text[from - 1]) && !"([{\"'“‘".Contains(text[from - 1])) return null;
        string typed = text[from..(start - 1)], word = typed.ToLowerInvariant();

        // "a" pode ser preposição: "fui a jogos"
        if (word is "" or "a" || !_determiners.TryGetValue(word, out var d)) return null;
        if (!_forms.TryGetValue(noun, out var n) || n.NotNoun || n.Gender == '-' || n.Number == '-' || _determiners.ContainsKey(noun) || isName(noun)) return null;
        if (n.IsAlsoVerb && Pronouns.Contains(word)) return null; // "ele o casa", "não os compra"
        if (d.Gender == n.Gender && d.Number == n.Number) return null;
        // "os jogo": quem muda é o substantivo, e isso já foi visto quando ele fechou
        if (d.Number == 'p' && n.Number == 's') return null;

        // "nosso pais" é "nosso país"; "um porta voz" e "um quebra cabeça" são compostos sem o hífen
        if (noun == "pais" || d.Gender == 'm' && CompoundStarts.Contains(noun)) return null;
        // "mil e uma coisas"
        if (word is "um" or "uma" && WordExtractor.Previous(text, from, 2) is ["e", var tens] && Tens.Contains(tens)) return null;

        string right = d.Forms[FormIndex(n.Gender, n.Number)];
        // "isso da medo" é "dá medo"; "que ele desse palpites" é do verbo dar
        bool maybeVerb = word is "da" or "desse";
        // Antes de masculino, "à" costuma ser só a preposição: "de segunda a sábado"
        bool maybePreposition = word == "à" && n.Gender == 'm';
        string[] rights = word == "da" ? [right, "dá"] : maybePreposition ? ["a", right] : [right];
        return new Hindsight.Fix(from, typed, rights.Select(x => Hindsight.WithCaseOf(typed, x)).ToList(), n.Noun && !maybeVerb && !maybePreposition, $"{word} {noun}");
    }

    /// <summary>
    /// Erros em palavras que existem, visíveis só pelo contexto: "ele esta", "o pais", "os menino", "ela está cansado".
    /// Só regras que quase não erram em texto bem escrito (os testes medem isso).
    /// </summary>
    /// <returns>A correção e se dá para fazê-la sem perguntar.</returns>
    public (string Right, bool IsSure)? Fix(string word, IReadOnlyList<string> previous) =>
        FixWord(word, previous) is { } right ? (right, false)
        : FixNumber(word, previous) is { } plural ? plural
        : FixAdjective(word, previous) is { } adjective ? (adjective, false)
        : null;

    private string? FixWord(string word, IReadOnlyList<string> previous)
    {
        if (previous.Count == 0) return null;
        string before = previous[0];

        switch (word)
        {
            case "esta": return BeforeIsVerb.Contains(before) ? "está" : null;
            case "da": return BeforeGive.Contains(before) ? "dá" : null;
            case "pais": return BeforeCountry.Contains(before) ? "país" : null;
            case "tem": return before is "eles" or "elas" ? "têm" : null;
            case "vem": return before is "eles" or "elas" ? "vêm" : null;
            case "analise" or "pratica" or "critica" or "influencia" or "denuncia" or "secretaria" when NounMarkers.Contains(before):
                return word switch
                {
                    "analise" => "análise", "pratica" => "prática", "critica" => "crítica",
                    "influencia" => "influência", "denuncia" => "denúncia", _ => null,
                };
        }

        return null;
    }

    /// <summary>"os menino" -> "os meninos"</summary>
    private (string, bool)? FixNumber(string word, IReadOnlyList<string> previous)
    {
        if (previous.Count == 0 || !PluralMarkers.Contains(previous[0]) || !_forms.TryGetValue(word, out var form)
            || form is not { Number: 's', Plural.Length: > 0 }
            || previous.Count > 1 && previous[1] is "um" or "uma"
            || !_forms.TryGetValue(previous[0], out var marker) || Differ(marker.Gender, form.Gender)) return null;
        bool sure = form.Noun && form.Gender != '-';
        if (!form.IsAlsoVerb) return (form.Plural, sure);

        // "dos jogo" só pode ser o substantivo. "os jogo" quase sempre é, menos em "eu os jogo"; "não os compra" é o verbo.
        if (!sure) return null;
        if (!Pronouns.Contains(previous[0])) return (form.Plural, true);
        return word.EndsWith('o') && !(previous.Count > 1 && previous[1] is "eu" or "não" or "que" or "já" or "nunca" or "sempre") ? (form.Plural, false) : null;
    }

    /// <summary>"os jogos novo" -> "novos", "ela está cansado" -> "cansada", "a casa é bonito" -> "bonita"</summary>
    private string? FixAdjective(string word, IReadOnlyList<string> previous)
    {
        if (previous.Count < 2 || !_adjectives.TryGetValue(word, out var adjective)) return null;

        // Pula um "muito": "ela está muito cansado"
        int i = Intensifiers.Contains(previous[0]) ? 1 : 0;
        if (i + 1 < previous.Count && (SingularLinks.Contains(previous[i]) || PluralLinks.Contains(previous[i])))
        {
            string subject = previous[i + 1];
            char number = SingularLinks.Contains(previous[i]) ? 's' : 'p';
            if (!_forms.TryGetValue(subject, out var s) || s.Number != number || s.Gender == '-') return null;
            if (subject is "ele" or "ela" or "eles" or "elas") return Inflect(s);
            // "a casa é bonito", mas não "a cor da casa é bonito" nem "essa notícia é necessário"
            if (!s.Noun || TimeWords.Contains(subject) || Impersonal.Contains(word) || i + 2 >= previous.Count || !Introduces(previous[i + 2], s)) return null;
            return Inflect(s);
        }

        // "os jogos novo". O que vem antes não pode ser uma preposição: em "o preço das casas alto", "alto" é o preço
        if (i > 0 || adjective.Participle || !_forms.TryGetValue(previous[0], out var noun) || !noun.Noun
            || noun.Gender == '-' || noun.Number == '-' || !Introduces(previous[1], noun)
            || TimeWords.Contains(previous[0])
            || previous.Count > 2 && (Prepositions.Contains(previous[2]) || previous[2] is "e" or "ou" or "que" or "como")) return null;
        return Inflect(noun);

        string? Inflect(Form like)
        {
            // "grande" e "simples" servem para vários: só é erro se a forma certa for outra
            string right = adjective.Forms[FormIndex(like.Gender, like.Number)];
            return right == word ? null : right;
        }
    }

    /// <summary>"a casa", "meus jogos": um artigo simples que concorda com o substantivo.</summary>
    private bool Introduces(string word, Form noun) =>
        _determiners.TryGetValue(word, out var d) && d.Gender == noun.Gender && d.Number == noun.Number && !Prepositions.Contains(word)
        && word is not ("ao" or "aos" or "à" or "às" or "pelos" or "pelas" or "num" or "numa" or "deste" or "desta" or "desse" or "dessa" or "neste" or "nesta" or "nesse" or "nessa");

    private static bool Differ(char a, char b) => a != '-' && b != '-' && a != b;

    private static HashSet<string> Set(string words) => [.. words.Split(' ')];

    private static readonly HashSet<string>
        Prepositions = Set("de do da dos das em no na nos nas para pra pro por pelo pela com sem sobre entre até"),
        BeforeIsVerb = Set("ele ela você não já também quem tudo isso isto aquilo ninguém alguém onde gente cê aí só sempre nunca"),
        BeforeGive = Set("não me te lhe se"),
        BeforeCountry = Set("o um no do ao pelo este esse neste nesse deste desse nosso meu seu outro"),
        NounMarkers = Set("uma na da essa esta nossa minha sua boa"),
        // Também são pronomes, e aí o que vem depois é um verbo
        Pronouns = Set("o a os as nos"),
        Tens = Set("mil cento vinte trinta quarenta cinquenta sessenta setenta oitenta noventa"),
        CompoundStarts = Set("porta quebra guarda conta"),
        TimeWords = Set("vez vezes dia dias noite noites hora horas ano anos semana semanas"), // "mais uma vez preocupado"
        Intensifiers = Set("muito bem mais tão meio super"),
        SingularLinks = Set("é era foi está estava ficou fica tá parece"),
        PluralLinks = Set("são eram foram estão estavam ficaram ficam tão parecem"),
        Impersonal = Set("necessário preciso proibido permitido possível certo claro bom prestes junto"),
        PluralMarkers = Set("os uns dos aos pelos meus teus seus nossos estes esses aqueles destes desses nestes nesses alguns umas das pelas minhas tuas suas nossas estas essas aquelas destas dessas nestas nessas algumas dois duas três quatro cinco");
}
