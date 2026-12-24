using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Win32;

namespace Corretor.App;

/// <summary>Configurações em %APPDATA%\Corretor\config.json. A janela muda, as outras threads leem na hora.</summary>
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

    /// <summary>Corrige sozinho quando tem certeza; na dúvida, continua só sugerindo.</summary>
    public bool AutoCorrect { get; set; }

    /// <summary>Depois de uma correção, põe um espaço se você já emendar a próxima palavra.</summary>
    public bool SmartSpace { get; set; } = true;

    /// <summary>Maiúscula automática: depois de ponto, em linha nova e em nomes próprios.</summary>
    public bool CapitalizeSentences { get; set; }
    public bool CapitalizeLines { get; set; }
    public bool CapitalizeNames { get; set; }

    public bool Portuguese { get; set; } = true;
    public bool English { get; set; } = true;

    /// <summary>Procura versões novas no GitHub. Com false, só quando você pedir.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Nomes de processo, sem .exe. Para mudar, troque a lista inteira: outra thread pode estar lendo.</summary>
    public string[] ExcludedApps { get; set; } =
    [
        // Gerenciadores de senha
        "KeePass", "KeePassXC", "1Password", "Bitwarden",
        // Terminais
        "WindowsTerminal", "conhost", "OpenConsole", "cmd", "powershell", "pwsh",
        // IDEs
        "Code", "Cursor", "devenv", "rider64",
    ];

    public static Settings Load()
    {
        Directory.CreateDirectory(Folder);
        var settings = File.Exists(FilePath)
            ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings()
            : new Settings();
        if (!settings.Portuguese && !settings.English) settings.Portuguese = true;
        // Grava de volta para as opções novas aparecerem no arquivo
        settings.Save();
        return settings;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Não consegui salvar as configurações:\n{e.Message}", "Corretor");
        }
    }

    // Abrir junto com o Windows fica no Registro, não no arquivo: é o Windows quem lê

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string MinimizedArgument = "--minimizado";

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Corretor") is string command && command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Corretor", $"\"{Environment.ProcessPath}\" {MinimizedArgument}");
            else key.DeleteValue("Corretor", throwOnMissingValue: false);
        }
    }
}
