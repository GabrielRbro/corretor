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
    public static string HabitsPath { get; } = Path.Combine(Folder, "habitos.txt");
    public static string DiaryPath { get; } = Path.Combine(Folder, "diario.txt");
    public static string ShortcutsPath { get; } = Path.Combine(Folder, "atalhos.json");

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

    /// <summary>Guarda no PC as correções desfeitas e as palavras reescritas, com poucas palavras em volta.</summary>
    public bool Diary { get; set; }

    /// <summary>Tira espaços e sinais sobrando: "oi , tudo", "sério ?".</summary>
    public bool Punctuation { get; set; } = true;

    /// <summary>Em jogos, não olha nada nem acompanha o mouse.</summary>
    public bool PauseInGames { get; set; } = true;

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

    // Regras por app. Valem as mesmas observações de ExcludedApps.
    public string[] SuggestOnlyApps { get; set; } = ["WINWORD", "EXCEL"];
    public string[] AutoCorrectApps { get; set; } = [];

    /// <summary>Apps de conversa, em que Enter envia a mensagem: a última palavra é corrigida antes.</summary>
    public string[] EnterApps { get; set; } = ["WhatsApp", "WhatsApp.Root", "Telegram", "Discord", "Slack", "ms-teams", "claude"];

    private static bool Has(string[] apps, string app) => apps.Contains(app, StringComparer.OrdinalIgnoreCase);

    public AppMode ModeOf(string app) => Has(ExcludedApps, app) ? AppMode.Ignore
        : Has(SuggestOnlyApps, app) ? AppMode.Suggest
        : Has(AutoCorrectApps, app) ? AppMode.Correct
        : AppMode.Default;

    public bool CorrectsAloneIn(string app) => ModeOf(app) switch
    {
        AppMode.Ignore or AppMode.Suggest => false,
        AppMode.Correct => true,
        _ => AutoCorrect,
    };

    public bool HasEnterRule(string app) => Has(EnterApps, app);

    public bool CorrectsBeforeEnter(string app) => HasEnterRule(app) && CorrectsAloneIn(app);

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> AppsWithRules =>
        ExcludedApps.Concat(SuggestOnlyApps).Concat(AutoCorrectApps).Concat(EnterApps).Distinct(StringComparer.OrdinalIgnoreCase);

    public void SetRule(string app, AppMode mode, bool beforeEnter)
    {
        ExcludedApps = Change(ExcludedApps, mode == AppMode.Ignore);
        SuggestOnlyApps = Change(SuggestOnlyApps, mode == AppMode.Suggest);
        AutoCorrectApps = Change(AutoCorrectApps, mode == AppMode.Correct);
        EnterApps = Change(EnterApps, beforeEnter);

        string[] Change(string[] apps, bool add)
        {
            var others = apps.Where(a => !a.Equals(app, StringComparison.OrdinalIgnoreCase));
            return add ? [.. others, app] : [.. others];
        }
    }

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

    /// <summary>
    /// Depois de instalar por cima de uma cópia que rodava de outra pasta, faz o Windows abrir esta,
    /// e mantém a versão mostrada em Aplicativos instalados igual à de verdade.
    /// </summary>
    public static void MatchInstallation()
    {
        using var uninstall = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C1E1B0E-6C0B-4E0B-9B57-2F0C6A3D5E11}_is1", writable: true);
        if (uninstall?.GetValue("InstallLocation") is not string folder
            || !Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)) return;
        uninstall.SetValue("DisplayVersion", Updater.Current.ToString());
        uninstall.SetValue("DisplayName", "Corretor");

        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue("Corretor") is not null && !StartsWithWindows) StartsWithWindows = true;
    }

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

/// <summary>O que fazer em um app. Default é o que está na página Geral.</summary>
internal enum AppMode { Default, Suggest, Correct, Ignore }
