using System.Text.Encodings.Web;
using System.Text.Json;

namespace Corretor.App;

/// <summary>Configurações em %APPDATA%\Corretor\config.json. </summary>
internal sealed class Settings
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Corretor");
    public static string FilePath { get; } = Path.Combine(Folder, "config.json");
    public static string DictionaryPath { get; } = Path.Combine(Folder, "dicionario.txt");
    public static string LearnedPath { get; } = Path.Combine(Folder, "aprendizado.txt");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Nomes de processo, sem .exe.</summary>
    public string[] ExcludedApps { get; set; } =
    [
        // Gerenciadores de senha
        "KeePass", "KeePassXC", "1Password", "Bitwarden",
        // Terminais
        "WindowsTerminal", "conhost", "OpenConsole", "cmd", "powershell", "pwsh",
        // IDEs
        "Code", "Cursor", "devenv", "rider64",
    ];

    /// <summary>Depois de uma correção, põe um espaço se você já emendar a próxima palavra.</summary>
    public bool SmartSpace { get; set; } = true;

    /// <summary>Procura versões novas no GitHub. Com false, o programa nunca usa a internet.</summary>
    public bool AutoUpdate { get; set; } = true;

    public static Settings Load()
    {
        Directory.CreateDirectory(Folder);
        var settings = File.Exists(FilePath)
            ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings()
            : new Settings();
        // Grava de volta para as opções novas aparecerem no arquivo
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Json));
        return settings;
    }
}
