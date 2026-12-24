namespace Corretor.Core;

/// <summary>
/// As correções que você escolheu: "asm mas 3" quer dizer que três vezes "asm" virou "mas".
/// Guarda só esses pares, nunca frases. É um .txt: dá para ler, editar ou apagar.
/// </summary>
public sealed class LearnedCorrections
{
    private readonly string? _path;
    private readonly Dictionary<string, Dictionary<string, int>> _choices = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">Null para não gravar nada (testes).</param>
    public LearnedCorrections(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        foreach (string line in File.ReadLines(path))
            if (line.Split('\t') is [var wrong, var right, var count] && int.TryParse(count, out int n))
                Of(wrong)[right] = n;
    }

    public int Count(string wrong, string right) =>
        _choices.TryGetValue(wrong, out var rights) ? rights.GetValueOrDefault(right.ToLowerInvariant()) : 0;

    public IEnumerable<string> For(string wrong) => _choices.TryGetValue(wrong, out var rights) ? rights.Keys : [];

    public void Add(string wrong, string right)
    {
        var rights = Of(wrong.ToLowerInvariant());
        right = right.ToLowerInvariant();
        rights[right] = rights.GetValueOrDefault(right) + 1;
        if (_path is null) return;
        try
        {
            File.WriteAllLines(_path, _choices.SelectMany(c => c.Value.Select(r => $"{c.Key}\t{r.Key}\t{r.Value}")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Continua valendo até fechar o programa; grava na próxima escolha
        }
    }

    private Dictionary<string, int> Of(string wrong)
    {
        if (!_choices.TryGetValue(wrong, out var rights)) _choices[wrong] = rights = [];
        return rights;
    }
}
