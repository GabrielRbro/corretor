namespace Corretor.Core;

/// <summary>
/// As correções que você escolheu: "asm mas 3" quer dizer que três vezes "asm" virou "mas".
/// "asm asm 1" quer dizer que você desfez a correção automática e deixou "asm" mesmo.
/// Guarda só esses pares, nunca frases.
/// </summary>
public sealed class LearnedCorrections
{
    public readonly record struct Pair(string Wrong, string Right, int Count);

    private readonly string? _path;
    private readonly Lock _lock = new(); // a janela de configurações e a ortografia usam ao mesmo tempo
    private readonly Dictionary<(string Wrong, string Right), int> _pairs = [];

    /// <param name="path">Null para não gravar nada (testes).</param>
    public LearnedCorrections(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        foreach (string line in File.ReadLines(path))
            if (line.Split('\t') is [var wrong, var right, var count] && int.TryParse(count, out int n))
                _pairs[(wrong, right)] = n;
    }

    public IReadOnlyList<Pair> All
    {
        get { lock (_lock) return _pairs.Select(p => new Pair(p.Key.Wrong, p.Key.Right, p.Value)).OrderBy(p => p.Wrong).ToList(); }
    }

    public int Count(string wrong, string right)
    {
        lock (_lock) return _pairs.GetValueOrDefault(Key(wrong, right));
    }

    public IReadOnlyList<string> For(string wrong)
    {
        wrong = wrong.ToLowerInvariant();
        lock (_lock) return _pairs.Keys.Where(k => k.Wrong == wrong).Select(k => k.Right).ToList();
    }

    public void Add(string wrong, string right)
    {
        lock (_lock)
        {
            _pairs[Key(wrong, right)] = _pairs.GetValueOrDefault(Key(wrong, right)) + 1;
            Save();
        }
    }

    /// <summary>Quantas vezes você já aceitou corrigir esta palavra, para qualquer outra.</summary>
    public int Accepted(string wrong)
    {
        wrong = wrong.ToLowerInvariant();
        lock (_lock) return _pairs.Where(p => p.Key.Wrong == wrong && p.Key.Right != wrong).Sum(p => p.Value);
    }

    public void Decrease(string wrong, string right)
    {
        lock (_lock)
        {
            int count = _pairs.GetValueOrDefault(Key(wrong, right));
            if (count == 0) return;
            if (count == 1) _pairs.Remove(Key(wrong, right));
            else _pairs[Key(wrong, right)] = count - 1;
            Save();
        }
    }

    public void Remove(IEnumerable<Pair> pairs)
    {
        lock (_lock)
        {
            foreach (var p in pairs) _pairs.Remove((p.Wrong, p.Right));
            Save();
        }
    }

    private static (string, string) Key(string wrong, string right) => (wrong.ToLowerInvariant(), right.ToLowerInvariant());

    private void Save()
    {
        if (_path is null) return;
        try
        {
            File.WriteAllLines(_path, _pairs.Select(p => $"{p.Key.Wrong}\t{p.Key.Right}\t{p.Value}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Continua valendo até fechar o programa; grava na próxima mudança
        }
    }
}
