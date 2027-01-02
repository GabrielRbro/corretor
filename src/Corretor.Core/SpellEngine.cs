using WeCantSpell.Hunspell;

namespace Corretor.Core;

public enum Language { Portuguese, English }

/// <summary>O que suas recusas já mudaram para uma palavra.</summary>
public enum Resistance { None, OnlySuggest, Ignore }

/// <param name="Suggestions">Da melhor para a pior; pode estar vazia.</param>
/// <param name="IsSure">A primeira é tão mais provável que dá para corrigir sem perguntar.</param>
/// <param name="Chance">A chance de a primeira estar certa, de 0 a 1, quando foi preciso calcular.</param>
public sealed record Mistake(IReadOnlyList<string> Suggestions, bool IsSure, double Chance = 0);

/// <summary>
/// Decide o que está errado e o que sugerir. Os dicionários (Hunspell) dizem se a palavra existe;
/// a ordem das sugestões vem do tipo de erro, de quão comum é cada palavra e do que você já escolheu.
/// </summary>
public sealed class SpellEngine
{
    // A conta é em logaritmos: uma letra errada inteira pesa como uma palavra e^EditWeight vezes mais rara.
    // Números calibrados com erros simulados em 4 mil frases que o modelo nunca viu, e com erros reais.
    private const double EditWeight = 11, OtherLanguage = 4, Name = 8, NotInList = 2;
    private const double AccentOnly = 6;     // a favor: só faltou o acento
    private const double Foreign = 23, ForeignLetter = 0.5; // quão raro é você usar uma palavra que não conhecemos
    private const double SecondError = 3;    // contra: dois erros na mesma palavra são bem mais raros que um
    private const double TypedRight = 4, Agreement = 2;     // a favor de uma palavra que existe: quase sempre é ela mesma
    // A certeza para mexer sem perguntar.
    private const double Confidence = 0.92, LaterConfidence = 0.9, DoubtConfidence = 0.9, DoubtToSuggest = 0.75;
    private const double RarityWeight = 0.08; // só em LikelyTypo
    private const double SplitCost = 0.5;    // faltou o espaço
    private const double SoundSwap = 0.2;    // "excessão"
    private const double RareMatters = -18;
    private const int MaxWeighed = 12;       // só as melhores passam pela gramática
    private const double Reach = 8;          // até onde uma opção ainda merece aparecer junto da primeira
    private const double MaxSureRarity = 8, MaxAloneRarity = 9.5;
    private const double MaxTypoRarity = 7; // umas 6 mil palavras mais comuns

    private readonly WordList _pt, _en;
    private readonly FrequencyList _ptWords, _enWords;
    private readonly PersonalDictionary _personal;
    private readonly LearnedCorrections _learned;
    private readonly TypingHabits _habits;
    private readonly PortugueseContext _context;
    private readonly Grammar _grammar;
    private readonly Rewriter _rewriter;
    private readonly Chooser _chooser;
    private readonly Dictionary<string, string> _knownNames; // valem mesmo que o dicionário aceite em minúsculas

    // Negativo = você está escrevendo em inglês; positivo = português.
    // As palavras antigas vão perdendo peso, então ele acompanha quando você troca.
    private double _languageScore = 1;

    private SpellEngine(WordList pt, WordList en, FrequencyList ptWords, FrequencyList enWords,
        PersonalDictionary personal, LearnedCorrections learned, TypingHabits habits, PortugueseContext context, Grammar grammar, sbyte[] choices, Dictionary<string, string> knownNames)
    {
        (_pt, _en, _ptWords, _enWords, _personal, _learned, _habits, _context, _grammar, _knownNames) =
            (pt, en, ptWords, enWords, personal, learned, habits, context, grammar, knownNames);
        _rewriter = new Rewriter(grammar, WellWritten, Exists);
        _chooser = NewChooser(choices);
    }

    public static SpellEngine Load(string folder, PersonalDictionary personal, LearnedCorrections learned, TypingHabits? habits = null)
    {
        var pt = Task.Run(() => WordList.CreateFromFiles(Path.Combine(folder, "pt_BR.dic")));
        var en = Task.Run(() => WordList.CreateFromFiles(Path.Combine(folder, "en_US.dic")));
        var ptWords = Task.Run(() => new FrequencyList(Path.Combine(folder, "frequencia_pt.txt")));
        var enWords = Task.Run(() => new FrequencyList(Path.Combine(folder, "frequencia_en.txt")));
        var context = Task.Run(() => new PortugueseContext(folder));
        var grammar = Task.Run(() => new Grammar(folder, ptWords.Result));
        Task.WaitAll(pt, en, ptWords, enWords, context, grammar);
        return new SpellEngine(pt.Result, en.Result, ptWords.Result, enWords.Result, personal, learned, habits ?? new TypingHabits(null), context.Result, grammar.Result, ReadChoices(Path.Combine(folder, "duvidas.bin")),
            File.ReadLines(Path.Combine(folder, "nomes.txt")).ToDictionary(n => n, StringComparer.OrdinalIgnoreCase));
    }

    // Ao treinar do zero, o arquivo ainda não existe
    private static sbyte[] ReadChoices(string path) => File.Exists(path) ? (sbyte[])(Array)File.ReadAllBytes(path) : new sbyte[Chooser.Size];

    public Chooser NewChooser(sbyte[] weights) => new(weights, _grammar.TagOf, _grammar.IsFiniteVerb, _ptWords.IsName,
        w => _ptWords.Rarity(w) < MaxAloneRarity && _ptWords.Contains(w) && (w.EndsWith("ou") || w[^1] == 'r' && _pt.Check(w[..^1] + "ndo")));

    /// <summary>Idiomas ligados. Pelo menos um precisa estar.</summary>
    public volatile bool UsePortuguese = true, UseEnglish = true;

    private bool Pt(string word) => UsePortuguese && _pt.Check(word);
    private bool En(string word) => UseEnglish && _en.Check(word);

    public Language CurrentLanguage =>
        !UseEnglish ? Language.Portuguese
        : !UsePortuguese ? Language.English
        : _languageScore >= 0 ? Language.Portuguese : Language.English;

    /// <param name="previous">Até 3 palavras anteriores, da mais próxima para a mais distante.</param>
    /// <param name="startsSentence">
    /// Em começo de frase a maiúscula não diz nada; no meio, sugere que a palavra é um nome.
    /// </param>
    /// <returns>Null se está tudo certo.</returns>
    public Mistake? FindMistake(string word, IReadOnlyList<string>? previous = null, int max = 3, bool startsSentence = false)
    {
        previous ??= [];
        if (startsSentence && char.IsUpper(word[0]) && word.Skip(1).All(c => !char.IsUpper(c)))
            return FindAtStart(word, previous, max);
        if (_personal.Contains(word)) return null;

        var resistance = ResistanceOf(word);
        if (resistance == Resistance.Ignore) return null;
        bool mayAutoCorrect = resistance == Resistance.None;

        if (HasStrayCapital(word)) return FixCapitals(word) is { } right ? new([right], mayAutoCorrect && word.Length >= 3 && IsCommon(right.ToLowerInvariant())) : null;

        if (Check(word))
        {
            NoteAccents(word, word);
            string? better = LikelyTypo(word);
            if (better is not null) return new([MatchCase(better, word)], false);
            return CurrentLanguage == Language.Portuguese && _context.Fix(word.ToLowerInvariant(), previous) is { } fix
                ? new([MatchCase(fix.Right, word)], fix.IsSure && mayAutoCorrect)
                : null;
        }

        // Existe, mas falta o acento ("ta", "ate")
        if (Pt(word) || En(word))
        {
            var accented = Suggest(word);
            NoteAccents(word, accented[0]);
            return new(accented, mayAutoCorrect && char.IsLower(word[0]) && (IsCommon(accented[0]) || NameCase(accented[0]) is not null));
        }

        var options = Weigh(word, previous);
        string? best = options.Count > 0 ? options[0].Word : null;
        if (best is not null && options[0].Cost < 0.5 && EditCost.OfLetters(word, best) == 0) NoteAccents(word, best);

        // Começa com maiúscula e não se parece com nada: deve ser um nome
        bool capitalized = char.IsUpper(word[0]) && !word.All(char.IsUpper);
        if (capitalized && (best is null || options[0].Cost > 0.5)) return null;

        return new(options.Take(max).Select(r => r.Word).ToList(), mayAutoCorrect && best is not null && IsSure(word, options[0], capitalized, Confidence),
            best is null ? 0 : options[0].Chance);
    }

    /// <param name="Cost">O tamanho do erro, de 0 a uns 2.</param>
    /// <param name="Chance">De 0 a 1, contando a chance de a palavra estar certa e nós não a conhecermos.</param>
    private readonly record struct Option(string Word, double Cost, double Score, double Chance);

    private bool IsSure(string word, Option best, bool capitalized, double confidence)
    {
        if (_learned.Count(word, best.Word) >= 2 || Classics.ContainsKey(word)) return true;
        // "Peña" e "Jose" podem ser nomes: com maiúscula, só quando falta acento em palavra bem comum
        if (capitalized && (best.Cost > 0.3 || !word.All(char.IsAscii))) return false;
        // Compostos e siglas: palpite demais para mexer sem perguntar
        if (best.Word.Contains('-') || word.Length < 2 || word.Skip(1).Any(char.IsUpper)) return false;
        // Um nome parecido não serve para adivinhar: "adonis" não é "addons"
        if (char.IsLower(word[0]) && char.IsUpper(best.Word[0]) && best.Cost > 0.3) return false;
        if (IsDerived(word)) return false;
        return best.Chance >= confidence;
    }

    // "problemão", "joguinho", "rapidão": palavras que todo mundo inventa na hora
    private static readonly string[] Suffixes = ["zinho", "zinha", "zinhos", "zinhas", "zão", "inho", "inha", "inhos", "inhas", "ão", "ões", "aço", "íssimo", "íssima", "mente"];

    private bool IsDerived(string word)
    {
        foreach (string suffix in Suffixes)
            if (word.Length >= suffix.Length + 3 && word.EndsWith(suffix, StringComparison.Ordinal))
            {
                string stem = word[..^suffix.Length];
                foreach (string end in (string[])["", "a", "o", "e"])
                    if (_ptWords.Rarity(stem + end) < MaxAloneRarity) return true;
            }
        return false;
    }

    // Palavras certas que até quem escreve bem troca. Confundir estas custa menos que errar uma letra.
    private const double Confusion = 0.05;

    // Quem escreve "nao" e "voce" também escreve "e" querendo dizer "é". 0 = põe todos os acentos, 1 = nenhum.
    private double _dropsAccents = 0.5;

    private void NoteAccents(string typed, string right)
    {
        bool forgot = typed.All(char.IsAscii) && !right.All(char.IsAscii), put = !typed.All(char.IsAscii);
        if (forgot || put) _dropsAccents = _dropsAccents * 0.85 + (forgot ? 0.15 : 0);
    }

    private const double SilentR = 0.1, ForgotAccent = 2.5;
    private static readonly string[][] Confused =
        [["vez", "ves"], ["mudo", "mundo"], ["secretaria", "secretária"], ["sabia", "sábia"], ["historia", "história"], ["numero", "número"]];

    // O modelo aprendeu com textos sem gírias. Para ele, "tu" e "vc" são "você": o que vem em volta é igual.
    private static readonly Dictionary<string, string> Chat = new()
    {
        ["tu"] = "você", ["vc"] = "você", ["cê"] = "você", ["vcs"] = "vocês", ["pra"] = "para", ["pras"] = "para", ["tá"] = "está", ["tô"] = "estou", ["tava"] = "estava",
        ["tbm"] = "também", ["tb"] = "também", ["pq"] = "porque", ["q"] = "que", ["hj"] = "hoje", ["n"] = "não", ["ñ"] = "não", ["nao"] = "não", ["mto"] = "muito", ["mt"] = "muito",
        ["cmg"] = "comigo", ["ctg"] = "contigo", ["dps"] = "depois", ["né"] = "não", ["ja"] = "já", ["voce"] = "você", ["tambem"] = "também", ["so"] = "só", ["ate"] = "até",
    };

    private static string Formal(string word) => Chat.GetValueOrDefault(word, word);

    private static IEnumerable<string> ConfusedWith(string word) => Confused.Where(g => g.Contains(word)).SelectMany(g => g).Where(w => w != word);

    // Jeito de falar, não erro: "pra" não vira "para"
    private static readonly HashSet<string> Spoken = new(StringComparer.OrdinalIgnoreCase)
        { "pra", "pro", "pras", "pros", "tá", "tô", "tão", "tava", "tavam", "cê", "né", "num", "numa", "dum", "duma" };

    /// <summary>
    /// A palavra existe, mas outra quase igual faz muito mais sentido ali: "eu goto muito", "quero mas café",
    /// "ele esta aqui". A palavra seguinte é que dá a certeza.
    /// </summary>
    /// <param name="text">O que foi digitado, terminando na palavra seguinte à duvidosa.</param>
    private Hindsight.Fix? Doubt(string text)
    {
        int next = text.Length;
        while (next > 0 && char.IsLetter(text[next - 1])) next--;
        if (next == text.Length || next < 2 || text[next - 1] != ' ') return null;
        int start = next - 1;
        while (start > 0 && char.IsLetter(text[start - 1])) start--;
        if (start == next - 1 || start > 0 && !char.IsWhiteSpace(text[start - 1])
            || start > 1 && text[start - 2] == '-') return null; // "colocá - la"

        string typed = text[start..(next - 1)], word = typed.ToLowerInvariant(), after = text[next..].ToLowerInvariant();
        if (typed.Skip(1).Any(char.IsUpper) || char.IsUpper(typed[0]) && SentenceStart.At(text, start) == StartKind.None) return null;
        if (_chooser.FormsOf(word) is { Name: not ['+', ..] } || Spoken.Contains(word) || IsInformal(word) || _personal.Contains(word) || !_pt.Check(word) || NameCase(word) is not null || !Exists(after)) return null;
        var before = WordExtractor.Previous(text, start, PortugueseContext.Words, commas: true);
        return Weigh(word, before, after, exists: true) is [var best, ..]
            && best.Chance >= DoubtToSuggest && !Spoken.Contains(best.Word)
            ? new Hindsight.Fix(start, typed, [MatchCase(best.Word, typed)], best.Chance >= DoubtConfidence, $"{word} {after}") : null;
    }

    // Quanto a outra forma precisa fazer mais sentido para trocar sem perguntar (em logaritmo), medido para
    // estragar no máximo umas 3 em cada mil palavras certas
    private const double EnoughReason = 3.2, FromPhrases = 0.4, JustAsk = 1.3;
    private const double Wait = 1.5;         // a mais: falta ver a segunda palavra, e ela já vem
    private const double WroteAccent = 2.5;  // a mais: ninguém põe acento sem querer
    private const double OpensSentence = 1.5; // a mais: sem nada antes, sabemos menos
    private static readonly HashSet<string> Pointers = ["isso", "isto", "aquilo", "este", "esse", "aquele", "esta", "essa", "aquela"];
    private static double Extra(string name) => name switch { "mas" => 2.5, "esta" => 0.5, _ => 0 }; // "bonito mas caro" e "esta casa"
    private const double ForgetsAccents = 3;  // a menos, para quem nunca acentua; a mais, para quem sempre acentua

    /// <summary>
    /// "ele e muito bom", "pode manda a lista", "ela fico brava": a frase dos dois lados diz qual forma cabe.
    /// Olha de novo a cada palavra que chega, porque a segunda seguinte também ajuda.
    /// </summary>
    /// <param name="text">O que foi digitado, com o sinal ou espaço que acabou de fechar a palavra.</param>
    private Hindsight.Fix? Choose(string text, bool certain)
    {
        int end = text.Length;
        for (int words = 0; words < 3; words++)
        {
            while (end > 0 && !char.IsLetterOrDigit(text[end - 1]))
                if ("\n.!?;:".Contains(text[--end]) && end < text.Length - 1) return null; // outra frase
            int start = end;
            while (start > 0 && char.IsLetter(text[start - 1])) start--;
            if (start < end && Choose(text, start, end, certain) is { } fix) return fix;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            end = start;
        }
        return null;
    }

    private bool IsParallel(IReadOnlyList<string> before, string first, string second)
    {
        if (before.Count == 0 || before[0] is "isso" or "isto" or "aquilo" or "quem" or "qual" or "quais" or "que") return false;
        string left = _grammar.KindOf(before[0]), right = _grammar.KindOf(first);
        if (left == right && left is ("NOUN" or "PRON" or "ADJ" or "VERB")) return true;
        return before.Count > 1 && right == "DET" && _grammar.KindOf(before[1]) == "DET" && left == "NOUN"
            && (second == Chooser.Unknown || _grammar.KindOf(second) == "NOUN");
    }

    private Hindsight.Fix? Choose(string text, int start, int end, bool certain)
    {
        if (start > 0 && !(char.IsWhiteSpace(text[start - 1]) || "\"(“".Contains(text[start - 1])) || start > 1 && text[start - 2] == '-') return null;
        if (end < text.Length && !(char.IsWhiteSpace(text[end]) || ".,!?;:)\"”".Contains(text[end]))) return null;
        string typed = text[start..end], word = typed.ToLowerInvariant();
        if (_chooser.FormsOf(word) is not var (name, forms) || Spoken.Contains(word) || _personal.Contains(word)
            || typed.Skip(1).Any(char.IsUpper) || char.IsUpper(typed[0]) && SentenceStart.At(text, start) == StartKind.None) return null;

        var (first, second) = Chooser.After(text, end);
        if (first == Chooser.Unknown || char.IsLetter(first[0]) && !Exists(first)) return null;
        if (second != Chooser.Unknown && char.IsLetter(second[0]) && !Exists(second)) second = Chooser.Unknown;
        if (first == "$") first = ".";
        IReadOnlyList<string> before = WordExtractor.Previous(text, start, Chooser.Reach, commas: true);

        before = before.Select(Formal).ToList();
        (first, second) = (Formal(first), Formal(second));
        // "isso e aquilo", "este e esse"
        if (word == "e" && before.Count > 0 && Pointers.Contains(before[0]) && Pointers.Contains(first)) return null;

        // "bonito mas caro"
        if (word == "mas" && before.Count > 0 && _grammar.KindOf(before[0]) == "ADJ" && _grammar.KindOf(first) == "ADJ") return null;

        double[] chances = _chooser.Chances(name, forms, before, first, second);
        var context = _grammar.After(before.Take(PortugueseContext.Words).Reverse());
        string[] following = second is Chooser.Unknown or "$" ? [first] : [first, second];
        double Sense(int i) => Math.Log(chances[i] + 1e-9) + FromPhrases * _grammar.Continue(context, [forms[i], .. following]);

        int now = Array.IndexOf(forms, word);
        int best = Enumerable.Range(0, forms.Length).MaxBy(Sense);
        if (best == now) return null;
        double reason = Sense(best) - Sense(now) - EnoughReason - Extra(name) - (before.Count == 0 ? OpensSentence : 0) - (second == Chooser.Unknown ? Wait : 0) - (certain ? 1.5 : 0);
        if (!word.All(char.IsAscii)) reason -= WroteAccent;
        else if (EditCost.RemoveAccents(forms[best]) == word) reason += ForgetsAccents * (_dropsAccents - 0.5);
        // "vai e volta": depois de "e", o verbo acompanha o anterior
        if (name[0] == '+' && before.Count > 0 && before[0] is ("e" or "ou" or ",")) reason -= 3;
        // "chega de briga": também é substantivo
        if (name == "+r" && _grammar.KindOf(word) == "NOUN") reason -= 1.5;
        // "a casa e o carro", "ele e ela": dos dois lados a mesma coisa. Pode ser "é", mas só você sabe.
        if (word == "e" && forms[best] == "é" && IsParallel(before, first, second)) reason = Math.Min(reason, -0.1);
        return reason < -JustAsk ? null
            : new Hindsight.Fix(start, typed, [MatchCase(forms[best], typed)], reason >= 0, $"{word} {first}");
    }

    private Mistake? FindAtStart(string word, IReadOnlyList<string> previous, int max)
    {
        // "Qaundo você": vale como "qaundo", e a maiúscula volta no fim
        if (FindMistake(char.ToLowerInvariant(word[0]) + word[1..], previous, max) is not { } mistake) return null;
        // Mas "Kowalczyk ligou" ainda é um nome
        if (mistake.Suggestions.Count == 0 || EditCost.Between(word, mistake.Suggestions[0]) > 0.9) return null;
        // Quem já pôs acento sabe o que escreveu: "Thaís" e "Corrêa" são nomes
        return new(mistake.Suggestions.Select(s => MatchCase(s, word)).ToList(), mistake.IsSure && word.All(char.IsAscii) && EditCost.Between(word, mistake.Suggestions[0]) <= 0.5
            && !mistake.Suggestions[0].Contains(' '), mistake.Chance);
    }

    // Marcas com maiúscula no meio
    private static readonly Dictionary<string, string> Brands =
        new[] { "WhatsApp", "YouTube", "GitHub", "iPhone", "iPad", "JavaScript", "TypeScript", "LinkedIn", "PowerPoint", "PlayStation", "OpenAI", "ChatGPT", "TikTok", "PayPal" }
            .ToDictionary(b => b, b => b, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Para palavras em minúsculas que são nome próprio: "gabriel" vira "Gabriel". Só nomes que não são
    /// também palavras comuns ("rosa", "vitória" e "ali" ficam como estão).
    /// </summary>
    /// <returns>Null se não é nome, já tem maiúscula ou você desfez essa correção antes.</returns>
    public string? NameCase(string word)
    {
        if (word.Any(char.IsUpper) || ResistanceOf(word) != Resistance.None) return null;

        // Suas palavras valem como você escreveu: "MDA", "Supabase"
        if (_personal.Find(word) is { } own) return own.Any(char.IsUpper) ? own : null;
        if (Brands.TryGetValue(word, out string? brand)) return brand;
        if (_knownNames.TryGetValue(word, out string? name)) return name;
        // Os dois dicionários, mesmo com um idioma desligado: aqui a dúvida pesa contra mexer
        if (word.Length < 3 || word is "los" or "herr" || _pt.Check(word) || _en.Check(word)) return null;
        return _ptWords.NameOf(word) ?? _enWords.NameOf(word);
    }

    /// <summary>
    /// Nomes de mais de uma palavra, que separadas não seriam reconhecidas. "são gabriel" fica de fora
    /// porque "os culpados são gabriel e pedro" também existe.
    /// </summary>
    public static readonly string[] Compounds =
    [
        "São Paulo", "São Francisco", "São Francisco de Paula", "São Chico", "São Luís", "São Leopoldo", "São José dos Campos",
        "Rio de Janeiro", "Rio Grande do Sul", "Rio Grande do Norte", "Porto Alegre", "Porto Velho", "Belo Horizonte", "Caxias do Sul",
        "Novo Hamburgo", "Santa Catarina", "Santa Maria", "Minas Gerais", "Mato Grosso", "Mato Grosso do Sul", "Espírito Santo",
        "Distrito Federal", "Campo Grande", "Foz do Iguaçu", "Nova York", "Nova Iorque", "Nova Zelândia", "Estados Unidos",
        "Reino Unido", "Coreia do Sul", "Coreia do Norte", "África do Sul", "Costa Rica", "Los Angeles", "Buenos Aires",
        "Mercado Livre", "Google Chrome", "Visual Studio",
    ];

    private bool IsCommon(string word) =>
        _ptWords.Rarity(word) < MaxSureRarity && !_ptWords.IsName(word) || _enWords.Rarity(word) < MaxSureRarity && !_enWords.IsName(word);

    /// <summary>
    /// Os dicionários têm palavras que quase ninguém usa, e às vezes um erro de digitação cai
    /// bem em cima de uma delas ("escrivei", "coias"). Se a palavra não aparece nem uma vez entre as
    /// mais usadas e está coladinha em uma muito comum, o mais provável é que seja erro.
    /// </summary>
    private string? LikelyTypo(string word)
    {
        string w = word.ToLowerInvariant();
        if (w.Length < 4 || CurrentLanguage != Language.Portuguese || _personal.Contains(w) || IsInformal(w) || w.Contains('-')
            || _ptWords.Contains(w) || _enWords.Contains(w)) return null;

        string plain = EditCost.RemoveAccents(w);
        uint letters = EditCost.LettersOf(plain);
        FrequencyList.Entry best = default;
        double bestScore = double.MaxValue;
        foreach (var entry in _ptWords.Entries)
        {
            if (entry.Rarity > MaxTypoRarity) break; // a lista vem da mais comum para a mais rara
            if (Math.Abs(entry.Plain.Length - plain.Length) > 1 || EditCost.DifferentLetters(entry.Letters, letters) > 2) continue;
            double cost = EditCost.Between(w, entry.Word);
            if (cost <= 0.5 && cost + entry.Rarity * RarityWeight < bestScore)
                (best, bestScore) = (entry, cost + entry.Rarity * RarityWeight);
        }
        return best.Word;
    }

    // Maiúscula fora do lugar: VocÊ, NÃo, vOCÊ. Maiúscula só no começo ou em tudo é normal.
    private static bool HasStrayCapital(string w) => w.Skip(1).Any(char.IsUpper) && !w.All(c => !char.IsLetter(c) || char.IsUpper(c));

    /// <summary>
    /// "VocÊ" vira "Você". Mas WhatsApp, iPhone, PCs e nomes de código ficam como estão:
    /// só mexe se a palavra em minúsculas for conhecida e escrita assim não for.
    /// </summary>
    private string? FixCapitals(string word)
    {
        string lower = word.ToLowerInvariant();
        if (IsInformal(lower) || Pt(word) || En(word)) return null;
        if (word[^1] == 's' && word[..^1].All(char.IsUpper)) return null; // PCs, TVs
        if (word.Length < 3 || (char.IsLower(word[0]) && word[1..].Count(char.IsUpper) == 1 && char.IsUpper(word[1]))) return null; // iPhone, eBook

        string? right = Pt(lower) || En(lower) ? WithAccent(lower) ?? lower
            : OneAccentAway(lower).Where(Pt).MaxBy(_ptWords.Count);
        string name = char.ToUpperInvariant(lower[0]) + lower[1..];
        return right is not null ? (char.IsUpper(word[0]) ? char.ToUpperInvariant(right[0]) + right[1..] : right)
            : Pt(name) || En(name) ? name
            : null;
    }

    public bool Check(string word)
    {
        if (_personal.Contains(word) || IsInformal(word)) return true;

        bool pt = Pt(word), en = En(word);
        if ((pt || en) && ContextFix(word, pt, en) is not null) return false;

        // Só as palavras exclusivas de um idioma dizem alguma coisa sobre o idioma do texto
        // ("nao" e "voce" também: estão errados, mas são português sem acento)
        if (!pt && !en && OneAccentAway(word.ToLowerInvariant()).Any(Pt)) _languageScore = _languageScore * 0.8 + 1;
        else if (pt != en) _languageScore = _languageScore * 0.8 + (pt ? 1 : -1);
        if (pt || en) return true;

        // Nomes conhecidos em minúsculas (gabriel, whatsapp...) e inglês britânico (colour)
        if (_knownNames.ContainsKey(word)) return true;
        if (word.Length > 2 && (_ptWords.IsName(word) || _enWords.IsName(word) || (UseEnglish && _enWords.Contains(word)))) return true;

        // Compostos fora do dicionário, mas com todas as partes certas
        string[] parts = word.Split('-');
        return parts.Length > 1 && parts.All(p => p.Length > 0 && (_personal.Contains(p) || Pt(p) || En(p)));
    }

    public IReadOnlyList<string> Suggest(string word, IReadOnlyList<string>? previous = null, int max = 3)
    {
        // A palavra existe, só não combina com o texto: a correção é uma só, sem chutes
        bool inPt = Pt(word), inEn = En(word);
        if (inPt || inEn) return ContextFix(word, inPt, inEn) is { } fix ? [fix] : [];
        return Weigh(word, previous ?? []).Take(max).Select(r => r.Word).ToList();
    }

    /// <summary>
    /// As correções possíveis, da mais provável para a menos. Junta três perguntas: quão fácil é errar assim, quanto a
    /// palavra combina com a frase, e se o que você digitou não seria uma palavra certa que não conhecemos.
    /// </summary>
    /// <param name="next">A palavra seguinte, quando já se sabe.</param>
    private List<Option> Weigh(string word, IReadOnlyList<string> previous, string? next = null, bool exists = false)
    {
        string typed = word.ToLowerInvariant(), bare = EditCost.RemoveAccents(typed);
        // Palavra curta aceita menos erro: com duas trocas, qualquer coisa vira qualquer coisa
        double maxEdit = exists ? 0.85 : Math.Clamp(typed.Length * 0.4, 0.9, 2.2);
        bool portuguese = CurrentLanguage == Language.Portuguese;
        // Custo do erro e o que pesa contra, fora a frase
        var found = new Dictionary<string, (double Cost, double Against)>(StringComparer.OrdinalIgnoreCase);

        if (UsePortuguese && Classics.TryGetValue(typed, out string? classic)) Offer(classic, 0, 0);
        if (!exists) foreach (var (s, swaps) in SoundAlikes(typed))
            if (Pt(s) && !IsMissingAccent(s)) Offer(s, swaps * SoundSwap, 0);
        if (UsePortuguese) FromList(_ptWords);
        if (exists)
        {
            foreach (string s in ConfusedWith(typed)) Offer(s, Confusion, 0);
        }
        if (UseEnglish && !exists) FromList(_enWords);
        foreach (string own in _personal.Words)
            if (EditCost.Between(typed, own, _habits) is var cost && cost <= Math.Min(maxEdit, 1.2)) Offer(own, cost, 0);
        foreach (string s in _learned.For(typed))
            if (s != typed) Offer(s, EditCost.Between(typed, s, _habits), -6 - 2 * _learned.Count(typed, s));

        // Faltou o espaço: "porexemplo", "euacho"
        if (portuguese && !exists && typed.All(char.IsLetter))
            for (int i = 1; i < typed.Length; i++)
                if (Piece(typed[..i]) is { } a && Piece(typed[i..]) is { } b
                    && (a == "não" || !Pt($"{a}-{b}"))) // o dicionário aceita "não-" com qualquer palavra
                    Offer($"{a} {b}", SplitCost + EditCost.Between(typed, a + b), 0);

        // Palavras raras e flexões que não estão entre as mais usadas: um erro só, conferido no dicionário.
        // São centenas de consultas, então só se nenhuma das usadas convence; senão, as raras não mudariam nada.
        if (UsePortuguese && !exists && typed.Length >= 4 && !found.Any(f => Before(f) > RareMatters))
            foreach (string s in OneEditAway(typed))
                if (!found.ContainsKey(s) && _pt.Check(s) && !HasPronoun(s)) Offer(s, EditCost.Between(typed, s, _habits), NotInList);

        // Só falta o acento ou o hífen: não é coincidência, por mais rara que seja a palavra ("executavel")
        foreach (string s in found.Keys.Where(s => typed == bare && !exists && (typed.Length >= 4 || typed.Length == 3 && _ptWords.Rarity(s) < MaxSureRarity) && EditCost.RemoveAccents(s.ToLowerInvariant()).Replace("-", "") == bare).ToList())
            found[s] = (found[s].Cost, found[s].Against - AccentOnly);

        if (found.Count == 0) return [];

        var context = portuguese ? _grammar.After(previous.Take(PortugueseContext.Words).Reverse().Select(Formal)) : null;
        string[] following = next?.Split(' ').Select(Formal).ToArray() ?? [];
        var weighed = found.Select(f => (Word: f.Key, f.Value.Cost, Score: Before(f)))
            .OrderByDescending(o => o.Score).Take(MaxWeighed)
            .Select(o => (o.Word, o.Cost, Score: InPhrase(o.Word) - EditWeight * o.Cost - found[o.Word].Against - (o.Cost < 0.8 ? 0 : SecondError * Math.Max(0, EditCost.Errors(typed, o.Word).Count - 1))))
            .OrderByDescending(o => o.Score).ToList();

        // Quanto maior a palavra, mais coincidência seria ela estar tão perto de outra sem ser um erro
        double foreign = exists ? _grammar.Continue(context!, [typed, .. following]) + TypedRight : -Foreign - ForeignLetter * typed.Length + Following(typed);
        double top = Math.Max(weighed[0].Score, foreign);
        double all = Math.Exp(foreign - top) + weighed.Sum(o => Math.Exp(o.Score - top));
        return weighed.Where(o => o.Score >= weighed[0].Score - Reach)
            .Select(o => new Option(MatchCase(o.Word, word), o.Cost, o.Score, Math.Exp(o.Score - top) / all)).ToList();

        // A conta sem olhar a frase
        double Before(KeyValuePair<string, (double Cost, double Against)> f) => Math.Log(Alone(f.Key)) - EditWeight * f.Value.Cost - f.Value.Against;

        bool OnlyOther(string s) => portuguese ? !_ptWords.Contains(s) && _enWords.Contains(s) && !_personal.Contains(s) && !_pt.Check(s)
            : !_enWords.Contains(s) && !_personal.Contains(s);

        double Alone(string s)
        {
            double chance = s.Contains(' ') ? s.Split(' ').Aggregate(1.0, (c, p) => c * (_ptWords.Chance(p) + 2e-8)) : (portuguese != OnlyOther(s) ? _ptWords : _enWords).Chance(s) + 2e-8;
            return OnlyOther(s) ? chance * Math.Exp(-OtherLanguage) : chance;
        }

        double InPhrase(string s)
        {
            if (context is null) return Math.Log(Alone(s));
            string lower = s.ToLowerInvariant();
            if (OnlyOther(s)) return Math.Log(Alone(s)) + Following(lower);
            return _grammar.Continue(context, [.. lower.Split(' '), .. following]) - (previous.Count > 0 && !exists ? Agreement * _context.Cost(s, previous) : 0);
        }

        // A parte que é da palavra seguinte, para quem não passa pela gramática
        double Following(string s) => context is null || following.Length == 0 ? 0
            : _grammar.Continue(context, [s, .. following]) - _grammar.Continue(context, [s]);

        string? Piece(string s) => s.Length > 1 ? (WellWritten(s) is { } w && _ptWords.Rarity(w) < (s.Length == 2 ? 6 : 8) ? w : null) : s is "e" or "o" or "a" or "é" ? s : null;

        void FromList(FrequencyList list)
        {
            uint letters = EditCost.LettersOf(bare);
            (int length, int different) = exists ? (1, 2) : (3, 4); // um erro só muda uma ou duas letras
            foreach (var entry in list.Entries)
            {
                if (Math.Abs(entry.Plain.Length - bare.Length) > length || EditCost.DifferentLetters(entry.Letters, letters) > different) continue;
                double cost = EditCost.Between(typed, bare, entry.Lower, entry.Plain, maxEdit, _habits);
                if (cost > maxEdit || (list == _ptWords && IsMissingAccent(entry.Word))) continue;
                // Um nome em qualquer das listas: "slater" é palavra em inglês, mas aqui só pode ser "Slater"
                bool name = entry.IsName || portuguese && list == _enWords && _ptWords.IsName(entry.Word);
                if (name && portuguese && list == _enWords && cost > 0.3) continue; // "horaio" não é "Horatio"
                Offer(entry.Word, cost, name ? cost > 0.3 ? Name : Name / 2 : 0);
            }
        }

        void Offer(string s, double cost, double against)
        {
            if (s.Equals(typed, StringComparison.OrdinalIgnoreCase)) return;
            if (!found.TryGetValue(s, out var old) || EditWeight * cost + against < EditWeight * old.Cost + old.Against) found[s] = (cost, against);
        }
    }

    private const string Letters = "abcdefghijlmnopqrstuvxzçãõáéíóúâêô-";

    // "horai-os", "complete-a": o dicionário aceita pronome em qualquer verbo, mas ninguém quis dizer isso
    private static bool HasPronoun(string word) => word.LastIndexOf('-') is > 0 and var i
        && word[(i + 1)..] is "a" or "o" or "as" or "os" or "la" or "lo" or "las" or "los" or "na" or "no" or "nas" or "nos" or "me" or "te" or "se" or "lhe" or "lhes" or "vos" or "es";

    /// <summary>Tudo que está a uma letra de distância, ou a até dois acentos.</summary>
    private static HashSet<string> OneEditAway(string word)
    {
        var all = new HashSet<string>();
        for (int i = 0; i <= word.Length; i++)
        {
            string left = word[..i], right = word[i..];
            foreach (char c in Letters)
            {
                all.Add(left + c + right);
                if (right.Length > 0) all.Add(left + c + right[1..]);
            }
            if (right.Length > 0) all.Add(left + right[1..]);
            if (right.Length > 1) all.Add(left + right[1] + right[0] + right[2..]);
        }
        foreach (string s in OneAccentAway(word)) all.UnionWith(OneAccentAway(s));
        all.Remove(word);
        return all;
    }

    /// <summary>
    /// Havia mais de uma opção para a palavra, e agora chegou a seguinte: "amanhca" sozinha pode ser "amanhã" ou
    /// "amanheça", mas em "amanhca cedo" dá para saber.
    /// </summary>
    /// <returns>A correção, se agora há certeza; senão, null.</returns>
    public string? Reconsider(string word, IReadOnlyList<string> previous, string next)
    {
        string lower = word.ToLowerInvariant();
        if (CurrentLanguage != Language.Portuguese || word.Skip(1).Any(char.IsUpper) || ResistanceOf(word) != Resistance.None) return null;
        next = next.ToLowerInvariant();
        if (!Exists(next)) // a seguinte também tem erro: usa a correção dela, se for clara
        {
            if (FindMistake(next) is not { IsSure: true } mistake) return null;
            next = mistake.Suggestions[0].ToLowerInvariant();
        }
        if (Exists(lower)) return null;

        return Weigh(lower, previous, next) is [var best, ..] && IsSure(lower, best, capitalized: false, LaterConfidence) ? MatchCase(best.Word, word) : null;
    }

    /// <summary>A correção ficou: conta que tipo de erro de dedo foi.</summary>
    public void Practice(string typed, string right)
    {
        if (!Pt(typed) && !En(typed) && !typed.Contains(' ')) _habits.Add(typed, right);
    }

    /// <summary>Avisa que você trocou uma pela outra, para acertar de primeira na próxima vez.</summary>
    public void Learn(string wrong, string right)
    {
        Keep(wrong);
        // Correções de contexto ("ta" por "tá") não: elas já são a única sugestão
        if (!Pt(wrong) && !En(wrong)) _learned.Add(wrong, right);
        Practice(wrong, right);
    }

    // Desfazer uma vez pode ser engano. Ele só cede depois de várias recusas, e cede em dois passos.
    private const int RefusalsToSuggest = 3, RefusalsToIgnore = 6;

    /// <summary>Quantas recusas ainda faltam para ele parar de corrigir esta palavra sozinho, e quantas para parar de apontá-la.</summary>
    public (int Refused, int ToSuggest, int ToIgnore) RefusalsOf(string word)
    {
        // Quem já aceitou a correção várias vezes provavelmente desfez sem querer: precisa de mais recusas
        int extra = Math.Min(_learned.Accepted(word), 3);
        return (_learned.Count(word, word), RefusalsToSuggest + extra, RefusalsToIgnore + extra);
    }

    /// <summary>Existe em algum lugar, sem opinar sobre o idioma do texto.</summary>
    private bool Exists(string word) => _personal.Contains(word) || IsInformal(word) || Pt(word) || En(word)
        || _knownNames.ContainsKey(word) || _ptWords.IsName(word) || _enWords.IsName(word);

    /// <summary>A palavra, se é comum em português; com o acento, se só faltou ele.</summary>
    private string? WellWritten(string word)
    {
        if (_personal.Contains(word) || IsInformal(word) && Informal.Contains(word)) return word;
        if (WithAccent(word) is { } accented && !accented.Contains(' ')) return accented;
        if (_ptWords.Rarity(word) < 9.5 && !_ptWords.IsName(word)) return word;
        if (Pt(word)) return null;
        string? best = OneAccentAway(word).Where(s => _ptWords.Rarity(s) < 8).MaxBy(_ptWords.Count);
        return best;
    }

    /// <summary>Letra roubada, espaço a mais ou caractere intruso: "pore xemplo", "acham,os".</summary>
    public Hindsight.Fix? FixSpacing(string text) =>
        CurrentLanguage == Language.Portuguese ? WithResistance(_rewriter.Spacing(text)) : null;

    private Hindsight.Fix? WithResistance(Hindsight.Fix? fix)
    {
        if (fix is null) return null;
        var resistance = ResistanceOf(fix.Key);
        return resistance == Resistance.Ignore ? null : fix with { IsSure = fix.IsSure && resistance == Resistance.None };
    }

    /// <summary>Um erro mais atrás, revelado pelo que acabou de ser digitado: "as 12:00", "do jogos".</summary>
    /// <param name="closed">False no meio de uma palavra.</param>
    /// <param name="closer">O que acabou de fechar a última palavra: espaço, vírgula, ponto...</param>
    /// <param name="certain">Não vai dar para desfazer: só com folga.</param>
    public Hindsight.Fix? InHindsight(string text, bool closed, char closer = ' ', bool certain = false)
    {
        if (CurrentLanguage != Language.Portuguese) return null;
        return WithResistance(Hindsight.Find(text, closed)
            ?? (closed ? _context.Agree(text, w => NameCase(w) is not null) ?? Choose(text + closer, certain) ?? Doubt(text) : null));
    }

    public Resistance ResistanceOf(string word)
    {
        var (refused, toSuggest, toIgnore) = RefusalsOf(word);
        return refused >= toIgnore ? Resistance.Ignore : refused >= toSuggest ? Resistance.OnlySuggest : Resistance.None;
    }

    /// <summary>Você desfez a correção automática e deixou a palavra como estava.</summary>
    public void Refuse(string word) => _learned.Add(word, word);

    public void ForgetRefusals(string word) => _learned.Remove(_learned.All.Where(p => p.Wrong == p.Right && p.Wrong == word.ToLowerInvariant()));

    /// <summary>Você deixou a correção passar: desconta uma recusa antiga.</summary>
    public void Keep(string word) => _learned.Decrease(word, word);

    // Abreviações e gírias de conversa, que nenhum dicionário tem
    private static readonly HashSet<string> Informal = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "pc", "tv", "app", "apps", "vc", "vcs", "tbm", "tb", "oq", "pq", "blz", "msg", "msgs", "obg", "pfv", "pfvr",
        "vlw", "flw", "fds", "hj", "qdo", "qd", "qnt", "mto", "mt", "cmg", "ctg", "dps", "dnv", "ngm", "tmj", "slk", "mds",
        "pdc", "sla", "nd", "td", "tdo", "bjs", "abs", "att", "eh", "num", "zap", "whats", "whatsapp", "insta", "pix", "github", "youtube", "javascript", "http", "https", "www",
        "lol", "omg", "btw", "idk", "pls", "plz", "thx",
    };

    private static bool IsInformal(string word)
    {
        if (Informal.Contains(word)) return true;
        string w = word.ToLowerInvariant();

        // Risadas (kkk, rsrs, hahaha, huehue) e letras esticadas (siiim, oiii)
        if (w.All(c => c == 'k') || w.Replace("rs", "") == "" || (w.Length > 3 && w.All(c => "haeu".Contains(c)) && w.Contains('h'))) return true;
        for (int i = 2; i < w.Length; i++)
            // No meio, só vogal: "issso" é erro mesmo
            if (w[i] == w[i - 1] && w[i] == w[i - 2] && (i == w.Length - 1 || "aeiou".Contains(w[i]))) return true;
        return false;
    }

    // Quantas vezes a forma com acento precisa ser mais comum para a sem acento contar como erro.
    // "até" é 324 vezes mais comum que "ate"; já "está" é só 8 vezes mais que "esta", e aí não dá para saber.
    private const double MuchMoreCommon = 15;

    // Abaixo desse limite, mas também quase sempre erro
    private static readonly Dictionary<string, string> MissingAccent = new(StringComparer.OrdinalIgnoreCase)
    {
        ["to"] = "tô", ["ta"] = "tá", ["ai"] = "aí", ["dai"] = "daí", ["duvida"] = "dúvida", ["video"] = "vídeo",
        ["oque"] = "o que",
    };

    // Acima do limite, mas comuns como verbo: "copia isso", "publica lá"
    private static readonly HashSet<string> FineWithoutAccent = new(StringComparer.OrdinalIgnoreCase) { "copia", "publica", "fabrica", "la", "capita" };

    private bool IsMissingAccent(string word) => WithAccent(word) is not null;

    private string? WithAccent(string word)
    {
        if (MissingAccent.TryGetValue(word, out string? known)) return known;
        if (!word.All(char.IsAscii) || FineWithoutAccent.Contains(word)) return null;
        string w = word.ToLowerInvariant();
        double count = Math.Max(_ptWords.Count(w), 1);
        string? best = null;
        foreach (string s in OneAccentAway(w))
            if (_ptWords.Count(s) >= Math.Max(count * MuchMoreCommon, 500) && _ptWords.Count(s) > (best is null ? 0 : _ptWords.Count(best))) best = s;
        return best;
    }

    /// <summary>
    /// Palavras que existem, mas não são o que se quis dizer: em um texto em português,
    /// "so" é "só" (não o "so" do inglês) e "ate" é "até" (não o verbo atar).
    /// Em um texto em inglês, nada disso vale.
    /// </summary>
    private string? ContextFix(string word, bool inPt, bool inEn)
    {
        if (CurrentLanguage != Language.Portuguese) return null;
        if (!inPt && CommonEnglish.Contains(word)) return null;
        return WithAccent(word) is { } accented ? MatchCase(accented, word) : null;
    }

    // Inglês comum demais, ou usado no meio do português, para virar "gó", "codé" ou "mastér"
    private static readonly HashSet<string> CommonEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        "antique", "ape", "artifice", "attache", "auspice", "bare", "basis", "be", "bide", "biter", "blase", "bone", "bore",
        "bozo", "bro", "ca", "came", "canoe", "canon", "care", "carter", "chaos", "ciao", "code", "colon", "compo", "corner",
        "crisis", "cue", "dole", "ester", "expo", "fa", "fiber", "filer", "folder", "go", "goes", "have", "helix", "ho",
        "idea", "index", "labia", "lame", "lore", "manage", "mangoes", "martini", "master", "meas", "medium", "noes",
        "oblique", "ole", "pa", "pace", "pave", "pea", "pier", "piper", "place", "placer", "plaque", "poem", "police",
        "precis", "pure", "recipe", "regimen", "roe", "sacrifice", "sale", "tie", "transponder", "trivia", "verge",
        "vetoes", "vicar", "vigil", "yoga",
    };

    private static IEnumerable<string> OneAccentAway(string word)
    {
        for (int i = 0; i < word.Length; i++)
        {
            string accents = word[i] switch
            {
                'a' => "áãâ", 'e' => "êé", 'i' => "í", 'o' => "óôõ", 'u' => "ú", 'c' => "ç", _ => "",
            };
            foreach (char accent in accents) yield return $"{word[..i]}{accent}{word[(i + 1)..]}";
        }
    }

    // Erros famosos em que letra por letra não ajuda. Pode aumentar à vontade.
    private static readonly Dictionary<string, string> Classics = new(StringComparer.OrdinalIgnoreCase)
    {
        ["concerteza"] = "com certeza", ["derrepente"] = "de repente", ["apartir"] = "a partir",
        ["porisso"] = "por isso", ["denovo"] = "de novo", ["naum"] = "não", ["nois"] = "nós",
    };

    // Trocas de quem escreve pelo som. O Hunspell não acha, por exemplo, "exceção" a partir de "excessao".
    private static readonly (string From, string To)[] Sounds =
    [
        ("ss", "ç"), ("ss", "c"), ("ç", "ss"), ("ç", "s"), ("c", "ss"), ("s", "ç"), ("s", "ss"), ("s", "c"),
        ("s", "z"), ("z", "s"), ("s", "x"), ("x", "s"), ("x", "ch"), ("ch", "x"),
        ("g", "j"), ("j", "g"), ("l", "u"), ("u", "l"), ("n", "m"), ("m", "n"), ("r", "rr"),
        ("ao", "ão"), ("oes", "ões"), ("am", "ão"),
    ];

    /// <summary>As grafias a até duas trocas de distância, com o número de trocas.</summary>
    private static Dictionary<string, int> SoundAlikes(string word)
    {
        var all = new Dictionary<string, int> { [word] = 0 };
        for (int swaps = 1; swaps <= 2; swaps++)
            foreach (string w in all.Where(x => x.Value == swaps - 1).Select(x => x.Key).ToList())
            foreach (var (from, to) in Sounds)
                for (int i = w.IndexOf(from, StringComparison.Ordinal); i >= 0; i = w.IndexOf(from, i + 1, StringComparison.Ordinal))
                    all.TryAdd(string.Concat(w.AsSpan(0, i), to, w.AsSpan(i + from.Length)), swaps);
        all.Remove(word);
        return all;
    }

    private static string MatchCase(string s, string model) =>
        model.Length > 1 && model.All(c => !char.IsLetter(c) || char.IsUpper(c)) ? s.ToUpperInvariant()
        : char.IsUpper(model[0]) ? char.ToUpperInvariant(s[0]) + s[1..]
        : s;
}
