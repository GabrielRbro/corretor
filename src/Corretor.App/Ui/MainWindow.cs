using System.Diagnostics;
using Corretor.Core;
using Shortcut = Corretor.Core.Shortcut; // o Windows Forms tem outro com o mesmo nome

namespace Corretor.App;

/// <summary>Tudo que a janela precisa para mostrar e mudar o programa.</summary>
internal sealed record AppContextData(Settings Settings, SpellEngine Engine, PersonalDictionary Personal, LearnedCorrections Learned, TypingHabits Habits, Shortcuts Shortcuts,
    Corrector Corrector, Updater Updater);

/// <summary>A janela de configurações. É criada ao abrir e descartada ao fechar; o corretor segue no ícone.</summary>
internal sealed class MainWindow : Form
{
    private readonly AppContextData _app;
    private readonly Theme _theme = Theme.Current;
    private readonly Panel _content;

    public MainWindow(AppContextData app)
    {
        _app = app;
        Text = "Corretor";
        Icon = Theme.AppIcon();
        Font = new Font("Segoe UI", 10);
        // Os tamanhos abaixo já nascem na escala do monitor; o Windows Forms só reajusta se você trocar de monitor
        AutoScaleDimensions = new SizeF(DeviceDpi, DeviceDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = _theme.Back;
        ForeColor = _theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = Px(820, 580);
        MinimumSize = Px(680, 480);

        _content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(28), Px(22), Px(28), Px(20)), BackColor = _theme.Back };

        (string Name, Action Show)[] pages =
        [
            ("Geral", ShowGeneral),
            ("Maiúsculas", ShowCapitals),
            ("Atalhos de texto", ShowShortcuts),
            ("Meu dicionário", ShowDictionary),
            ("O que ele aprendeu", ShowLearned),
            ("Apps ignorados", ShowApps),
            ("Atualizações", ShowUpdates),
        ];
        var side = new Panel { Dock = DockStyle.Left, Width = Px(200), BackColor = _theme.Side, Padding = new Padding(Px(12), Px(18), Px(12), Px(12)) };
        var items = pages.Select(p =>
        {
            var item = new NavItem(_theme, p.Name);
            item.CheckedChanged += (_, _) => { if (item.Checked) Navigate(p.Show); };
            return item;
        }).ToList();
        // Com Dock.Top, o último adicionado fica em cima
        foreach (var item in Enumerable.Reverse(items)) side.Controls.Add(item);
        for (int i = 0; i < items.Count; i++) items[i].TabIndex = i;

        Controls.Add(_content);
        Controls.Add(side);
        items[0].Checked = true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int darkTitleBar = 20;
        Native.DwmSetWindowAttribute(Handle, darkTitleBar, _theme.IsDark ? 1 : 0, sizeof(int));
    }

    private int Px(int value) => LogicalToDeviceUnits(value);
    private Size Px(int w, int h) => LogicalToDeviceUnits(new Size(w, h));

    private void Navigate(Action show)
    {
        _content.SuspendLayout();
        while (_content.Controls.Count > 0) _content.Controls[0].Dispose();
        show();
        _content.ResumeLayout();
    }

    /// <summary>Monta a página de cima para baixo. Um item com Dock.Fill ocupa o que sobrar.</summary>
    private void Stack(string title, params Control[] controls)
    {
        var heading = new Label
        {
            Text = title, Dock = DockStyle.Top, Font = new Font("Segoe UI Semibold", 16), ForeColor = _theme.Text,
            Height = Px(44), UseMnemonic = false,
        };
        int tab = 0;
        foreach (var c in controls) c.TabIndex = tab++;
        foreach (var c in controls.Reverse().Append(heading).OrderBy(c => c.Dock == DockStyle.Fill ? 0 : 1)) _content.Controls.Add(c);
    }

    private Label Note(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, ForeColor = _theme.Faint, AutoSize = false, Height = Px(46), UseMnemonic = false,
    };

    private TextBox Field(string placeholder) => new()
    {
        PlaceholderText = placeholder, AccessibleName = placeholder, BorderStyle = BorderStyle.FixedSingle,
        BackColor = _theme.Field, ForeColor = _theme.Text, Font = new Font("Segoe UI", 11),
    };

    /// <summary>Campo de texto que estica, com um botão do lado.</summary>
    private Panel FieldWithButton(Control field, Control button)
    {
        var row = new Panel { Dock = DockStyle.Top, Height = Px(46), BackColor = _theme.Back };
        row.Controls.Add(field);
        row.Controls.Add(button);
        row.Layout += (_, _) =>
        {
            button.Location = new Point(row.Width - button.Width, 0);
            field.SetBounds(0, (button.Height - field.Height) / 2, button.Left - Px(10), field.Height);
        };
        return row;
    }

    private FlowLayoutPanel Buttons(params Control[] buttons)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(48), Padding = new Padding(0, Px(12), 0, 0), BackColor = _theme.Back, WrapContents = false };
        row.Controls.AddRange(buttons);
        return row;
    }

    private static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    // ---------------------------------------------------------------- Geral

    private void ShowGeneral()
    {
        var s = _app.Settings;
        Toggle Switch(bool value, Action<bool> set) => new(_theme, value, v => { set(v); s.Save(); });

        Toggle? pt = null, en = null;
        // Pelo menos um idioma fica ligado: desligar o último liga o outro
        pt = Switch(s.Portuguese, v => { s.Portuguese = _app.Engine.UsePortuguese = v; if (!v && !s.English) en!.Checked = true; });
        en = Switch(s.English, v => { s.English = _app.Engine.UseEnglish = v; if (!v && !s.Portuguese) pt.Checked = true; });

        var rows = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = _theme.Back };
        SettingRow[] all =
        [
            new(_theme, "Corretor ligado", "Desligue para ele parar de olhar o que você digita.",
                new Toggle(_theme, !_app.Corrector.Paused, v => _app.Corrector.Paused = !v)),
            new(_theme, "Quando encontrar um erro", "Sozinho, ele só mexe quando tem certeza; na dúvida, sugere. Backspace logo em seguida desfaz.",
                new Choice(_theme, ["Só sugerir", "Corrigir sozinho"], s.AutoCorrect ? 1 : 0, i => { s.AutoCorrect = i == 1; s.Save(); })),
            new(_theme, "Espaço automático", "Depois de aceitar uma sugestão, põe o espaço se você já emendar a próxima palavra.",
                Switch(s.SmartSpace, v => s.SmartSpace = v)),
            new(_theme, "Português", "Dicionário do Brasil, com concordância pelas palavras vizinhas.", pt),
            new(_theme, "Inglês", "Funciona junto com o português, no mesmo texto.", en),
            new(_theme, "Abrir com o Windows", "Começa direto no ícone ao lado do relógio.",
                new Toggle(_theme, Settings.StartsWithWindows, v => Settings.StartsWithWindows = v)),
        ];
        for (int i = 0; i < all.Length; i++) all[i].TabIndex = i;
        foreach (var row in all.Reverse()) rows.Controls.Add(row);
        Stack("Geral", rows);
    }

    // ---------------------------------------------------------------- Maiúsculas

    private void ShowCapitals()
    {
        var s = _app.Settings;
        Toggle Switch(bool value, Action<bool> set) => new(_theme, value, v => { set(v); s.Save(); });

        var rows = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = _theme.Back };
        SettingRow[] all =
        [
            new(_theme, "Depois de ponto", "Também depois de ? e !. Reticências e abreviações como “Sr.” e “ex.” não contam.",
                Switch(s.CapitalizeSentences, v => s.CapitalizeSentences = v)),
            new(_theme, "Em linhas novas", "Depois de Enter e no começo de um texto vazio. Para manter minúscula, apague a letra e digite de novo.",
                Switch(s.CapitalizeLines, v => s.CapitalizeLines = v)),
            new(_theme, "Em nomes próprios", "Pessoas, lugares e marcas, como Gabriel, Canadá e WhatsApp, e as palavras do seu dicionário como você as cadastrou. Backspace logo em seguida desfaz.",
                Switch(s.CapitalizeNames, v => s.CapitalizeNames = v)),
        ];
        for (int i = 0; i < all.Length; i++) all[i].TabIndex = i;
        foreach (var row in all.Reverse()) rows.Controls.Add(row);
        Stack("Maiúsculas", Note("O corretor põe a maiúscula enquanto você digita, tanto no modo que só sugere quanto no que corrige sozinho."), rows);
    }

    // ---------------------------------------------------------------- Atalhos de texto

    private void ShowShortcuts()
    {
        var list = new ItemList<Shortcut>(_theme, "Atalhos de texto", "Nenhum atalho ainda. Um bom começo: nome “mail” e o seu e-mail.",
            s => ($"@{s.Name}  ou  /{s.Name}", Corrector.Preview(s.Text)));
        var name = Field("Nome, por exemplo: mail");
        var text = Field("Texto que entra no lugar");
        text.Multiline = true;
        text.AcceptsReturn = true;
        text.ScrollBars = ScrollBars.Vertical;
        text.Dock = DockStyle.Fill;
        void Refresh() => list.Show(_app.Shortcuts.All, "");

        void Save()
        {
            if (Shortcuts.CleanName(name.Text) is not { } clean)
            {
                MessageBox.Show(this, "O nome só pode ter letras, números, hífen e sublinhado, sem espaços.", "Corretor");
                name.Focus();
                return;
            }
            if (text.Text.Trim().Length == 0) { text.Focus(); return; }
            _app.Shortcuts.Set(clean, text.Text.ReplaceLineEndings("\n").Trim());
            name.Clear();
            text.Clear();
            name.Focus();
            Refresh();
        }
        void Remove()
        {
            if (list.Selected.Count == 0) return;
            _app.Shortcuts.Remove(list.Selected.Select(s => s.Name).ToList());
            Refresh();
        }

        var remove = new FlatButton(_theme, "Remover selecionados", Remove);
        name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; text.Focus(); } };
        list.DeletePressed += Remove;
        list.SelectionChanged += () =>
        {
            remove.Enabled = list.Selected.Count > 0;
            // Escolher um da lista traz para os campos, para editar
            if (list.Selected is not [var one]) return;
            name.Text = one.Name;
            text.Text = one.Text.ReplaceLineEndings(Environment.NewLine);
        };

        var textRow = new Panel { Dock = DockStyle.Top, Height = Px(84), BackColor = _theme.Back, Padding = new Padding(0, 0, 0, Px(12)) };
        textRow.Controls.Add(text);
        Stack("Atalhos de texto", Note("Digite @ ou / e o nome, em qualquer app. Tab, espaço, pontuação ou Enter completam. Não guarde senhas aqui: o texto não é protegido."),
            FieldWithButton(name, new FlatButton(_theme, "Salvar", Save, primary: true)), textRow, list, Buttons(remove));
        Refresh();
    }

    // ---------------------------------------------------------------- Meu dicionário

    private void ShowDictionary()
    {
        var list = new ItemList<string>(_theme, "Palavras do meu dicionário", "Nenhuma palavra ainda.", w => (w, ""));
        var field = Field("Buscar ou adicionar uma palavra");
        void Refresh() => list.Show(_app.Personal.Words.Order(StringComparer.CurrentCultureIgnoreCase).ToList(), field.Text);

        void Add()
        {
            string word = field.Text.Trim();
            if (word.Length == 0) return;
            _app.Personal.Add(word);
            field.Clear();
            field.Focus();
            Refresh();
        }
        void Remove()
        {
            if (list.Selected.Count == 0) return;
            _app.Personal.Remove(list.Selected.ToList());
            Refresh();
        }

        var add = new FlatButton(_theme, "Adicionar", Add, primary: true);
        var remove = new FlatButton(_theme, "Remover selecionadas", Remove);
        field.TextChanged += (_, _) => Refresh();
        field.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Add(); } };
        list.SelectionChanged += () => remove.Enabled = list.Selected.Count > 0 && _app.Personal.Contains(list.Selected[0]);
        list.DeletePressed += Remove;

        Stack("Meu dicionário", Note("Palavras que ele sempre aceita, nos dois idiomas. Também entram aqui as que você adiciona pela janelinha."),
            FieldWithButton(field, add), list, Buttons(remove, new FlatButton(_theme, "Abrir arquivo", () => Open(Settings.DictionaryPath))));
        Refresh();
    }

    // ---------------------------------------------------------------- O que ele aprendeu

    private void ShowLearned()
    {
        var list = new ItemList<LearnedCorrections.Pair>(_theme, "Correções aprendidas", "Nada ainda. Ele aprende quando você aceita uma sugestão.", p =>
            p.Wrong == p.Right
                ? ($"{p.Wrong}  →  deixar como está", _app.Engine.ResistanceOf(p.Wrong) switch
                {
                    Resistance.Ignore => "não aponta mais",
                    Resistance.OnlySuggest => "só sugere",
                    _ => $"desfeita {p.Count} de {_app.Engine.RefusalsOf(p.Wrong).ToSuggest} vezes",
                })
                : ($"{p.Wrong}  →  {p.Right}", p.Count == 1 ? "1 vez" : $"{p.Count} vezes"));
        var habits = Note("");
        var field = Field("Buscar");
        field.TextChanged += (_, _) => Refresh();
        void Refresh()
        {
            list.Show(_app.Learned.All, field.Text);
            var strongest = _app.Habits.Strongest;
            habits.Text = strongest.Count == 0
                ? "Seu jeito de errar: ainda não dá para saber. Ele conta só que letras sobram, faltam ou saem trocadas."
                : $"Seu jeito de errar: {string.Join(", ", strongest.Take(5).Select(h => Describe(h.Error)))}. Erros assim pesam menos na hora de corrigir.";
        }
        static string Describe(TypingError e) => e.Kind switch
        {
            ErrorKind.Extra => $"\"{e.Typed}\" a mais",
            ErrorKind.Missing => $"falta \"{e.Wanted}\"",
            ErrorKind.Replaced => $"\"{e.Typed}\" no lugar de \"{e.Wanted}\"",
            _ => $"\"{e.Typed}{e.Wanted}\" fora de ordem",
        };
        void Forget(IReadOnlyList<LearnedCorrections.Pair> pairs) { _app.Learned.Remove(pairs); Refresh(); }

        var forget = new FlatButton(_theme, "Esquecer selecionadas", () => Forget(list.Selected));
        var all = new FlatButton(_theme, "Esquecer tudo", () =>
        {
            if (MessageBox.Show(this, "Apagar tudo o que ele aprendeu com as suas correções? Não dá para desfazer.", "Corretor",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            _app.Habits.Clear();
            Forget(_app.Learned.All);
        });
        list.SelectionChanged += () => (forget.Enabled, all.Enabled) = (list.Selected.Count > 0, _app.Learned.All.Count > 0 || _app.Habits.Strongest.Count > 0);
        list.DeletePressed += () => Forget(list.Selected);

        var search = new Panel { Dock = DockStyle.Top, Height = Px(46), BackColor = _theme.Back };
        field.Dock = DockStyle.Top;
        search.Controls.Add(field);
        Stack("O que ele aprendeu", Note("Ele guarda só o par errado e certo, nunca as frases. Se você desfizer a mesma correção várias vezes, ele passa a só sugerir e depois para de apontar."),
            habits, search, list, Buttons(forget, all));
        Refresh();
    }

    // ---------------------------------------------------------------- Apps ignorados

    private void ShowApps()
    {
        var s = _app.Settings;
        var list = new ItemList<string>(_theme, "Apps ignorados", "Nenhum app ignorado.", a => (a, ""));
        var field = new ComboBox
        {
            AccessibleName = "App para ignorar", BackColor = _theme.Field, ForeColor = _theme.Text, FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 11), AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
        };
        field.DropDown += (_, _) =>
        {
            field.Items.Clear();
            field.Items.AddRange(OpenApps().Except(s.ExcludedApps, StringComparer.OrdinalIgnoreCase).ToArray<object>());
        };
        void Refresh() => list.Show(s.ExcludedApps.Order(StringComparer.OrdinalIgnoreCase).ToList(), "");
        void Change(IEnumerable<string> apps) { s.ExcludedApps = [.. apps]; s.Save(); Refresh(); }

        void Add()
        {
            string name = field.Text.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length == 0) return;
            field.Text = "";
            if (!s.ExcludedApps.Contains(name, StringComparer.OrdinalIgnoreCase)) Change(s.ExcludedApps.Append(name));
        }
        void Remove() => Change(s.ExcludedApps.Except(list.Selected).ToList());

        var remove = new FlatButton(_theme, "Remover selecionados", Remove);
        list.SelectionChanged += () => remove.Enabled = list.Selected.Any(s.ExcludedApps.Contains);
        list.DeletePressed += Remove;
        Stack("Apps ignorados", Note("Nesses programas ele não lê nada. Abra a lista para escolher entre os que estão abertos agora, ou digite o nome."),
            FieldWithButton(field, new FlatButton(_theme, "Ignorar", Add, primary: true)), list, Buttons(remove));
        Refresh();
    }

    private static IEnumerable<string> OpenApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
            using (process)
                if (process.Id != Environment.ProcessId && process.MainWindowHandle != 0) names.Add(process.ProcessName);
        return names;
    }

    // ---------------------------------------------------------------- Atualizações

    private void ShowUpdates()
    {
        var updater = _app.Updater;
        var auto = new Toggle(_theme, _app.Settings.AutoUpdate, v => { _app.Settings.AutoUpdate = v; _app.Settings.Save(); });
        var check = new FlatButton(_theme, "Procurar agora", () =>
        {
            if (updater.Ready is null) _ = updater.CheckAsync();
            else updater.Apply();
        }, primary: true);
        var version = new SettingRow(_theme, $"Versão {Updater.Current}", "", check);
        var notes = new SettingRow(_theme, "O que há de novo", "") { Visible = false };

        void Refresh()
        {
            version.Description = !Updater.Available
                ? "Esta cópia foi compilada no seu PC e não recebe atualizações. Para receber, use o Corretor.exe publicado no GitHub."
                : updater.Status;
            check.Text = updater.Ready is null ? "Procurar agora" : "Reiniciar e atualizar";
            check.Enabled = Updater.Available && !updater.Busy;
            notes.Description = updater.Notes;
            notes.Visible = updater.Notes != "";
            version.PerformLayout();
        }
        updater.Changed += Refresh;
        version.Disposed += (_, _) => updater.Changed -= Refresh;

        var rows = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = _theme.Back };
        SettingRow[] all =
        [
            version, notes,
            new(_theme, "Atualizar sozinho", "Procura a cada 6 horas e troca a versão quando você passa 2 minutos sem digitar.", auto),
            new(_theme, "Privacidade", "O que você digita nunca sai do computador. A internet só é usada para perguntar ao GitHub se há versão nova e baixá-la."),
            new(_theme, "Diagnóstico", _app.Corrector.Diagnostic == "" ? "Nenhuma sugestão mostrada ainda." : _app.Corrector.Diagnostic),
        ];
        foreach (var row in all.Reverse()) rows.Controls.Add(row);
        Control[] links = Updater.Available
            ? [new FlatButton(_theme, "Ver no GitHub", () => Open(Updater.Page)), new FlatButton(_theme, "Abrir pasta de dados", () => Open(Settings.Folder))]
            : [new FlatButton(_theme, "Abrir pasta de dados", () => Open(Settings.Folder))];
        Stack("Atualizações", rows, Buttons(links));
        Refresh();
    }
}
