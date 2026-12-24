namespace Corretor.Core;

/// <summary>
/// Suas palavras, em um .txt com uma por linha (# para comentário).
/// Pode ser editado à mão com o programa aberto: ele percebe e recarrega.
/// </summary>
public sealed class PersonalDictionary
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private HashSet<string> _words = new(StringComparer.CurrentCultureIgnoreCase);
    private (DateTime Time, long Size) _stamp;

    public PersonalDictionary(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, "# Suas palavras, uma por linha. Maiúsculas e minúsculas não importam.\n");
        }
    }

    public bool Contains(string word)
    {
        lock (_lock)
        {
            ReloadIfChanged();
            return _words.Contains(word);
        }
    }

    /// <summary>A palavra como você a cadastrou, ou null.</summary>
    public string? Find(string word)
    {
        lock (_lock)
        {
            ReloadIfChanged();
            return _words.TryGetValue(word, out string? own) ? own : null;
        }
    }

    public IReadOnlyCollection<string> Words
    {
        get { lock (_lock) { ReloadIfChanged(); return _words.ToArray(); } }
    }

    /// <returns>False se a palavra já existia.</returns>
    public bool Add(string word)
    {
        word = word.Trim();
        if (word.Length == 0 || word.StartsWith('#')) return false;
        lock (_lock)
        {
            ReloadIfChanged();
            if (_words.Contains(word)) return false;

            // Quem edita à mão pode ter deixado o arquivo sem quebra de linha no fim
            string text = File.Exists(_path) ? File.ReadAllText(_path) : "";
            string separator = text.Length > 0 && !text.EndsWith('\n') ? "\n" : "";
            File.AppendAllText(_path, separator + word + "\n");
            ReloadIfChanged();
            return true;
        }
    }

    public void Remove(IReadOnlyCollection<string> words)
    {
        var gone = words.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        lock (_lock)
        {
            // Reescreve linha por linha para manter os comentários
            File.WriteAllLines(_path, File.ReadAllLines(_path).Where(l => !gone.Contains(l.Trim())));
            _stamp = default;
            ReloadIfChanged();
        }
    }

    private void ReloadIfChanged()
    {
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists) return;
            var stamp = (info.LastWriteTimeUtc, info.Length);
            if (stamp == _stamp) return;

            _words = File.ReadLines(_path)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            _stamp = stamp;
        }
        catch (IOException)
        {
            // Um editor pode estar salvando agora: fica com a versão atual e tenta na próxima palavra
        }
    }
}
