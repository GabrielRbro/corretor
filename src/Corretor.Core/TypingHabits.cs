using System.Globalization;

namespace Corretor.Core;

/// <summary>
/// O seu jeito de errar: que letras costumam sobrar, faltar, sair trocadas ou fora de ordem.
/// Guarda só a contagem de cada troca ("sobra c 5"), nunca palavras nem textos.
/// Erros que você comete muito passam a pesar menos na escolha da correção.
/// </summary>
public sealed class TypingHabits
{
    private const int Letters = 27;
    private const int Resistance = 3;     // menos que isso pode ser coincidência
    private const int Prudence = 40;      // no começo, poucos erros não dizem muito
    private const double FullShare = 0.1; // um erro que é 10% dos seus já ganha o desconto todo
    private const double MaxDiscount = 0.4;
    private const int MaxTotal = 2000;    // daí em diante, os antigos vão perdendo peso

    private readonly string? _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<TypingError, int> _counts = [];
    // Consultado milhares de vezes por palavra: uma tabela pronta por tipo de erro, trocada inteira a cada mudança
    private volatile double[][] _factors = NoHabits();

    /// <param name="path">Null para não gravar nada (testes).</param>
    public TypingHabits(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        foreach (string line in File.ReadLines(path))
            if (line.Split(' ') is [var kind, [var typed], [var wanted], var count]
                && Enum.TryParse(kind, ignoreCase: true, out ErrorKind k) && int.TryParse(count, CultureInfo.InvariantCulture, out int n) && n > 0)
                _counts[new(k, typed, wanted)] = n;
        Recalculate();
    }

    /// <summary>Você quis escrever <paramref name="right"/> e saiu <paramref name="typed"/>.</summary>
    public void Add(string typed, string right)
    {
        if (right.Contains(' ') || right.Contains('-')) return;
        var errors = EditCost.Errors(typed, right);
        if (errors.Count is 0 or > 3) return; // tão diferente que não é erro de dedo
        lock (_lock)
        {
            foreach (var e in errors) _counts[e] = _counts.GetValueOrDefault(e) + 1;
            if (_counts.Values.Sum() > MaxTotal)
                foreach (var (e, n) in _counts.ToList())
                    if (n < 2) _counts.Remove(e);
                    else _counts[e] = n / 2;
            Recalculate();
            Save();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _counts.Clear();
            Recalculate();
            Save();
        }
    }

    /// <summary>Os hábitos que já mudam alguma coisa, do mais frequente para o menos.</summary>
    public IReadOnlyList<(TypingError Error, int Count)> Strongest
    {
        get { lock (_lock) return _counts.Where(c => c.Value >= Resistance).OrderByDescending(c => c.Value).Select(c => (c.Key, c.Value)).ToList(); }
    }

    /// <summary>Por quanto multiplicar o custo deste erro: 1 se não é um hábito seu, até 0,6 se é.</summary>
    internal double Factor(ErrorKind kind, char typed, char wanted) => _factors[(int)kind][Index(typed) * Letters + Index(wanted)];

    private static int Index(char c) => c is >= 'a' and <= 'z' ? c - 'a' : Letters - 1;

    private static double[][] NoHabits() =>
        Enum.GetValues<ErrorKind>().Select(_ => Enumerable.Repeat(1.0, Letters * Letters).ToArray()).ToArray();

    private void Recalculate()
    {
        var factors = NoHabits();
        double total = _counts.Values.Sum() + Prudence;
        foreach (var (e, n) in _counts)
            if (n >= Resistance)
                factors[(int)e.Kind][Index(e.Typed) * Letters + Index(e.Wanted)] = 1 - MaxDiscount * Math.Min(1, n / total / FullShare);
        _factors = factors;
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            File.WriteAllLines(_path, _counts.Select(c => $"{c.Key.Kind} {c.Key.Typed} {c.Key.Wanted} {c.Value}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Continua valendo até fechar o programa; grava na próxima mudança
        }
    }
}

public enum ErrorKind { Extra, Missing, Replaced, Swapped }

/// <summary>Um erro de dedo. Em Extra e Missing, as duas letras são a mesma; em Swapped, estão na ordem em que saíram.</summary>
public readonly record struct TypingError(ErrorKind Kind, char Typed, char Wanted);
