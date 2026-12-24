namespace Corretor.Core;

/// <summary>
/// O que as palavras anteriores dizem sobre a próxima: gênero, número e quais costumam vir juntas.
/// </summary>
public sealed class PortugueseContext
{
    /// <summary>Quantas palavras para trás olhamos.</summary>
    public const int Words = 3;

    // Gender: m, f ou - (não varia ou não se sabe). Number: s, p ou -.
    private readonly record struct Form(char Gender, char Number, bool IsAlsoVerb, string Plural);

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
            _forms[p[0]] = new Form(p[1][0], p[2][0], p[3] == "v", p.Length > 4 ? p[4] : "");
        }
        foreach (string line in File.ReadLines(Path.Combine(folder, "pares_pt.txt")))
        {
            string[] p = line.Split(' ');
            _pairs[(p[0], p[1])] = int.Parse(p[2]);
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

    /// <summary>
    /// Erros em palavras que existem, visíveis só pelo contexto: "ele esta", "o pais", "os menino".
    /// Só regras que quase não erram em texto bem escrito (os testes medem isso).
    /// </summary>
    public string? Fix(string word, IReadOnlyList<string> previous)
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

        // "os menino" -> "os meninos"
        if (PluralMarkers.Contains(before) && _forms.TryGetValue(word, out var form)
            && form is { Number: 's', IsAlsoVerb: false, Plural.Length: > 0 }
            && !(previous.Count > 1 && previous[1] is "um" or "uma")
            && _forms.TryGetValue(before, out var marker) && !Differ(marker.Gender, form.Gender))
            return form.Plural;
        return null;
    }

    private static bool Differ(char a, char b) => a != '-' && b != '-' && a != b;

    private static HashSet<string> Set(string words) => [.. words.Split(' ')];

    private static readonly HashSet<string>
        Prepositions = Set("de do da dos das em no na nos nas para pra pro por pelo pela com sem sobre entre até"),
        BeforeIsVerb = Set("ele ela você não já também ainda quem tudo isso isto aquilo ninguém alguém onde gente cê aí aqui só sempre nunca"),
        BeforeGive = Set("não me te lhe se"),
        BeforeCountry = Set("o um no do ao pelo este esse neste nesse deste desse nosso meu seu outro"),
        NounMarkers = Set("uma na da essa esta nossa minha sua boa"),
        PluralMarkers = Set("os uns dos aos pelos meus teus seus nossos estes esses aqueles destes desses nestes nesses alguns umas das pelas minhas tuas suas nossas estas essas aquelas destas dessas nestas nessas algumas dois duas três quatro cinco");
}
