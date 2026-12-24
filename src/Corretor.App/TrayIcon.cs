using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Corretor.App;

/// <summary>O ícone ao lado do relógio.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    private readonly Updater _updater = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60_000 };
    private DateTime _nextCheck = DateTime.UtcNow.AddMinutes(1);

    public TrayIcon(Corrector corrector, Settings settings)
    {
        var update = new ToolStripMenuItem("Procurar atualização") { Visible = Updater.Available };
        update.Click += async (_, _) =>
        {
            if (_updater.Ready is not null) { _updater.Apply(); return; }
            Notify("Atualização", await _updater.CheckAsync());
        };
        _timer.Tick += async (_, _) =>
        {
            if (!settings.AutoUpdate || !Updater.Available) return;
            // Troca de versão só com você parado, para não sumir no meio de uma frase
            if (_updater.Ready is not null && corrector.Idle > TimeSpan.FromMinutes(2)) { _updater.Apply(); return; }
            if (DateTime.UtcNow < _nextCheck) return;
            _nextCheck = DateTime.UtcNow.AddHours(6);
            await _updater.CheckAsync();
        };
        _timer.Start();

        var diagnostic = new ToolStripMenuItem { Enabled = false };
        var pause = new ToolStripMenuItem("Pausar") { CheckOnClick = true };
        pause.CheckedChanged += (_, _) =>
        {
            corrector.Paused = pause.Checked;
            _icon!.Text = pause.Checked ? "Corretor (pausado)" : "Corretor";
        };

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            pause,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Abrir meu dicionário", null, (_, _) => Open(Settings.DictionaryPath)),
            new ToolStripMenuItem("Abrir configurações", null, (_, _) => Open(Settings.FilePath)),
            new ToolStripSeparator(),
            new ToolStripMenuItem($"Versão {Updater.Current}") { Enabled = false },
            diagnostic,
            update,
            new ToolStripMenuItem("Sair", null, (_, _) => Application.Exit()),
        ]);
        menu.Opening += (_, _) =>
        {
            diagnostic.Text = corrector.Diagnostic;
            diagnostic.Visible = corrector.Diagnostic != "";
            update.Text = _updater.Ready is { } v ? $"Reiniciar e atualizar para {v}" : "Procurar atualização";
        };

        _icon = new NotifyIcon { Icon = Draw(), Text = "Corretor", ContextMenuStrip = menu, Visible = true };
        Notify("Corretor ligado", "Digite em qualquer app. As sugestões aparecem ao lado do cursor.");
    }

    private void Notify(string title, string text) => _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.None);

    private static void Open(string path) =>
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });

    // Um "ã" branco em fundo azul, desenhado aqui para não precisar de um arquivo de ícone
    private static Icon Draw()
    {
        using var image = new Bitmap(32, 32);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var back = new SolidBrush(Color.FromArgb(37, 99, 235));
        g.FillEllipse(back, 0, 0, 31, 31);
        using var font = new Font("Segoe UI", 21, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("ã", font, Brushes.White, new RectangleF(0, -2, 32, 32), center);
        return Icon.FromHandle(image.GetHicon());
    }

    public void Dispose()
    {
        _timer.Dispose();
        _icon.Dispose();
    }
}
