using System.Text;
using WeCantSpell.Hunspell;

// Gera dicionarios/frequencia_*.txt. Só é preciso rodar para atualizar as listas.
//   dotnet run -- <pasta dicionarios> <pt_br_50k.txt> <en_50k.txt> <en_GB.dic> <wordfreq_pt.txt> <wordfreq_en.txt>
// As listas de entrada são as do projeto FrequencyWords (legendas de filmes, 2018).
// As do wordfreq (listas_wordfreq.py) completam com o que não aparece em filmes: "capitalização", "repositórios".
// Elas têm muitos erros de digitação, então só ficam as palavras que um dicionário confirma.
if (args is not [var folder, var ptList, var enList, var enGb, var ptMore, var enMore]) { Console.WriteLine("Faltam argumentos"); return; }

var pt = WordList.CreateFromFiles(Path.Combine(folder, "pt_BR.dic"));
var en = WordList.CreateFromFiles(Path.Combine(folder, "en_US.dic"));
var gb = WordList.CreateFromFiles(enGb);

Filter(ptList, ptMore, 100, "frequencia_pt.txt", w => pt.Check(w), w => !en.Check(w.ToLowerInvariant()) && (pt.Check(w) || en.Check(w)));
Filter(enList, enMore, 300, "frequencia_en.txt", w => en.Check(w) || gb.Check(w), en.Check);

void Filter(string source, string more, double minimum, string target, Func<string, bool> valid, Func<string, bool> validName)
{
    var words = File.ReadLines(source).Select(l => l.Split(' ')).Select(p => (Word: p[0], Count: long.Parse(p[1]))).ToList();
    var counts = words.ToDictionary(w => w.Word, w => w.Count);
    var output = new List<(string Word, long Count)>();
    foreach (var (word, count) in words)
    {
        if (word.Length < 2 || !word.All(c => char.IsLetter(c) || c is '-' or '\'') || !char.IsLetter(word[0])) continue;
        if (valid(word)) { output.Add((word, count)); continue; }

        // Nomes próprios ficam com maiúscula. "america" não conta se "américa" for mais comum na mesma lista.
        string name = char.ToUpperInvariant(word[0]) + word[1..];
        if (word.Length > 2 && validName(name) && !MoreCommonWithAccent(word, count)) output.Add((name, count));
    }

    // As que faltam entram com a contagem na mesma escala, e pela metade: filme é mais parecido com conversa
    double scale = words.Sum(w => (double)w.Count) / 1e9 / 2;
    var known = output.Select(o => o.Word).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (string line in File.ReadLines(more))
    {
        if (line.Split(' ') is not [var word, var own, var other] || word.Length < 4 || !word.All(char.IsLetter) || known.Contains(word)) continue;
        double here = double.Parse(own), there = double.Parse(other);
        // Sem dicionário que confirme, só termos usados nos dois idiomas: "multiplayer", "widgets"
        bool term = target.EndsWith("_en.txt") && here >= 1000 && there >= 200 && word.All(char.IsAscii) && !validName(char.ToUpperInvariant(word[0]) + word[1..]);
        if (here >= minimum && valid(word) || term) output.Add((word, Math.Max(1, (long)(here * scale))));
    }
    output = output.OrderByDescending(o => o.Count).ToList();
    File.WriteAllLines(Path.Combine(folder, target), output.Select(o => $"{o.Word} {o.Count}"), new UTF8Encoding(false));
    Console.WriteLine($"{target}: {output.Count} de {words.Count}");

    bool MoreCommonWithAccent(string word, long count) =>
        word.Select((c, i) => (c, i)).Any(x => "áãâéêíóôõúç".Any(a =>
            a.ToString().Normalize(NormalizationForm.FormD)[0] == x.c
            && counts.TryGetValue(word[..x.i] + a + word[(x.i + 1)..], out long other) && other > count));
}
