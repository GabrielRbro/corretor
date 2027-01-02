using Corretor.Core;

// Gera dicionarios/duvidas.bin, os pesos do Chooser.
//   dotnet run -c Release -- <pasta dicionarios> <frases_treino.txt> <frases_teste.txt>
// Os dois textos vêm de gerar_frases.py. Cada palavra que pertence a uma dúvida é um exemplo, com a resposta já certa.
if (args is not [var folder, var trainPath, var testPath]) { Console.WriteLine("Faltam argumentos"); return; }

const double Rate = 0.1;
const int Passes = 2;
var engine = SpellEngine.Load(folder, new PersonalDictionary(Path.GetTempFileName()), new LearnedCorrections(null));
var chooser = engine.NewChooser(new sbyte[Chooser.Size]);
var weights = new float[Chooser.Size];
var squares = new float[Chooser.Size];

// Cada exemplo entra duas vezes: com a segunda palavra seguinte e sem ela, porque a decisão pode ser tomada antes
var f = new int[Chooser.MaxFeatures];
var examples = new List<(int[] Features, int Forms, int Answer)>();
foreach (string line in File.ReadLines(trainPath))
    foreach (var (d, answer, before, first, second) in Read(line))
        foreach (string n2 in second == Chooser.Unknown ? [second] : new[] { second, Chooser.Unknown })
        {
            int n = chooser.Features(d.Name, d.Forms[0], before, first, n2, f);
            examples.Add((f[..n], d.Forms.Length, answer));
        }
Console.WriteLine($"{examples.Count} exemplos");

var random = new Random(1);
for (int pass = 0; pass < Passes; pass++)
{
    var order = examples.ToArray();
    random.Shuffle(order);
    double loss = 0;
    var p = new double[4];
    foreach (var (features, forms, answer) in order)
    {
        double top = double.MinValue, sum = 0;
        for (int c = 0; c < forms; c++)
        {
            p[c] = 0;
            foreach (int feature in features) p[c] += weights[Chooser.Slot(feature, c)];
            top = Math.Max(top, p[c]);
        }
        for (int c = 0; c < forms; c++) sum += p[c] = Math.Exp(p[c] - top);
        loss -= Math.Log(p[answer] / sum);
        for (int c = 0; c < forms; c++)
        {
            float gradient = (float)(p[c] / sum - (c == answer ? 1 : 0));
            if (Math.Abs(gradient) < 0.002) continue;
            foreach (int feature in features)
            {
                int i = Chooser.Slot(feature, c);
                squares[i] += gradient * gradient;
                weights[i] -= (float)Rate * gradient / MathF.Sqrt(squares[i] + 0.1f);
            }
        }
    }
    Console.WriteLine($"passada {pass + 1}: {loss / order.Length:F4}");
}

var bytes = weights.Select(w => (sbyte)Math.Clamp(MathF.Round(w / Chooser.Scale), -127, 127)).ToArray();
File.WriteAllBytes(Path.Combine(folder, "duvidas.bin"), (byte[])(Array)bytes);

// Quanto acerta sozinho, sem saber o que foi digitado
chooser = engine.NewChooser(bytes);
var results = new Dictionary<string, int[]>();
foreach (string line in File.ReadLines(testPath))
    foreach (var (d, answer, before, first, second) in Read(line))
    {
        if (!results.TryGetValue(d.Name, out var r)) results[d.Name] = r = new int[4];
        r[0]++;
        if (answer == 0) r[3]++;
        if (Best(second) == answer) r[1]++;
        if (Best(Chooser.Unknown) == answer) r[2]++;
        int Best(string n2) { var c = chooser.Chances(d.Name, d.Forms, before, first, n2); return Array.IndexOf(c, c.Max()); }
    }
foreach (var (name, r) in results.OrderByDescending(r => r.Value[0]))
    Console.WriteLine($"{name}: {r[0]} casos, {100.0 * r[1] / r[0]:F1}% com duas palavras à frente, {100.0 * r[2] / r[0]:F1}% com uma ({100.0 * r[3] / r[0]:F0}% são a primeira forma)");

IEnumerable<((string Name, string[] Forms) Doubt, int Answer, IReadOnlyList<string> Before, string First, string Second)> Read(string line)
{
    for (int i = 0; i < line.Length; i++)
    {
        if (!char.IsLetter(line[i]) || i > 0 && !(line[i - 1] is ' ' or '"' or '(' or '“')) continue;
        int end = i;
        while (end < line.Length && char.IsLetter(line[end])) end++;
        if (end < line.Length && line[end] is '-' or '\'') continue;
        string word = line[i..end].ToLowerInvariant();
        if (chooser.DoubtAnsweredBy(word) is { } doubt)
        {
            var (first, second) = Chooser.After(line, end);
            if (first == Chooser.Unknown) first = ".";
            yield return (doubt, Array.IndexOf(doubt.Forms, word), WordExtractor.Previous(line, i, Chooser.Reach, commas: true), first, second);
        }
        i = end;
    }
}
