using System.Runtime.InteropServices;
using System.Text;

namespace Corretor.Core;

/// <summary>
/// Que palavras costumam vir depois de quais, contadas em frases de conversa e em texto escrito.
/// Responde por uma ou duas palavras anteriores; o que nunca foi visto fica para a <see cref="Grammar"/>.
/// O formato do arquivo está em ferramentas/gerar_frases.py.
/// </summary>
internal sealed class PhraseModel
{
    public const int None = -1;

    private readonly Dictionary<string, int> _ids;
    private readonly float[] _rest, _pairChance, _pairRest, _trioChance;
    private readonly ulong[] _pairs, _trios;

    public PhraseModel(string path)
    {
        using var file = File.OpenRead(path);
        var sizes = Read<int>(4);
        string[] words = Encoding.UTF8.GetString(Read<byte>(sizes[3])).Split('\n');
        _ids = new Dictionary<string, int>(words.Length);
        for (int i = 0; i < words.Length; i++) _ids[words[i]] = i;
        _rest = Read<float>(sizes[0]);
        _pairs = Read<ulong>(sizes[1]);
        _pairChance = Read<float>(sizes[1]);
        _pairRest = Read<float>(sizes[1]);
        _trios = Read<ulong>(sizes[2]);
        _trioChance = Read<float>(sizes[2]);

        T[] Read<T>(int count) where T : unmanaged
        {
            var items = new T[count];
            file.ReadExactly(MemoryMarshal.AsBytes(items.AsSpan()));
            return items;
        }
    }

    public int Start => _ids["^"];

    /// <summary>Um nome próprio qualquer.</summary>
    public int AnyName => _ids["@"];

    /// <param name="isName">Nomes próprios desconhecidos contam como um nome qualquer.</param>
    public int IdOf(string word, Func<string, bool> isName) =>
        char.IsDigit(word[0]) ? _ids["#"]
        : _ids.TryGetValue(word, out int id) ? id
        : isName(word) ? AnyName : None;

    /// <summary>A chance de <paramref name="word"/> depois de duas palavras.</summary>
    /// <param name="alone">A chance dela sem saber que palavras vieram antes.</param>
    public double Chance(int first, int second, int word, double alone)
    {
        if (second == None) return alone;
        double chance = _rest[second] * alone;
        if (word != None && Find(_pairs, (ulong)second << 20 | (uint)word) is >= 0 and var p) chance += _pairChance[p];

        if (first == None || Find(_pairs, (ulong)first << 20 | (uint)second) is not (>= 0 and var context)) return chance;
        chance *= _pairRest[context];
        if (word != None && Find(_trios, (ulong)first << 40 | (ulong)second << 20 | (uint)word) is >= 0 and var t) chance += _trioChance[t];
        return chance;
    }

    private static int Find(ulong[] keys, ulong key) => Array.BinarySearch(keys, key);
}
