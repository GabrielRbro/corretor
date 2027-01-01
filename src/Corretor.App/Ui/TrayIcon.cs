using Corretor.Core;

namespace Corretor.App;

/// <summary>O ícone ao lado do relógio: abre a janela e cuida das atualizações.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly AppContextData _app;
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60_000 };
    private DateTime _nextCheck = DateTime.UtcNow.AddMinutes(1);
    private MainWindow? _window;

    public TrayIcon(AppContextData app)
    {
        _app = app;
        var pause = new ToolStripMenuItem("Pausar", null, (_, _) => app.Corrector.Paused = !app.Corrector.Paused);
        var update = new ToolStripMenuItem("", null, (_, _) => app.Updater.Apply());

        var open = new ToolStripMenuItem("Abrir o Corretor", null, (_, _) => OpenWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([open, pause, update, new ToolStripSeparator(), new ToolStripMenuItem("Sair", null, (_, _) => Application.Exit())]);
        menu.Opening += (_, _) =>
        {
            pause.Checked = app.Corrector.Paused;
            update.Visible = app.Updater.Ready is not null;
            update.Text = $"Reiniciar e atualizar para {app.Updater.Ready}";
        };

        _icon = new NotifyIcon { Icon = Theme.AppIcon(), Text = "Corretor", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenWindow(); };

        _timer.Tick += async (_, _) =>
        {
            if (!app.Settings.AutoUpdate || !Updater.Available) return;
            // Troca de versão só com você parado e sem a janela aberta, para não sumir no meio de algo
            if (app.Updater.Ready is not null && _window is null && app.Corrector.Idle > TimeSpan.FromMinutes(2)) { app.Updater.Apply(); return; }
            if (DateTime.UtcNow < _nextCheck) return;
            _nextCheck = DateTime.UtcNow.AddHours(6);
            await app.Updater.CheckAsync();
        };
        _timer.Start();
    }

    public void OpenWindow()
    {
        if (_window is null)
        {
            _window = new MainWindow(_app);
            _window.FormClosed += (_, _) =>
            {
                _window = null;
                Task.Run(Program.Tidy); // a janela é a parte mais pesada do programa
            };
            _window.Show();
        }
        if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
        _window.Activate();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _icon.Dispose();
    }
}
