using System.Text.Json;
using Corretor.Core;

namespace Corretor.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (Updater.HandleArguments(args)) return;

        // Duas cópias abertas corrigiriam tudo em dobro. A segunda só pede para a primeira mostrar a janela.
        using var single = new Mutex(true, "Corretor.UmaInstancia", out bool first);
        using var showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, "Corretor.MostrarJanela");
        if (!first)
        {
            showWindow.Set();
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetColorMode(SystemColorMode.System);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        Updater.Clean();
        Settings.MatchInstallation();
        Settings settings;
        try { settings = Settings.Load(); }
        catch (JsonException e)
        {
            MessageBox.Show($"Há um erro no arquivo de configurações:\n{Settings.FilePath}\n\n{e.Message}", "Corretor");
            return;
        }

        var personal = new PersonalDictionary(Settings.DictionaryPath);
        var shortcuts = new Shortcuts(Settings.ShortcutsPath);
        var learned = new LearnedCorrections(Settings.LearnedPath);
        var habits = new TypingHabits(Settings.HabitsPath);
        var diary = new ErrorDiary(Settings.DiaryPath);
        var engine = SpellEngine.Load(Path.Combine(AppContext.BaseDirectory, "dicionarios"), personal, learned, habits);
        (engine.UsePortuguese, engine.UseEnglish) = (settings.Portuguese, settings.English);

        // Três threads: esta (janelas e ícone), a do hook e a de ortografia.
        // Assim nem a ortografia nem a interface atrasam a sua digitação.
        var state = new PopupState();
        var corrector = new Corrector(settings, engine, personal, shortcuts, diary, state);
        using var popup = new SuggestionPopup(state, corrector.Post);
        using var tray = new TrayIcon(new(settings, engine, personal, learned, habits, diary, shortcuts, corrector, new Updater()));

        var hook = new InputHook(state, corrector.Post, corrector.CorrectsBeforeLine, corrector.ShouldRest);
        var hookThread = new Thread(hook.Run) { IsBackground = true, Name = "Hook", Priority = ThreadPriority.Highest };
        hookThread.Start();
        corrector.Start(popup, hook);

        ThreadPool.RegisterWaitForSingleObject(showWindow, (_, _) => popup.BeginInvoke(tray.OpenWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        // Ao ligar o PC ou depois de se atualizar, fica quieto no ícone
        if (!args.Contains(Settings.MinimizedArgument)) tray.OpenWindow();

        Tidy();
        Application.Run();
        hook.Stop();
        hookThread.Join(1000);
    }

    /// <summary>Carregar os dicionários deixa muita memória usada uma vez só. Devolve ao Windows.</summary>
    public static void Tidy()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), -1, -1);
    }
}
