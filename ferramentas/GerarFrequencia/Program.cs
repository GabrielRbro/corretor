using System.Text;
using WeCantSpell.Hunspell;

// Gera dicionarios/frequencia_*.txt. Só é preciso rodar para atualizar as listas.
//   dotnet run -- <pasta dicionarios> <pt_br_50k.txt> <en_50k.txt> <en_GB.dic>
// As listas de entrada são as do projeto FrequencyWords (legendas de filmes, 2018).
// Elas têm muitos erros de digitação, então só ficam as palavras que um dicionário confirma.
if (args is not [var folder, var ptList, var enList, var enGb]) { Console.WriteLine("Faltam argumentos"); return; }

var pt = WordList.CreateFromFiles(Path.Combine(folder, "pt_BR.dic"));
var en = WordList.CreateFromFiles(Path.Combine(folder, "en_US.dic"));
var gb = WordList.CreateFromFiles(enGb);

Filter(ptList, "frequencia_pt.txt", w => pt.Check(w), w => !en.Check(w.ToLowerInvariant()) && (pt.Check(w) || en.Check(w)));
Filter(enList, "frequencia_en.txt", w => en.Check(w) || gb.Check(w), en.Check);

void Filter(string source, string target, Func<string, bool> valid, Func<string, bool> validName)
{
    var words = File.ReadLines(source).Select(l => l.Split(' ')).Select(p => (Word: p[0], Count: long.Parse(p[1]))).ToList();
    var counts = words.ToDictionary(w => w.Word, w => w.Count);
    var output = new List<string>();
    foreach (var (word, count) in words)
    {
        if (word.Length < 2 || !word.All(c => char.IsLetter(c) || c is '-' or '\'') || !char.IsLetter(word[0])) continue;
        if (valid(word)) { output.Add($"{word} {count}"); continue; }

        // Nomes próprios ficam com maiúscula. "america" não conta se "américa" for mais comum na mesma lista.
        string name = char.ToUpperInvariant(word[0]) + word[1..];
        if (word.Length > 2 && validName(name) && !MoreCommonWithAccent(word, count)) output.Add($"{name} {count}");
    }
    File.WriteAllLines(Path.Combine(folder, target), output, new UTF8Encoding(false));
    Console.WriteLine($"{target}: {output.Count} de {words.Count}");

    bool MoreCommonWithAccent(string word, long count) =>
        word.Select((c, i) => (c, i)).Any(x => "áãâéêíóôõúç".Any(a =>
            a.ToString().Normalize(NormalizationForm.FormD)[0] == x.c
            && counts.TryGetValue(word[..x.i] + a + word[(x.i + 1)..], out long other) && other > count));
}
