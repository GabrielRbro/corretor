using WeCantSpell.Hunspell;

namespace Corretor.Core;

public enum Language { Portuguese, English }

/// <summary>O que suas recusas já mudaram para uma palavra.</summary>
public enum Resistance { None, OnlySuggest, Ignore }

/// <param name="Suggestions">Da melhor para a pior; pode estar vazia.</param>
/// <param name="IsSure">A primeira é tão mais provável que dá para corrigir sem perguntar.</param>
public sealed record Mistake(IReadOnlyList<string> Suggestions, bool IsSure);

/// <summary>
/// Decide o que está errado e o que sugerir. Os dicionários (Hunspell) dizem se a palavra existe;
/// a ordem das sugestões vem do tipo de erro, de quão comum é cada palavra e do que você já escolheu.
/// </summary>
public sealed class SpellEngine
{
    // Quanto pesa a palavra ser rara. Com 0,08, a diferença entre a mais comum e a mais rara
    // vale quase uma letra errada.
    private const double RarityWeight = 0.08;
    // Para corrigir sozinho: erro pequeno, e a segunda colocada bem atrás
    private const double SureCost = 0.55, SureGap = 0.3, MaxSureRarity = 8, MaxAloneRarity = 9.5;
    private const double Reach = 0.6;        // até onde uma opção ainda merece aparecer junto da primeira
    private const double SplitCost = 0.5;    // faltou o espaço
    // Decidir com a palavra seguinte: quanto pesa um erro perto do sentido da frase, e a vantagem exigida.
    // Em erros simulados, com estes números ele resolve um terço das dúvidas e acerta 96%.
    private const double NextEdit = 11, NextGap = 6;
    private const double SenseWeight = 0.03; // quanto a gramática pesa na ordem das sugestões
    private const double MaxTypoRarity = 7; // umas 6 mil palavras mais comuns
    private const double OtherLanguage = 0.35, Name = 0.4, NotInList = 1.2;

    private readonly WordList _pt, _en;
    private readonly FrequencyList _ptWords, _enWords;
    private readonly PersonalDictionary _personal;
    private readonly LearnedCorrections _learned;
    private readonly TypingHabits _habits;
    private readonly PortugueseContext _context;
    private readonly Grammar _grammar;
    private readonly Rewriter _rewriter;
    private readonly Dictionary<string, string> _knownNames; // valem mesmo que o dicionário aceite em minúsculas

    // Negativo = você está escrevendo em inglês; positivo = português.
    // As palavras antigas vão perdendo peso, então ele acompanha quando você troca.
    private double _languageScore = 1;

    private SpellEngine(WordList pt, WordList en, FrequencyList ptWords, FrequencyList enWords,
        PersonalDictionary personal, LearnedCorrections learned, TypingHabits habits, PortugueseContext context, Grammar grammar, Dictionary<string, string> knownNames)
    {
        (_pt, _en, _ptWords, _enWords, _personal, _learned, _habits, _context, _grammar, _knownNames) =
            (pt, en, ptWords, enWords, personal, learned, habits, context, grammar, knownNames);
        _rewriter = new Rewriter(grammar, WellWritten, Exists);
    }

    public static SpellEngine Load(string folder, PersonalDictionary personal, LearnedCorrections learned, TypingHabits? habits = null)
    {
        var pt = Task.Run(() => WordList.CreateFromFiles(Path.Combine(folder, "pt_BR.dic")));
        var en = Task.Run(() => WordList.CreateFromFiles(Path.Combine(folder, "en_US.dic")));
        var ptWords = Task.Run(() => new FrequencyList(Path.Combine(folder, "frequencia_pt.txt")));
        var enWords = Task.Run(() => new FrequencyList(Path.Combine(folder, "frequencia_en.txt")));
        var context = Task.Run(() => new PortugueseContext(folder));
        var grammar = Task.Run(() => new Grammar(Path.Combine(folder, "gramatica.txt"), ptWords.Result));
        Task.WaitAll(pt, en, ptWords, enWords, context, grammar);
        return new SpellEngine(pt.Result, en.Result, ptWords.Result, enWords.Result, personal, learned, habits ?? new TypingHabits(null), context.Result, grammar.Result,
            File.ReadLines(Path.Combine(folder, "nomes.txt")).ToDictionary(n => n, StringComparer.OrdinalIgnoreCase));
    }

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
            return new(accented, mayAutoCorrect && char.IsLower(word[0]) && (IsCommon(accented[0]) || NameCase(accented[0]) is not null));
        }

        var ranked = Rank(word, previous, out bool onlyByContext);
        string? best = ranked.Count > 0 ? ranked[0].Word : null;

        // Começa com maiúscula e não se parece com nada: deve ser um nome
        bool capitalized = char.IsUpper(word[0]) && !word.All(char.IsUpper);
        double cost = best is null ? double.MaxValue : EditCost.Between(word, best);
        if (capitalized && cost > 0.5) return null;

        return new(ranked.Take(max).Select(r => r.Word).ToList(), mayAutoCorrect && IsSure());

        bool IsSure()
        {
            if (best is null) return false;
            if (_learned.Count(word, best) >= 2 || Classics.ContainsKey(word)) return true;
            // Só faltou acento, e a segunda opção exige trocar letras: "joao" é "joão", por mais comum que "jogo" seja
            bool alone = ranked.Count == 1 || ranked[1].Score - ranked[0].Score >= SureGap
                || cost <= 0.3 && EditCost.Between(word, ranked[1].Word) >= 0.5;
            // "Peña" e "Jose" podem ser nomes: com maiúscula, só quando falta acento em palavra bem comum
            if (capitalized && (cost > 0.3 || !word.All(char.IsAscii))) return false;
            // Quando sobra uma opção só, ela quase sempre é a certa, mesmo com um erro maior, e mais ainda em
            // palavra longa. Palavras curtas não: "ds" pode ser "de" ou "dos". O acento esquecido não conta contra.
            double letters = EditCost.OfLetters(word, best, _habits);
            if (ranked.Count == 1 && !onlyByContext && word.Length >= 4 && letters <= MaxAloneCost(word.Length) && word.All(char.IsLower)
                && (best.Contains(' ')
                    // "porexemplo" sim; "supersecretário" pode ser palavra de verdade
                    ? best.Split(' ').Any(p => p.Length == 1 || _ptWords.Rarity(p) < 4) && best.Split(' ').All(p => p.Length == 1 || _ptWords.Rarity(p) < 6.5)
                    : _ptWords.Rarity(best) < MaxAloneRarity || _enWords.Rarity(best) < MaxAloneRarity
                        || word.Length >= LongWord && (_ptWords.Contains(best) || _enWords.Contains(best)))) return true;
            return alone && (word.Length >= 3 || cost <= 0.15) && cost <= SureCost && !best.Contains(' ') && !best.Contains('-')
                && (IsCommon(best) || cost <= 0.3 && (_ptWords.Contains(best) || _enWords.Contains(best)));
        }
    }

    private const int LongWord = 8;
    private static double MaxAloneCost(int length) => length >= LongWord ? 1.5 : length >= 6 ? 1.25 : 1.1;

    private Mistake? FindAtStart(string word, IReadOnlyList<string> previous, int max)
    {
        // "Qaundo você": vale como "qaundo", e a maiúscula volta no fim
        if (FindMistake(char.ToLowerInvariant(word[0]) + word[1..], previous, max) is not { } mistake) return null;
        // Mas "Kowalczyk ligou" ainda é um nome
        if (mistake.Suggestions.Count == 0 || EditCost.Between(word, mistake.Suggestions[0]) > 0.9) return null;
        // Quem já pôs acento sabe o que escreveu: "Thaís" e "Corrêa" são nomes
        return new(mistake.Suggestions.Select(s => MatchCase(s, word)).ToList(), mistake.IsSure && word.All(char.IsAscii)
            && !mistake.Suggestions[0].Contains(' '));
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
        return Rank(word, previous ?? [], out _).Take(max).Select(r => r.Word).ToList();
    }

    /// <param name="onlyByContext">O contexto descartou uma opção tão parecida com o digitado quanto a primeira: há dúvida, mesmo que só sobre uma.</param>
    private List<(string Word, double Score)> Rank(string word, IReadOnlyList<string> previous, out bool onlyByContext)
    {
        onlyByContext = false;
        string typed = word.ToLowerInvariant();
        // Palavra curta aceita menos erro: com duas trocas, qualquer coisa vira qualquer coisa
        double maxEdit = Math.Clamp(typed.Length * 0.4, 0.9, 2.2);
        var scores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        double ptPenalty = CurrentLanguage == Language.Portuguese ? 0 : OtherLanguage;
        double enPenalty = OtherLanguage - ptPenalty;

        if (UsePortuguese && Classics.TryGetValue(typed, out string? classic)) Offer(classic, 0);
        foreach (var (s, swaps) in SoundAlikes(typed))
            if (Pt(s) && !IsMissingAccent(s)) Offer(s, swaps * 0.2 + RarityCost(_ptWords, s) + ptPenalty);
        if (UsePortuguese) FromList(_ptWords, ptPenalty);
        if (UseEnglish) FromList(_enWords, enPenalty);
        foreach (string own in _personal.Words)
            if (EditCost.Between(typed, own, _habits) is var cost && cost <= Math.Min(maxEdit, 1.2)) Offer(own, cost);

        // Faltou o espaço: "porexemplo", "euacho"
        if (CurrentLanguage == Language.Portuguese && typed.All(char.IsLetter))
            for (int i = 1; i < typed.Length; i++)
                if (Piece(typed[..i]) is { } a && Piece(typed[i..]) is { } b 
                    && (a == "não" || !Pt($"{a}-{b}"))) // o dicionário aceita "não-" com qualquer palavra
                    Offer($"{a} {b}", SplitCost + EditCost.Between(typed, a + b) + RarityWeight * Math.Max(PieceRarity(a), PieceRarity(b)));

        // Nada convincente entre as comuns: pode ser uma palavra rara, então pergunta ao Hunspell
        if (scores.Count == 0 || scores.Values.Min() > 1.4)
        {
            if (UsePortuguese) FromHunspell(_pt, ptPenalty);
            if (UseEnglish) FromHunspell(_en, enPenalty);
        }

        // Entre as parecidas, ganha a que combina com o que veio antes: "as casas bonits" -> "bonitas"
        List<string> close = [];
        if (previous.Count > 0 && CurrentLanguage == Language.Portuguese && scores.Count > 0)
        {
            double limitBefore = scores.Values.Min() + Reach;
            close = scores.Where(s => s.Value <= limitBefore).Select(s => s.Key).ToList();
            foreach (string s in scores.Keys.ToList()) scores[s] += _context.Cost(s, previous);
            List<string> before = [.. previous.Take(PortugueseContext.Words).Reverse()];
            var sense = scores.OrderBy(s => s.Value).Take(12).ToDictionary(s => s.Key,
                s => _grammar.Score([.. before, .. s.Key.ToLowerInvariant().Split(' ')], before.Count));
            double top = sense.Values.DefaultIfEmpty().Max();
            foreach (var (s, score) in sense) scores[s] += SenseWeight * (top - score);
        }

        // O que você já escolheu antes para este erro vem na frente
        foreach (string s in _learned.For(typed))
            if (s != typed) Offer(s, -_learned.Count(typed, s));

        if (scores.Count == 0) return [];

        // Só falta o acento: "suino" é "suíno" antes de ser "sino", e "comocao" é "comoção" antes de "como cão"
        string bare = EditCost.RemoveAccents(typed);
        if (typed == bare && UsePortuguese && scores.Values.Min() is >= 0 and var first)
        {
            string? accented = scores.Keys.Where(s => s.Length == typed.Length && EditCost.RemoveAccents(s.ToLowerInvariant()) == bare
                && (s.Length >= 5 || _ptWords.Rarity(s) < MaxAloneRarity)).MinBy(s => scores[s]);
            // "delacao": a palavra pode ser rara demais para estar entre as mais usadas
            if (accented is null && typed.Length >= 6 && !_en.Check(typed))
                accented = OneAccentAway(typed).SelectMany(s => OneAccentAway(s).Prepend(s)).FirstOrDefault(Pt);
            if (accented is not null) scores[accented] = Math.Min(scores.GetValueOrDefault(accented, first), first - 0.01);
        }

        double limit = Math.Max(scores.Values.Min(), 0) + Reach;
        if (close.Count > 1)
        {
            string top = scores.MinBy(s => s.Value).Key;
            double cost = EditCost.Between(typed, top, _habits);
            onlyByContext = close.Any(s => s != top && scores[s] > limit && EditCost.Between(typed, s, _habits) <= cost + 0.05);
        }
        return scores.Where(s => s.Value <= limit).OrderBy(s => s.Value).Select(s => (MatchCase(s.Key, word), s.Value)).ToList();

        string? Piece(string s) => s.Length > 1 ? (WellWritten(s) is { } w && PieceRarity(w) < (s.Length == 2 ? 6 : 8) ? w : null) : s is "e" or "o" or "a" or "é" ? s : null;
        double PieceRarity(string s) => s.Length == 1 ? 0 : _ptWords.Rarity(s) ?? 99;

        void FromList(FrequencyList list, double penalty)
        {
            string plain = EditCost.RemoveAccents(typed);
            uint letters = EditCost.LettersOf(plain);
            foreach (var entry in list.Entries)
            {
                if (Math.Abs(entry.Plain.Length - plain.Length) > 3 || EditCost.DifferentLetters(entry.Letters, letters) > 4) continue;
                double cost = EditCost.Between(typed, entry.Word, _habits);
                if (cost > maxEdit || (list == _ptWords && IsMissingAccent(entry.Word))) continue;
                Offer(entry.Word, cost + entry.Rarity * RarityWeight + penalty + (entry.IsName ? Name : 0));
            }
        }

        void FromHunspell(WordList list, double penalty)
        {
            foreach (string s in list.Suggest(typed))
            {
                double cost = EditCost.Between(typed, s, _habits);
                // Nomes e siglas que ninguém usa ("Aoí", "ASMR") só atrapalham
                if (cost <= maxEdit && !s.Any(char.IsUpper)) Offer(s, cost + NotInList + penalty);
            }
        }

        void Offer(string s, double score)
        {
            if (s.Equals(typed, StringComparison.OrdinalIgnoreCase)) return;
            if (!scores.TryGetValue(s, out double old) || score < old) scores[s] = score;
        }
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

        List<string> before = [.. previous.Take(PortugueseContext.Words).Reverse()];
        var options = Rank(lower, previous, out _)
            .Select(r => (r.Word, Score: _grammar.Score([.. before, .. r.Word.ToLowerInvariant().Split(' '), .. next.Split(' ')], before.Count)
                - NextEdit * EditCost.Between(lower, r.Word, _habits)))
            .OrderByDescending(r => r.Score).ToList();
        return options.Count > 1 && options[0].Score - options[1].Score >= NextGap && EditCost.OfLetters(lower, options[0].Word, _habits) <= MaxAloneCost(LongWord)
            ? MatchCase(options[0].Word, word) : null;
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
    public Hindsight.Fix? InHindsight(string text, bool closed)
    {
        if (CurrentLanguage != Language.Portuguese) return null;
        return WithResistance(Hindsight.Find(text, closed)
            ?? (closed ? _context.Agree(text, w => NameCase(w) is not null) ?? _rewriter.Confusion(text) : null));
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

    private static double RarityCost(FrequencyList list, string word) =>
        list.Rarity(word) is { } rarity ? rarity * RarityWeight : NotInList;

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
