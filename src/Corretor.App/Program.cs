using System.Text.Json;
using Corretor.Core;

namespace Corretor.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (Updater.HandleArguments(args)) return;

        // Duas cópias abertas corrigiriam tudo em dobro
        using var single = new Mutex(true, "Corretor.UmaInstancia", out bool first);
        if (!first)
        {
            MessageBox.Show("O Corretor já está aberto. Procure o ícone azul ao lado do relógio.", "Corretor");
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Updater.Clean();
        Settings settings;
        try { settings = Settings.Load(); }
        catch (JsonException e)
        {
            MessageBox.Show($"Há um erro no arquivo de configurações:\n{Settings.FilePath}\n\n{e.Message}", "Corretor");
            return;
        }

        var personal = new PersonalDictionary(Settings.DictionaryPath);
        var engine = SpellEngine.Load(Path.Combine(AppContext.BaseDirectory, "dicionarios"), personal,
            new LearnedCorrections(Settings.LearnedPath));

        // Três threads: esta (janela e ícone), a do hook e a de ortografia.
        // Assim nem a ortografia nem a interface atrasam a sua digitação.
        var state = new PopupState();
        var corrector = new Corrector(settings, engine, personal, state);
        using var popup = new SuggestionPopup(state, corrector.Post);
        using var tray = new TrayIcon(corrector, settings);
        corrector.Start(popup);

        InputHook? hook = null;
        var hookThread = new Thread(() =>
        {
            hook = new InputHook(state, corrector.Post);
            hook.Run();
        }) { IsBackground = true, Name = "Hook", Priority = ThreadPriority.Highest };
        hookThread.Start();

        Application.Run();
        hook?.Stop();
        hookThread.Join(1000);
    }
}
