using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

// Abre o Corretor publicado, digita em uma caixa de texto como uma pessoa faria e confere o que ficou.
//   dotnet run --project tests/Corretor.Windows -- publicado/Corretor.exe
// Substitui as configurações do Corretor deste usuário: feito para o GitHub Actions, não para o seu PC.
internal static class Program
{
    private static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Corretor");
    private static Form _form = null!;
    private static TextBox _box = null!;
    private static string _exe = "";
    private static int _failures;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool measure = args[0] == "--medir";
        bool film = args[0] == "--filmar";
        _exe = Path.GetFullPath(args[^1]);
        _box = new TextBox { Multiline = true, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12), AcceptsTab = true };
        _form = new Form { Text = "Teste", ClientSize = new Size(900, 400), TopMost = true };
        _form.Controls.Add(_box);
        _form.Shown += (_, _) => new Thread(() =>
        {
            try { if (film) Film(strict: args[^2] == "limpo"); else if (measure) Measure(); else Run(); }
            catch (Exception e) { Console.WriteLine(e); _failures++; }
            _form.BeginInvoke(_form.Close);
        }) { IsBackground = true }.Start();
        Application.Run(_form);
        Console.WriteLine(_failures == 0 ? "Tudo certo no Windows." : $"{_failures} falharam.");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Quanto o Corretor pesa: memória, e processador parado, digitando e mexendo o mouse.</summary>
    private static void Measure()
    {
        using (Start(autoCorrect: true, capitals: true))
        {
            using var app = Process.GetProcessesByName("Corretor").Single();
            Thread.Sleep(5000);
            app.Refresh();
            Console.WriteLine($"memória: {app.PrivateMemorySize64 >> 20} MB reservada, {app.WorkingSet64 >> 20} MB em uso");
            double Cpu(Action action)
            {
                app.Refresh();
                var before = app.TotalProcessorTime;
                action();
                app.Refresh();
                return (app.TotalProcessorTime - before).TotalMilliseconds;
            }
            void Mouse() { for (int i = 0; i < 5000; i++) { mouse_event(1, i % 2 == 0 ? 3 : -3, 0, 0, 0); Thread.Sleep(1); } }

            Console.WriteLine($"parado 20 s: {Cpu(() => Thread.Sleep(20_000)):F0} ms de processador");
            _form.Invoke(() => { _form.Activate(); _box.Focus(); });
            string text = string.Concat(Enumerable.Repeat("eu acho que o sistma nao esta bom e quero mudar isso hoje ", 6));
            Console.WriteLine($"digitando {text.Length} teclas: {Cpu(() => { Type(text, 60); Thread.Sleep(1000); }):F0} ms");
            Console.WriteLine($"5000 movimentos do mouse, escrevendo: {Cpu(Mouse):F0} ms");
            FullScreen(true);
            Type("wasd", 60);
            Thread.Sleep(500);
            Console.WriteLine($"5000 movimentos do mouse, em um jogo: {Cpu(Mouse):F0} ms");
            FullScreen(false);
            app.Refresh();
            Console.WriteLine($"memória depois de usar: {app.PrivateMemorySize64 >> 20} MB reservada, {app.WorkingSet64 >> 20} MB em uso");
        }
    }

    /// <summary>
    /// Troca de página na janela do Corretor fotografando sem parar. Procura um quadro que não é nem a página
    /// antiga nem a nova: um pedaço fora do lugar que aparece e some.
    /// </summary>
    private static void Film(bool strict)
    {
        Directory.CreateDirectory(Data);
        foreach (string file in Directory.GetFiles(Data)) File.Delete(file);
        File.WriteAllText(Path.Combine(Data, "config.json"), """{ "AutoUpdate": false }""");
        _form.Invoke(() => _form.WindowState = FormWindowState.Minimized);
        using var process = new Running(Process.Start(_exe));
        Thread.Sleep(10_000);
        nint window = Process.GetProcessesByName("Corretor").Single().MainWindowHandle;
        var origin = new Point();
        ClientToScreen(window, ref origin);
        SetForegroundWindow(window);
        // O canto da página, onde os controles nascem: 200 x 100 a partir da barra lateral de 200
        var corner = new Rectangle(origin.X + 201, origin.Y + 1, 198, 98);
        int flashes = 0, frames = 0;
        for (int round = 0; round < 5; round++)
            for (int page = 0; page < 8; page++)
            {
                var shots = new List<byte[]>();
                bool done = false;
                var camera = new Thread(() => { while (!done) shots.Add(Shoot(corner)); }) { Priority = ThreadPriority.AboveNormal };
                camera.Start();
                Thread.Sleep(60);
                SetCursorPos(origin.X + 100, origin.Y + 18 + 19 + page * 38);
                mouse_event(2, 0, 0, 0, 0);
                mouse_event(4, 0, 0, 0, 0);
                Thread.Sleep(450);
                done = true;
                camera.Join();
                frames += shots.Count;
                // O título fica sempre no mesmo lugar; o fundo do canto só muda se algo apareceu por cima
                static int Edge(byte[] s) => Enumerable.Range(0, 198).Count(x => s[x * 4] != s[0] || s[(97 * 198 + x) * 4] != s[0]);
                int before = Edge(shots[0]), after = Edge(shots[^1]);
                int odd = shots.Count(s => Edge(s) > Math.Max(before, after) + 20 || s[0] != shots[^1][0]);
                if (odd > 0) flashes++;
            }
        Console.WriteLine($"{frames} fotos em 40 trocas de página: {flashes} com algo fora do lugar");
        if (strict && flashes > 0) _failures++;
    }

    private static byte[] Shoot(Rectangle area)
    {
        using var picture = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(picture)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        var data = picture.LockBits(new Rectangle(Point.Empty, area.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bytes = new byte[area.Width * area.Height * 4];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        picture.UnlockBits(data);
        return bytes;
    }

    // Como um jogo em janela sem bordas: cobre o monitor inteiro, sem estar maximizado
    private static void FullScreen(bool on)
    {
        _form.Invoke(() =>
        {
            _form.FormBorderStyle = on ? FormBorderStyle.None : FormBorderStyle.Sizable;
            _form.Bounds = on ? Screen.FromControl(_form).Bounds : new Rectangle(50, 50, 916, 439);
            _form.Activate();
            _box.Focus();
        });
        Thread.Sleep(2500); // a resposta sobre a janela vale por 2 s
    }

    private static void Run()
    {
        const string typed = "eu falei com o gabriel no canada. voce viu? a casa do joao fica em sao paulo. ok, nao sei ";
        const string expected = "Eu falei com o Gabriel no Canadá. Você viu? A casa do João fica em São Paulo. Ok, não sei ";

        using (Start(autoCorrect: true, capitals: true))
        {
            foreach (int delay in new[] { 120, 70, 40, 25 })
                Check($"automático, {delay} ms por tecla", expected, () => Type(typed, delay));
            Check("linhas novas", "Oi\r\nTudo bem\r\n- Comprar pão ", () => Type("oi\ntudo bem\n- comprar pao ", 60));
            Check("apagar mantém minúscula", "oi", () => { Type("o", 60); Thread.Sleep(400); Press(Keys.Back); Type("oi", 60); });
            Check("corrige na pontuação", "Você, \"não\" (também)! São.", () => Type("voce, \"nao\" (tambem)! sao.", 60));
            Check("ponto no meio de um nome de arquivo", "A nao.txt ", () => Type("a nao.txt ", 60));
            foreach (int delay in new[] { 90, 25 })
                Check($"Shift+Enter corrige antes da quebra, {delay} ms", "Eu não\r\nVocê viu o Gabriel\r\nTá certo", () =>
                {
                    Type("eu nao", delay); Press(Keys.Enter, Keys.ShiftKey); Thread.Sleep(delay);
                    Type("voce viu o gabriel", delay); Press(Keys.Enter, Keys.ShiftKey); Thread.Sleep(delay);
                    Type("ta certo", delay);
                });
            Check("Shift+Enter seguidos", "Oi\r\n\r\nNão ", () => { Type("oi", 60); Press(Keys.Enter, Keys.ShiftKey); Press(Keys.Enter, Keys.ShiftKey); Type("nao ", 60); });
            Check("retroativa pela hora", "Até às 12:00 ou das 8h às 10h", () => Type("ate as 12:00 ou das 8h as 10h", 50));
            Check("concordância do artigo", "O preço dos jogos subiu. Tem um problema na casa, dos meninos ", () => Type("o preco do jogos subiu. tem uma problema no casa, dos menino ", 50));
            Check("concordância rápida", "Vi os jogos dos amigos e um problema ", () => Type("vi o jogos do amigos e uma problema ", 25));
            Check("concordância certa não muda", "Fui a jogos da escola, o camisa 10 e os pais ", () => Type("fui a jogos da escola, o camisa 10 e os pais ", 50));
            Check("desfazer a concordância", "Vi do jogos ok ", () => { Type("vi do jogos ", 60); Thread.Sleep(500); Press(Keys.Back); Type("ok ", 60); });
            Check("retroativa rápida", "Ele diz que às vezes dá pra ir, a casa está pegando fogo ", () => Type("ele diz que as vezes da pra ir, a casa esta pegando fogo ", 25));
            Check("retroativa com Shift+Enter", "Só às 8 horas\r\nOk", () => { Type("so as 8 horas", 50); Press(Keys.Enter, Keys.ShiftKey); Type("ok", 50); });
            foreach (int delay in new[] { 90, 40, 25 })
                Check($"letra roubada, {delay} ms", "Como por exemplo agora eu vou para ele ", () => Type("como pore xemplo agor aeu vou par aele ", delay));
            Check("dois erros na mesma palavra", "Tudo bem possível e a informação ", () => Type("tudo bem possivecl e a informacaop ", 50));
            foreach (int delay in new[] { 90, 25 })
                Check($"a palavra seguinte desempata, {delay} ms", "Vi o horário de hoje. Eu amanhã vou ", () => Type("vi o horaio de hoje. eu amanhca vou ", delay));
            Check("caractere intruso", "Eles acham, os jogos. Tudo acabou ", () => Type("eles acham,os jogos. tudo aca,bou ", 50));
            Check("vírgula sem espaço depois", "Sim, mas não ", () => Type("sim,mas nao ", 50));
            Check("desfazer a divisão", "Como pore xemplo ok ", () => { Type("como pore xemplo ", 60); Thread.Sleep(500); Press(Keys.Back); Type("ok ", 60); });
            Check("palavras parecidas", "Isso é bom, preciso de mais tempo ", () => Type("isso e bom, preciso de mas tempo ", 50));
            foreach (int delay in new[] { 90, 25 })
                Check($"contexto de conversa, {delay} ms", "Eu quero mais café e também não sei se você vai ", () => Type("eu quero mas café e tambe nao sei se vcoe vai ".Replace("café", "cafe"), delay));
            Check("palavra que existe, mas não cabe ali", "Eu gosto muito e todo mundo sabe ", () => Type("eu goto muito e todo mudo sabe ", 50));
            Check("erros de dedo comuns", "Nós precisamos analisar o impacto no computador ", () => Type("nos precisamos analizar o impcato no computardor ", 50));
            Check("jeito de falar não muda", "Vou pra casa e a gente fala pro pessoal ", () => Type("vou pra casa e a gente fala pro pessoal ", 50));
            FullScreen(true);
            Check("em um jogo, não mexe", "eu nao vou ", () => Type("eu nao vou ", 50));
            FullScreen(false);
            Check("saiu do jogo, volta", "Eu não vou ", () => Type("eu nao vou ", 50));
            foreach (int delay in new[] { 90, 25 })
                Check($"espaço antes da vírgula, {delay} ms", "Oi, tudo bem, não sei, tá ", () => Type("oi , tudo bem ,nao sei, ta ", delay));
            Check("desfazer a vírgula", "Oi , tudo ", () => { Type("oi ,", 60); Thread.Sleep(500); Press(Keys.Back); Type(" tudo ", 60); });
            foreach (int delay in new[] { 90, 25 })
                Check($"pontuação sobrando, {delay} ms", "Sério? Nossa! Fui lá, vi tudo. Bom... ok ", () => Type("serio ? nossa ! fui la,, vi  tudo . bom... ok ", delay));
            // Sem pausa nenhuma: várias correções ficam na fila ao mesmo tempo
            for (int i = 1; i <= 6; i++)
                Check($"correções empilhadas ({i})", "Vi tudo. Bom, não é isso. Ele já chegou? Sim. ", () => Type("vi  tudo . bom , nao e isso . ele ja chego ? sim . ", 12));
            Check("pontuação de propósito", "Oi :) ok ;) usa .net    aqui ", () => Type("oi :) ok ;) usa .net    aqui ", 50));
            foreach (int delay in new[] { 90, 25 })
                Check($"e ou é, {delay} ms", "Acho que não é isso, o jogo é muito bom e a loja também. Onde você está? ", () => Type("acho que nao e isso, o jogo e muito bom e a loja tambem. onde voce esta? ", delay));
            Check("passado e infinitivo", "Ele chegou ontem e ela não quer falar comigo ", () => Type("ele chego ontem e ela nao quer fala comigo ", 50));
            Check("desfazer vale para a frase toda", "O jogo e muito bom mesmo ", () => { Type("o jogo e muito ", 70); Thread.Sleep(600); Press(Keys.Back); Type("bom mesmo ", 70); });
            Check("é e infinitivo", "Não sei se você sabe, esse jogo é muito bom e pode mandar a lista ", () => Type("nao sei se voce sabe, esse jogo e muito bom e pode manda a lista ", 50));
            Check("endereços não mudam", "Veja uol.com e foto.jpg ", () => Type("veja uol.com e foto.jpg ", 50));
            Check("letra roubada com Shift+Enter", "Por exemplo\r\nOk", () => { Type("pore xemplo", 50); Press(Keys.Enter, Keys.ShiftKey); Type("ok", 50); });
            Check("desfazer uma vez não ensina", "A nao sei. Não, não ", () => { Type("a nao ", 60); Thread.Sleep(500); Press(Keys.Back); Type("sei. nao, nao ", 60); });
            for (int i = 1; i <= 5; i++) // a letra colada no Backspace é o caso difícil: repete
                Check($"desfazer e emendar a próxima letra ({i})", "A nao sei", () => { Type("a nao ", 60); Thread.Sleep(400 + i * 7); Press(Keys.Back); Type("sei", 15); });
            Check("nome de arquivo digitado rápido", "A nao.txt ", () => Type("a nao.txt ", 20));
            Check("apagar não é recusar", "A não ", () =>
            {
                for (int i = 0; i < 4; i++)
                {
                    if (i == 0) Type("a ", 60);
                    Type("nao ", 60);
                    Thread.Sleep(500);
                    if (i == 3) break;
                    for (int j = 0; j < 5; j++) { Press(Keys.Back); Thread.Sleep(i * 60); } // o primeiro desfaz, os outros apagam
                }
            });
            Check("recusar várias vezes ensina", "Nao nao nao nao nao ok", () =>
            {
                for (int i = 0; i < 5; i++) { Type("nao ", 60); Thread.Sleep(500); if (!_form.Invoke(() => _box.Text).EndsWith("nao ", StringComparison.OrdinalIgnoreCase)) Press(Keys.Back); Thread.Sleep(200); }
                Type("ok", 60);
            });
            Check("desfazer", "A voce ", () => { Type("a voce ", 60); Thread.Sleep(600); Press(Keys.Back); });
        }

        string me = Process.GetCurrentProcess().ProcessName;
        using (Start(autoCorrect: true, capitals: false, rules: $", \"Diary\": true, \"EnterApps\": [\"{me}\"]"))
        {
            foreach (int delay in new[] { 90, 25 })
                Check($"Enter com o fim da frase, {delay} ms", "onde você está\r\nok", () => Type("onde voce esta\nok", delay));
            foreach (int delay in new[] { 90, 25 })
                Check($"Enter corrige a última palavra, {delay} ms", "eu não\r\nvocê viu\r\nbem possível\r\n", () => Type("eu nao\nvoce viu\nbem possivecl\n", delay));
            Check("Enter na dúvida não mexe", "que aprecido\r\nok", () => Type("que aprecido\nok", 60));
            Check("Enter não mexe em listas do app", "oi :voce\r\n@voce\r\n", () => Type("oi :voce\n@voce\n", 60));
            Check("Enter com letra roubada", "por exemplo\r\nok", () => Type("pore xemplo\nok", 60));
            Check("Enters seguidos", "oi\r\n\r\n\r\nnão ", () => Type("oi\n\n\nnao ", 40));
            Check("para o diário", "a nao sei os jogos ", () =>
            {
                Type("a nao ", 60); Thread.Sleep(500); Press(Keys.Back); Type("sei ", 60);
                Type("os jogo ", 60); Thread.Sleep(300); Press(Keys.Back); Type("s ", 60);
            });
            string diary = File.ReadAllText(Path.Combine(Data, "diario.txt"));
            Console.WriteLine(diary);
            if (!diary.Contains("Undone\tnao\tnão\tnao\ta [nao] sei") || !diary.Contains("Rewritten\tjogo\tjogo\tjogos\t")) { _failures++; Console.WriteLine("FALHOU  diário"); }
        }
        using (Start(autoCorrect: true, capitals: false, rules: $", \"SuggestOnlyApps\": [\"{me}\"], \"EnterApps\": [\"{me}\"]"))
        {
            Check("app que só sugere", "eu nao vou\r\nvoce\r\n", () => Type("eu nao vou\nvoce\n", 60));
            if (File.Exists(Path.Combine(Data, "diario.txt"))) { _failures++; Console.WriteLine("FALHOU  o diário começou sem ser ligado"); }
        }
        using (Start(autoCorrect: false, capitals: false, rules: $", \"AutoCorrectApps\": [\"{me}\"]"))
            Check("app que corrige sozinho", "eu não vou\r\nvoce\r\n", () => Type("eu nao vou\nvoce\n", 60));

        // Atalhos valem até no modo que só sugere
        using (Start(autoCorrect: false, capitals: false, shortcuts: """[{"Name":"mail","Text":"fulano@exemplo.com"},{"Name":"end","Text":"Rua A, 10\nSao Paulo"}]"""))
        {
            Check("atalho com espaço", "escreva para fulano@exemplo.com ok", () => Type("escreva para /mail ok", 60));
            Check("atalho com arroba e pontuação", "fulano@exemplo.com, ou (fulano@exemplo.com).", () => Type("@mail, ou (/mail).", 40));
            Check("atalho digitado rápido", "sim fulano@exemplo.com e fulano@exemplo.com fim", () => Type("sim /mail e @mail fim", 20));
            Check("Tab completa o atalho", "fulano@exemplo.com agora", () => { Type("/ma", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("agora", 60); });
            Check("Enter espera o atalho", "fulano@exemplo.com\r\nfim", () => { Type("/mail", 60); Thread.Sleep(300); Press(Keys.Enter); Type("fim", 60); });
            Check("atalho com duas linhas", "Rua A, 10\r\nSao Paulo fim", () => Type("/end fim", 60));
            Check("desfazer atalho", "/mail ", () => { Type("/mail ", 60); Thread.Sleep(500); Press(Keys.Back); });
            Check("não é atalho", "x@mail a/mail /foo /mailx ", () => Type("x@mail a/mail /foo /mailx ", 60));
        }

        using (Start(autoCorrect: false, capitals: false))
        {
            Check("só sugere", "eu voce falei ", () => Type("eu voce falei ", 60));
            Check("Shift+Enter sem o modo automático", "eu nao\r\nsei", () => { Type("eu nao", 60); Press(Keys.Enter, Keys.ShiftKey); Type("sei", 60); });
            Check("concordância sugerida", "vi dos jogos novos", () => { Type("vi do jogos ", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("novos", 60); });
            Check("adjetivo sugerido", "ela está cansada", () => { Type("ela está ".Replace("está", "esta"), 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("cansado ", 60); Thread.Sleep(900); Press(Keys.Tab); });
            Check("letra roubada sugerida", "como por exemplo ok", () => { Type("como pore xemplo ", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("ok", 60); });
            Check("retroativa sugerida", "vou às 12:00 sim", () => { Type("vou as 12:00", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type(" sim", 60); });
            Check("Tab aceita, com espaço automático", "eu você falei", () => { Type("eu voce ", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("falei", 60); });
            Check("vírgula sem espaço", "eu você, sim", () => { Type("eu voce ", 60); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type(", sim", 60); });
            Check("voltar com as setas", "eu quando vou", () =>
            {
                Type("eu qundpo vou", 60);
                for (int i = 0; i < 6; i++) Press(Keys.Left);
                Thread.Sleep(1200);
                Press(Keys.D1, Keys.ControlKey);
            });

            Check("selecionar com o teclado", "eu quando vou", () =>
            {
                Type("eu qundpo vou", 60);
                for (int i = 0; i < 4; i++) Press(Keys.Left);
                Press(Keys.Left, Keys.ControlKey, Keys.ShiftKey);
                Thread.Sleep(1200);
                Press(Keys.D1, Keys.ControlKey);
            });
            Check("duplo clique e adicionar ao dicionário", "eu flurbo vou", () =>
            {
                Type("eu flurbo vou", 60);
                DoubleClick(5);
                Thread.Sleep(1200);
                Press(Keys.D0, Keys.ControlKey);
            });
            if (!File.ReadAllText(Path.Combine(Data, "dicionario.txt")).Contains("flurbo")) { _failures++; Console.WriteLine("FALHOU  flurbo não foi para o dicionário"); }

            // ABNT2, com teclas de acento de verdade
            SetLayout("00010416");
            Check("acentos no ABNT2", "tá não até você à vovô ", () => Type("t´a n~ao at´e voc^e `a vov^o ", 80));
            Check("nenhuma sugestão em palavra certa", "tá\tnão\t", () => { Type("t´a ", 80); Thread.Sleep(900); Press(Keys.Back); Press(Keys.Tab); Type("n~ao ", 80); Thread.Sleep(900); Press(Keys.Back); Press(Keys.Tab); });
            Check("nãoi vira não", "não", () => { Type("n~aoi ", 80); Thread.Sleep(900); Press(Keys.Tab); });
            Check("espaço automático antes de acento", "não é", () => { Type("n~aoi ", 80); Thread.Sleep(900); Press(Keys.Tab); Thread.Sleep(300); Type("´e", 80); });
            SetLayout("00000409");
        }
    }

    // ---------------------------------------------------------------- Corretor

    private sealed class Running(Process process) : IDisposable
    {
        public void Dispose() { process.Kill(); process.WaitForExit(); process.Dispose(); Thread.Sleep(500); }
    }

    private static Running Start(bool autoCorrect, bool capitals, string? shortcuts = null, string rules = "")
    {
        Directory.CreateDirectory(Data);
        foreach (string file in Directory.GetFiles(Data)) File.Delete(file);
        if (shortcuts is not null) File.WriteAllText(Path.Combine(Data, "atalhos.json"), shortcuts);
        string caps = capitals ? "true" : "false";
        File.WriteAllText(Path.Combine(Data, "config.json"),
            $$"""{ "AutoCorrect": {{(autoCorrect ? "true" : "false")}}, "AutoUpdate": false, "CapitalizeSentences": {{caps}}, "CapitalizeLines": {{caps}}, "CapitalizeNames": {{caps}}{{rules}} }""");
        var process = Process.Start(_exe, "--minimizado");
        Thread.Sleep(10_000);
        if (process.HasExited) throw new Exception($"O Corretor fechou sozinho ({process.ExitCode})");
        return new Running(process);
    }

    private static void Check(string name, string expected, Action type)
    {
        // Um clique, como quem começa a escrever ali
        _form.Invoke(() =>
        {
            _box.Clear();
            _form.Activate();
            SetForegroundWindow(_form.Handle);
            _box.Focus();
            var p = _box.PointToScreen(new Point(200, 200));
            SetCursorPos(p.X, p.Y);
        });
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
        Thread.Sleep(500);
        type();
        Thread.Sleep(1500);
        string actual = _form.Invoke(() => _box.Text);
        bool ok = actual == expected;
        if (!ok) _failures++;
        Console.WriteLine(ok ? $"ok      {name}" : $"FALHOU  {name}\n   esperado: {Show(expected)}\n   obtido:   {Show(actual)}");
        Press(Keys.Escape);
    }

    private static void DoubleClick(int character)
    {
        _form.Invoke(() =>
        {
            var p = _box.PointToScreen(_box.GetPositionFromCharIndex(character));
            SetCursorPos(p.X + 2, p.Y + 8);
        });
        for (int i = 0; i < 2; i++) { mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0); Thread.Sleep(60); }
    }

    private static string Show(string s) => $"[{s.Replace("\r\n", "⏎").Replace("\t", "⇥")}]";

    // ---------------------------------------------------------------- teclado

    private static void SetLayout(string id) => _form.Invoke(() =>
    {
        nint layout = LoadKeyboardLayoutW(id, 1);
        ActivateKeyboardLayout(layout, 0);
        Thread.Sleep(200);
    });

    private static void Type(string text, int delay)
    {
        nint layout = GetKeyboardLayout(GetWindowThreadProcessId(_form.Invoke(() => _form.Handle), 0));
        foreach (char c in text)
        {
            if (c == '\n') { Press(Keys.Enter); Thread.Sleep(delay); continue; }
            short key = VkKeyScanExW(c, layout);
            if (key == -1) throw new Exception($"O layout {layout:X} não tem a tecla {c}");
            Keys[] modifiers = (key & 0x100) != 0 ? [Keys.ShiftKey] : [];
            Press((Keys)(key & 0xFF), modifiers);
            Thread.Sleep(delay);
        }
    }

    private static void Press(Keys key, params Keys[] modifiers)
    {
        foreach (var m in modifiers) Send(m, up: false);
        Send(key, up: false);
        Thread.Sleep(8);
        Send(key, up: true);
        foreach (var m in modifiers) Send(m, up: true);
        Thread.Sleep(5);
    }

    private static void Send(Keys key, bool up)
    {
        uint flags = up ? 2u : 0;
        if (key is Keys.Left or Keys.Right) flags |= 1;
        keybd_event((byte)key, (byte)MapVirtualKeyW((uint)key, 0), flags, 0);
    }

    [DllImport("user32")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern short VkKeyScanExW(char c, nint layout);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint LoadKeyboardLayoutW(string id, uint flags);
    [DllImport("user32")] private static extern nint ActivateKeyboardLayout(nint layout, uint flags);
    [DllImport("user32")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, nint pid);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
}
