using System.Text.Encodings.Web;
using System.Text.Json;

namespace Corretor.Core;

/// <param name="Name">Sem o @ ou a /: "mail".</param>
/// <param name="Text">O que entra no lugar. Pode ter várias linhas.</param>
public sealed record Shortcut(string Name, string Text);

/// <summary>Atalhos de texto: você digita @mail ou /mail e ele escreve o seu e-mail.</summary>
public sealed class Shortcuts
{
    public const string Prefixes = "@/";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _path;
    private readonly Lock _lock = new();
    private readonly SortedDictionary<string, Shortcut> _all = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">Null para não gravar nada (testes).</param>
    public Shortcuts(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            foreach (var s in JsonSerializer.Deserialize<Shortcut[]>(File.ReadAllText(path)) ?? [])
                if (CleanName(s.Name) is { } name && !string.IsNullOrEmpty(s.Text)) _all[name] = s with { Name = name };
        }
        catch (JsonException)
        {
            // Arquivo editado à mão com erro: guarda uma cópia antes que a próxima gravação o substitua
            File.Copy(path, path + ".com-erro", overwrite: true);
        }
    }

    public IReadOnlyList<Shortcut> All
    {
        get { lock (_lock) return _all.Values.ToList(); }
    }

    /// <param name="trigger">Com o prefixo: "/mail".</param>
    public Shortcut? Find(string trigger)
    {
        lock (_lock) return _all.GetValueOrDefault(trigger[1..]);
    }

    /// <summary>Os que começam assim; o exato vem primeiro.</summary>
    public IReadOnlyList<Shortcut> StartingWith(string trigger)
    {
        string start = trigger[1..];
        lock (_lock) return _all.Values.Where(s => s.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Name.Length).ToList();
    }

    public void Set(string name, string text)
    {
        lock (_lock) { _all[name] = new Shortcut(name, text); Save(); }
    }

    public void Remove(IEnumerable<string> names)
    {
        lock (_lock)
        {
            foreach (string name in names) _all.Remove(name);
            Save();
        }
    }

    /// <summary>Aceita "mail", "@mail" ou "/mail".</summary>
    /// <returns>Null se tem espaço ou algo além de letras, números, hífen e sublinhado.</returns>
    public static string? CleanName(string? name)
    {
        name = name?.Trim().TrimStart('@', '/') ?? "";
        return name.Length > 0 && name.All(IsNameChar) ? name : null;
    }

    public static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';

    private void Save()
    {
        if (_path is not null) File.WriteAllText(_path, JsonSerializer.Serialize(_all.Values, Json));
    }
}
