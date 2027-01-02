using System.Diagnostics;
using System.Text;
using Corretor.Core;

// Testes sem framework, para rodar com um simples: dotnet run --project tests/Corretor.Tests
Console.OutputEncoding = Encoding.UTF8;
int failures = 0, total = 0;

void Equal(string name, string expected, string actual)
{
    total++;
    if (expected == actual) return;
    failures++;
    Console.WriteLine($"FALHOU {name}\n   esperado: {expected}\n   obtido:   {actual}");
}

// '<' = Backspace, '\n' = Enter, '\t' = Tab, '|' = Break (clique, seta...)
string Type(string keys)
{
    var buffer = new TypingBuffer();
    var words = new List<string>();
    foreach (char c in keys)
        foreach (var w in buffer.Process(c switch
                 {
                     '<' => new KeyInput(KeyKind.Backspace),
                     '\n' => new KeyInput(KeyKind.Enter),
                     '\t' => new KeyInput(KeyKind.Tab),
                     '|' => new KeyInput(KeyKind.Break),
                     _ => KeyInput.Of(c),
                 }))
            words.Add(w.StartKnown ? w.Text : "?" + w.Text);
    return string.Join(" ", words);
}

Equal("espaço fecha a palavra", "?ola mundo", Type("ola mundo "));
Equal("palavra aberta não sai", "?ola", Type("ola mun"));
Equal("enter e tab fecham", "?um dois tres", Type("um\ndois\ttres\n"));
Equal("pontuação fecha na hora", "?um dois tres quatro cinco", Type("um, \"dois\" (tres) quatro; cinco."));
Equal("não repete no espaço", "?um dois", Type("um. dois, "));
Equal("apagar a pontuação entrega de novo", "?um ?um", Type("um,<,"));
Equal("mudou depois da pontuação", "?ca ?casa", Type("ca,<sa,"));
Equal("hífen e apóstrofo não fecham", "?guarda-chuva", Type("guarda-chuva d'agua"));
Equal("pontuação sai", "?ola tudo bem", Type("ola, (tudo) bem?! "));
Equal("backspace na palavra", "?casa", Type("caza<<sa "));
Equal("backspace volta à palavra anterior", "?eu caza casa", Type("eu caza <<<sa "));
Equal("clique perde o contexto", "?um ?tres quatro", Type("um dois|tres quatro "));
Equal("backspace além do início", "?bc", Type("a<<<bc "));
Equal("hífen e apóstrofo", "?guarda-chuva d'água don't", Type("guarda-chuva d'água don´t "));
// "google" e "std" fecham no ponto e nos dois-pontos; o que vem depois já é reconhecido como técnico
Equal("ignora técnico", "?veja google std", Type("veja google.com a@b.com C:\\pasta/x abc123 foo_bar std::map "));
Equal("ignora siglas", "?uso", Type("uso HTML "));
Equal("barra fecha a palavra", "?um inteligente", Type("um inteligente/"));
Equal("barra separa duas palavras", "?um inteligente automatico fim", Type("um inteligente/automatico fim "));
Equal("barra técnica", "?veja https", Type("veja /ajuda https://site a/b/c/d "));

string Trigger(string typed) { var b = new TypingBuffer(); foreach (char c in typed) b.Process(KeyInput.Of(c)); return b.CurrentTrigger?.Text ?? "nada"; }
foreach (string pair in "/mail=/mail|oi @mail=@mail|(/tel-2=/tel-2|fulano@mail=nada|site.com/mail=nada|/etc/mail=nada|/=nada|/mail =nada|mail=nada".Split('|'))
    Equal($"atalho em {pair}", pair.Split('=')[1], Trigger(pair.Split('=')[0]));
{
    var all = new Shortcuts(null);
    all.Set("mail", "a@b.com"); all.Set("mail2", "c@d.com"); all.Set("tel", "123");
    Equal("acha atalho", "a@b.com a@b.com nada", $"{all.Find("/mail")?.Text} {all.Find("@MAIL")?.Text} {all.Find("/ma")?.Text ?? "nada"}");
    Equal("completa atalho", "mail mail2", string.Join(" ", all.StartingWith("/ma").Select(x => x.Name)));
    Equal("nome de atalho", "mail nada", $"{Shortcuts.CleanName(" @mail ")} {Shortcuts.CleanName("meu mail") ?? "nada"}");
}

foreach (string line in """
    até as 12:00:às
    das 8h as 10h:às
    As 7:30:Às
    começa as 8 horas:às
    as vezes eu:às
    saiu as pressas:às
    a casa esta fazendo:está
    o café esta muito:está
    não sei se da pra:dá
    isso e muito:é
    entre as 12:00:nada
    entre as 10h e as 12h:nada
    desde as 8h:nada
    para as 14:30:nada
    todas as vezes eu:nada
    as vezes que:nada
    as 12:nada
    as 12 pessoas:nada
    para esta em:nada
    casas 12:00:nada
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    int at = line.LastIndexOf(':');
    Equal($"retroativa: {line[..at]}", line[(at + 1)..], Hindsight.Find(line[..at], closed: true)?.Rights[0] ?? "nada");
}

string Before(string text) { int at = text.LastIndexOf(' ') + 1; return string.Join(" ", WordExtractor.Previous(text, at, 3)); }
Equal("três anteriores", "casas duas as", Before("eu vi as duas casas bonits"));
Equal("frase nova não olha para trás", "ele", Before("as casas. Ele esta"));
string At(string text) { int at = text.IndexOf('|'); return WordExtractor.At(text.Remove(at, 1), at) is { } w ? $"{w.Text}@{w.Position}" : "nada"; }
Equal("encosta no meio", "qundpo@3", At("eu qun|dpo vou"));
Equal("encosta no fim", "qundpo@3", At("eu qundpo| vou"));
Equal("encosta no começo", "qundpo@4", At("eu (|qundpo) vou"));
Equal("não encosta", "nada", At("eu | vou"));
Equal("maiúsculas longas contam", "?ATENÇÃO", Type("ATENÇÃO "));
Equal("texto longo não quebra", "sim", Type(new string('x', 300) + " sim ").Split(' ')[^1]);

// Digita, corrige a primeira palavra fechada e aplica o resultado como o app faria
string Fix(string keys, string replacement, bool keepSpace = false)
{
    var buffer = new TypingBuffer();
    TypedWord? target = null;
    string app = "";
    foreach (char c in keys)
    {
        app = c == '<' ? app[..^1] : app + c;
        foreach (var w in buffer.Process(c switch
                 { '<' => new KeyInput(KeyKind.Backspace), '|' => new KeyInput(KeyKind.Break), _ => KeyInput.Of(c) }))
            target ??= w;
    }
    if (buffer.Plan(target!.Value, replacement, keepSpace) is not { } edit) return "não mexe";
    buffer.Commit(target.Value, replacement, keepSpace);
    app = app[..^edit.Backspaces] + edit.Insert;
    // Uma segunda troca só dá certo se o buffer acompanhou a primeira
    var again = target.Value with { Text = replacement };
    return buffer.Contains(again) ? app : "buffer fora de sincronia";
}
Equal("corrige sem deixar espaço", "você", Fix("voce ", "você"));
Equal("corrige sozinho e mantém o espaço", "você ", Fix("voce ", "você", keepSpace: true));
Equal("corrige com texto depois", "você vai, né", Fix("voce vai, né", "você"));
Equal("corrige com pontuação", "(você)!", Fix("(voce)! ", "você"));
Equal("corrige para mais palavras", "com certeza sim", Fix("concerteza sim", "com certeza"));
Equal("não mexe depois de clique", "não mexe", Fix("voce |", "você"));
Equal("não mexe se a palavra mudou", "não mexe", Fix("voce <<<a ", "você"));
Equal("não mexe se a palavra cresceu", "não mexe", Fix("casa <co", "caza"));
Equal("não mexe com emoji depois", "não mexe", Fix("voce 😀", "você"));
Equal("corrige em texto longo", string.Concat(Enumerable.Repeat("a ", 100)) + "você " + new string('b', 100),
    FixLate(string.Concat(Enumerable.Repeat("a ", 100)), "voce ", new string('b', 100), "você"));
string FixLate(string before, string wrong, string after, string right)
{
    var buffer = new TypingBuffer();
    TypedWord target = default;
    foreach (char c in before) buffer.Process(KeyInput.Of(c));
    foreach (char c in wrong) foreach (var w in buffer.Process(KeyInput.Of(c))) target = w;
    foreach (char c in after) buffer.Process(KeyInput.Of(c));
    var edit = buffer.Plan(target, right, false)!.Value;
    return (before + wrong + after)[..^edit.Backspaces] + edit.Insert;
}

string Compose(string keys)
{
    var c = new DeadKeyComposer();
    return string.Concat(keys.Select(k => "´`^~¨'\"".Contains(k) ? c.PressDead(k) : c.Press(k.ToString())));
}
Equal("acentos", "áàâãüçÉ", Compose("´a`a^a~a¨u'c´E"));
Equal("acento sem combinação", "don't it's ~p", Compose("don't it's ~p"));
Equal("acento + espaço e duplo", "´x ´´", Compose("´ x ´´"));

// O Windows às vezes já entrega a letra acentuada, ou os dois caracteres juntos
string Composed(char dead, string text) { var c = new DeadKeyComposer(); return c.PressDead(dead) + c.Press(text); }
Equal("acento já composto", "á ã ç ´ ~~ 't", string.Join(" ",
    Composed('´', "á"), Composed('~', "ã"), Composed('\'', "ç"), Composed('´', "´"), Composed('~', "~~"), Composed('\'', "'t")));

string temp = Path.Combine(Path.GetTempPath(), $"corretor-{Guid.NewGuid()}.txt");
var personal = new PersonalDictionary(temp);
var clock = Stopwatch.StartNew();
var engine = SpellEngine.Load(Path.Combine(AppContext.BaseDirectory, "dicionarios"), personal, new LearnedCorrections(null));
long loadMs = clock.ElapsedMilliseconds;

foreach (string ok in "você não também coração guarda-chuva fazê-lo d'água estávamos Brasil the receive don't computer it's".Split(' '))
    Equal($"aceita {ok}", "True", engine.Check(ok).ToString());
foreach (string bad in "voce nao tambem coraçao excessao recieve teh concerteza".Split(' '))
    Equal($"recusa {bad}", "False", engine.Check(bad).ToString());

void First(string wrong, string right) => Equal($"1ª sugestão de {wrong}", right, engine.Suggest(wrong).FirstOrDefault() ?? "");
foreach (string w in "eu gosto muito de escrever aqui".Split(' ')) engine.Check(w);
Equal("detecta português", "Portuguese", engine.CurrentLanguage.ToString());
First("voce", "você"); First("guardachuva", "guarda-chuva"); First("nao", "não"); First("tambem", "também"); First("excessao", "exceção"); First("cachoro", "cachorro");
First("Excessao", "Exceção"); First("concerteza", "com certeza"); First("derrepente", "de repente"); First("caxorro", "cachorro"); First("almoso", "almoço");
foreach (string ok in "tá tô né pra pro tava cê aí site design esta pais mouse ok".Split(' '))
    Equal($"em português, aceita {ok}", "True", engine.Check(ok).ToString());
foreach (string pair in "to:tô ta:tá so:só ate:até Ta:Tá mes:mês area:área audio:áudio video:vídeo oque:o_que".Split(' '))
{
    string[] p = pair.Replace('_', ' ').Split(':');
    Equal($"em português, recusa {p[0]}", $"False {p[1]}", $"{engine.Check(p[0])} {string.Join("|", engine.Suggest(p[0]))}");
}
foreach (string w in "go code index master".Split(' ')) Equal($"não acentua {w}", "", string.Join("|", engine.Suggest(w)));
engine.Check("have"); engine.Check("friends"); engine.Check("should"); engine.Check("with");
foreach (string w in "voce nao tambem ninguem".Split(' ')) engine.Check(w);
Equal("português sem acento conta como português", "Portuguese", engine.CurrentLanguage.ToString());
foreach (string w in "this is something that should work with friends".Split(' ')) engine.Check(w);
Equal("detecta inglês", "English", engine.CurrentLanguage.ToString());
foreach (string ok in "to so video area ate".Split(' ')) Equal($"em inglês, aceita {ok}", "True", engine.Check(ok).ToString());
First("recieve", "receive"); First("teh", "the"); First("becuase", "because");

Equal("palavra própria antes", "False", engine.Check("zapzorp").ToString());
Equal("adiciona", "True", personal.Add("zapzorp").ToString());
Equal("não duplica", "False", personal.Add("ZapZorp").ToString());
Equal("palavra própria depois", "True", engine.Check("Zapzorp").ToString());
First("zapzorb", "zapzorp");
personal.Remove(["zapzorp"]);
Equal("remove", "False True", $"{personal.Contains("zapzorp")} {File.ReadAllText(temp).StartsWith('#')}");
File.AppendAllText(temp, "flurbo");
Equal("percebe edição à mão", "True", engine.Check("flurbo").ToString());
personal.Add("blorf");
Equal("arquivo sem quebra no fim", "True", (engine.Check("flurbo") && engine.Check("blorf")).ToString());
File.Delete(temp);

// Erros de digitação de verdade: "errado:certo"
string pairs = """
    asm:mas ams:mas nãoi:não nãp:não qundpo:quando qaundo:quando quadno:quando qunado:quando qndo:quando vpcê:você
    vcoê:você voê:você tmabém:também tambme:também precsio:preciso rpeciso:preciso fazre:fazer dizre:dizer
    aogra:agora agroa:agora issso:isso iso:isso muiot:muito miuto:muito mutio:muito proque:porque pqoue:porque
    entçao:então entao:então coias:coisa cosia:coisa trabalaho:trabalho trablaho:trabalho obrigdo:obrigado
    obriagdo:obrigado porblema:problema probelma:problema aplciativo:aplicativo sugestao:sugestão correçao:correção
    correcao:correção palabra:palavra palvara:palavra escrevre:escrever funicona:funciona funcinoando:funcionando
    semrpe:sempre depios:depois antse:antes aind:ainda anida:ainda tempp:tempo temnpo:tempo amnha:amanhã
    caxorro:cachorro ancioso:ansioso pesquiza:pesquisa fasso:faço xave:chave conciencia:consciência nois:nós
    serie:série amanha:amanhã memoria:memória utilziado:utilizado escrivei:escrevi pdoe:pode qeu:que uqe:que
    """;
foreach (string w in "eu gosto muito de escrever aqui não você".Split(' ')) engine.Check(w);
var tests = pairs.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(':')).ToList();
int first = 0, listed = 0;
foreach (var t in tests)
{
    var found = engine.FindMistake(t[0])?.Suggestions ?? [];
    if (found.FirstOrDefault() == t[1]) first++;
    else Console.WriteLine($"  {t[0]}: queria {t[1]}, veio [{string.Join(", ", found)}]{(engine.Check(t[0]) ? " (aceita)" : "")}");
    if (found.Contains(t[1])) listed++;
}
Console.WriteLine($"Erros reais: certo na 1ª sugestão em {first} de {tests.Count}, na lista em {listed}.");
Equal("acerta 90% de primeira", "True", (first >= tests.Count * 0.9).ToString());

// Texto certo não pode ser marcado
string clean = """
    cara tá aparecendo agora mas ainda tem uns bugs por exemplo se eu digitar uma palavra e ele detecta que tá errada
    só que não corrigir e continuar digitando ele fica mostrando as sugestões né aí eu tô indo pra casa do gabriel
    oq vc acha tbm kkkk rsrs hahaha siiim blz a gente vê isso amanhã às três da tarde será que dá pra você vir
    está lá em são paulo com o joão e a maria comprando pão café açúcar maçã limão e guarda-chuva
    não sei se já é hora de ir embora porque a reunião começa às oito e ninguém avisou o pessoal do escritório
    o código do site tá no github e o deploy foi feito ontem pelo pessoal de design no notebook novo
    """;
var wrong = clean.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Distinct()
    .Where(w => w.Length > 1).Select(w => (w, engine.FindMistake(w))).Where(x => x.Item2 is not null).ToList();
Equal("não marca texto certo", "", string.Join(" ", wrong.Select(x => $"{x.w}→{x.Item2!.Suggestions.FirstOrDefault()}")));

// Contexto: "palavras antes errada:certa"
foreach (string line in """
    as casas bonits:bonitas
    os carros bonits:bonitos
    uma conquista sofrid:sofrida
    um dia cansativ:cansativo
    ele esta:está
    você não esta:está
    o pais:país
    os menino:meninos
    das pessoa:pessoas
    eles tem:têm
    fazer uma analise:análise
    não me da:dá
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    string[] p = line.Split(':');
    int at = p[0].LastIndexOf(' ') + 1;
    Equal(p[0], p[1], engine.FindMistake(p[0][at..], WordExtractor.Previous(p[0], at, 3))?.Suggestions.FirstOrDefault() ?? "nada");
}
foreach (string ok in "para esta|meus pais|o preço da|ele tem|a gente analise|os dois não|as três|eu vi os|só para as vezes|os lápis".Split('|'))
{
    int at = ok.LastIndexOf(' ') + 1;
    Equal($"contexto aceita {ok}", "", string.Join("|", engine.FindMistake(ok[at..], WordExtractor.Previous(ok, at, 3))?.Suggestions ?? []));
}
foreach (string pair in "VocÊ:Você NÃo:Não vocÊ:você vOCÊ:você CasA:Casa VocE:Você WhatsApp: iPhone: GitHub: PCs: minhaVariavel: YouTube: ATENÇÃO: Brasil:".Split(' '))
    Equal($"maiúsculas em {pair.Split(':')[0]}", pair.Split(':')[1], engine.FindMistake(pair.Split(':')[0])?.Suggestions.FirstOrDefault() ?? "");
Equal("barra: vê o erro da segunda", "automático", engine.FindMistake("automatico")?.Suggestions.FirstOrDefault() ?? "");

// Maiúsculas. '>' marca a palavra; o texto antes dela decide
foreach (string line in """
    fim. >Sentence
    certo? >Sentence
    boa!!! >Sentence
    ele disse "oi." >Sentence
    em 2024. (>Sentence
    fim.>None
    o Sr. >None
    p. ex. >None
    J. >None
    bom... >None
    casa, >None
    uma >None
    ⏎>Line
    fim⏎  >Line
    oi⏎- >Line
    ⏎">Line
    ⇥>None
    >Unknown
    """.Split('\n', StringSplitOptions.RemoveEmptyEntries))
{
    string text = line.TrimEnd('\r').Replace('⏎', '\n').Replace('⇥', '\t');
    int at = text.LastIndexOf('>');
    Equal($"começo: {line.Trim()}", text[(at + 1)..], SentenceStart.At(text[..at], at).ToString());
}
{
    var buffer = new TypingBuffer();
    foreach (char c in "fim. ol") buffer.Process(KeyInput.Of(c));
    long position = buffer.CurrentPosition;
    buffer.Process(KeyInput.Of('a'));
    var edit = buffer.PlanCapital(position)!.Value;
    buffer.CommitCapital(position);
    Equal("maiúscula com texto depois", "3 Ola", $"{edit.Backspaces} {edit.Insert}");
    buffer.Process(KeyInput.Of(' '));
    var late = buffer.Plan(new TypedWord("ola", true, position), "olá", keepSpace: true)!.Value;
    Equal("correção depois da maiúscula", "2 á ", $"{late.Backspaces} {late.Insert}");
    Equal("maiúscula entra no buffer", "True", (buffer.PlanCapital(position) is null && buffer.Contains(new TypedWord("Ola", true, position))).ToString());
}
foreach (string line in "moro em são paulo :São Paulo|em sao paulo :São Paulo|São paulo :São Paulo|isso paulo :nada|são  paulo :nada|no rio grande do sul :Rio Grande do Sul".Split('|'))
{
    string[] p = line.Split(':');
    var buffer = new TypingBuffer();
    TypedWord last = default;
    foreach (char c in p[0]) foreach (var w in buffer.Process(KeyInput.Of(c))) last = w;
    Equal($"composto em {p[0]}", p[1], SpellEngine.Compounds.FirstOrDefault(n => buffer.Phrase(last, n) is not null) ?? "nada");
}
personal.Add("Supabase"); personal.Add("MDA");
foreach (string pair in "gabriel:Gabriel canadá:Canadá whatsapp:WhatsApp supabase:Supabase mda:MDA londres:Londres Gabriel: rosa: ali: casa: mark: vitória: flurbo: los: will: brasil:Brasil maria:Maria joão:João curitiba:Curitiba porto: pato: mano: janeiro: português:".Split(' '))
    Equal($"nome {pair}", pair.Split(':')[1], engine.NameCase(pair.Split(':')[0]) ?? "");
engine.Refuse("londres");
Equal("nome recusado uma vez", "Londres", engine.NameCase("londres") ?? "");
engine.Refuse("londres"); engine.Refuse("londres");
Equal("nome recusado", "", engine.NameCase("londres") ?? "");
Equal("erro em começo de frase", "Quando True", engine.FindMistake("Qaundo", [], 3, startsSentence: true) is { } atStart ? $"{atStart.Suggestions[0]} {atStart.IsSure}" : "nada");
Equal("curitiba está certo", "True", (engine.FindMistake("curitiba") is null).ToString());
Equal("nome em começo de frase", "True", (engine.FindMistake("Kowalczyk", [], 3, startsSentence: true) is null).ToString());
Equal("palavra certa em começo de frase", "True", (engine.FindMistake("Hoje", [], 3, startsSentence: true) is null).ToString());

// Concordância com o que vem depois. "!" = corrige sozinho, "?" = só sugere
foreach (string line in """
    do jogos:dos!
    Do jogos:Dos!
    no casa:na!
    uma problema:um!
    um pessoa:uma!
    dos pessoas:das!
    meu amigos:meus!
    o jogos:os!
    essa jogo:esse!
    pelo ruas:pelas!
    da jogos:dos dá?
    isso da medo:do dá?
    do jogo:nada
    dos jogos:nada
    a jogos:nada
    o camisa:nada
    o segurança:nada
    ele o casa:nada
    o lápis:nada
    do gabriel:nada
    o que:nada
    um dos:nada
    mil e uma coisas:nada
    amigos e uma problema:um!
    nosso pais:nada
    um porta:nada
    à sábado:a ao?
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    string[] p = line.Split(':');
    var fix = engine.InHindsight(p[0], closed: true);
    Equal($"concordância: {p[0]}", p[1], fix is null ? "nada" : string.Join(" ", fix.Rights) + (fix.IsSure ? "!" : "?"));
}
foreach (string line in """
    os jogo:jogos?
    dos jogo:jogos!
    os menino:meninos!
    os jogos novo:novos?
    ela está cansado:cansada?
    ela está muito cansado:cansada?
    eles estão pronto:prontos?
    a casa é bonito:bonita?
    as meninas bonito:bonitas?
    os jogos novos:nada
    ela está cansada:nada
    o preço das casas alto:nada
    a entrada é proibido:nada
    a casa é grande:nada
    não os compra:nada
    eu os jogo:nada
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    string[] p = line.Split(':');
    int at = p[0].LastIndexOf(' ') + 1;
    var found = engine.FindMistake(p[0][at..], WordExtractor.Previous(p[0], at, 3));
    Equal($"concordância: {p[0]}", p[1], found is null ? "nada" : found.Suggestions[0] + (found.IsSure ? "!" : "?"));
}
// Divisão errada entre as palavras e caracteres intrusos
foreach (string line in """
    como pore xemplo:por exemplo!
    isso pore nquanto:por enquanto!
    agor aeu:agora eu!
    par aele:para ele!
    eu e uachei:eu achei!
    muit obom:muito bom!
    vocêc ozinhou:você cozinhou!
    exem plo:exemplo!
    nós acham,os:achamos, acham, os!
    eles acham,os jogos:acham, os, achamos!
    sim,mas:sim, mas!
    aca,bou:acabou!
    v0cê:você!
    por exemplo:nada
    a casa:nada
    a nao:nada
    e voce:nada
    o joao:nada
    ja sao:nada
    se nao:nada
    voce sai:nada
    de verao:nada
    uol.com:nada
    fim.agora:nada
    foto.jpg:nada
    a/b,c:nada
    SO,MA:nada
    o Zanoni foi:nada
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    int at = line.IndexOf(':');
    var fix = engine.FixSpacing(line[..at]);
    Equal($"divisão: {line[..at]}", line[(at + 1)..], fix is null ? "nada" : string.Join(", ", fix.Rights) + (fix.IsSure ? "!" : "?"));
}
// Palavras certas no lugar errado
foreach (string line in """
    ele esta aqui:está
    eu quero mas café:mais
    eu goto muito:gosto
    todo mudo sabe:mundo
    quanto mas melhor:mais
    fui la ontem:lá
    vou compra pão:comprar
    melhor eu sai agora:sair
    vou pra casa:nada
    a gente vai sair:nada
    tu vai no mercado:nada
    fala pro Gabriel:nada
    tu tá aqui:nada
    eu preciso de um tempo:nada
    casa da minha mãe:nada
    isso e bom:é
    preciso de mas tempo:mais
    é mas bonito:mais
    moro no pais inteiro:país
    bonito mas caro:nada
    isso e aquilo:nada
    isso e muito bom:é
    dois pais presentes:nada
    não quero mais nada:nada
    pai e mãe:nada
    pode manda a:mandar
    quero casa nova:nada
    ele manda a:nada
    esta casa:nada
    quero mais café:nada
    gosto mas não:nada
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    int at = line.IndexOf(':');
    Equal($"parecidas: {line[..at]}", line[(at + 1)..], engine.InHindsight(line[..at], closed: true) is { IsSure: true } f ? f.Rights[0] : "nada");
}
// Dois erros juntos, e o acento que não conta contra
foreach (string line in """
    possivecl:possível!
    informacaop:informação!
    conseguiirr:conseguir!
    suino:suíno!
    comocao:comoção!
    delacao:delação!
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    string[] p = line.Split(':');
    var m = engine.FindMistake(p[0]);
    Equal($"dois erros: {p[0]}", p[1], m is null ? "nada" : m.Suggestions.FirstOrDefault() + (m.IsSure ? "!" : "?"));
}
Equal("o contexto descartou a mais parecida: na dúvida, só sugere", "False", engine.FindMistake("horaio")?.IsSure.ToString() ?? "nada");

Equal("nãosei", "não sei True", engine.FindMistake("nãosei", ["mas"]) is { } ns ? $"{ns.Suggestions[0]} {ns.IsSure}" : "nada");

// A palavra seguinte desempata
Equal("desempate: amanhca eu", "amanhã", engine.Reconsider("amanhca", ["eu"], "eu") ?? "nada");
Equal("desempate: maiúscula", "Amanhã", engine.Reconsider("Amanhca", ["eu"], "eu") ?? "nada");
Equal("desempate: o horaio de", "horário", engine.Reconsider("horaio", ["o"], "de") ?? "nada");
Equal("desempate: o funcionarop da", "funcionário", engine.Reconsider("funcionarop", ["o"], "da") ?? "nada");
Equal("desempate: seguinte com erro claro", "horário", engine.Reconsider("horaio", ["o"], "voce") ?? "nada");
Equal("desempate: seguinte desconhecida", "nada", engine.Reconsider("amanhca", ["eu"], "zapzorp") ?? "nada");
Equal("desempate: palavra certa não muda", "nada", engine.Reconsider("casa", ["a"], "eu") ?? "nada");

// O jeito de errar
string Errors(string typed, string right) => string.Join(" ", EditCost.Errors(typed, right).Select(e => $"{e.Kind}:{e.Typed}{e.Wanted}"));
Equal("erros: letra a mais, sem contar o acento", "Extra:cc", Errors("possivecl", "possível"));
Equal("erros: fora de ordem", "Swapped:au", Errors("qaundo", "quando"));
Equal("erros: faltando", "Missing:ee", Errors("tmpo", "tempo"));
Equal("erros: tecla vizinha", "Replaced:po", Errors("obrigadp", "obrigado"));
Equal("erros: só acento", "", Errors("nao", "não"));
string habitsPath = Path.Combine(Path.GetTempPath(), $"habitos-{Guid.NewGuid()}.txt");
var habits = new TypingHabits(habitsPath);
double usual = EditCost.Between("possivecl", "possível", habits);
for (int i = 0; i < 2; i++) habits.Add("possivecl", "possível");
Equal("duas vezes não é hábito", "True", (EditCost.Between("possivecl", "possível", habits) == usual).ToString());
for (int i = 0; i < 8; i++) habits.Add("possivecl", "possível");
double now = EditCost.Between("possivecl", "possível", habits);
Equal("hábito custa menos, mas não vira de graça", "True", (now < usual && now > usual * 0.5).ToString());
Equal("outros erros não mudam", "True", (EditCost.Between("possivezl", "possível", habits) == EditCost.Between("possivezl", "possível")).ToString());
Equal("arquivo só tem letras e contagem", "Extra c c 10", string.Join("|", File.ReadAllLines(habitsPath)));
Equal("hábito volta do arquivo", now.ToString(), EditCost.Between("possivecl", "possível", new TypingHabits(habitsPath)).ToString());
habits.Clear();
Equal("esquecer hábitos", usual.ToString(), EditCost.Between("possivecl", "possível", habits).ToString());
File.Delete(habitsPath);

// O app demorou a responder: a primeira palavra continua sendo a primeira
foreach (var (before, typed, at) in new[] { ("e", "e", 0), ("", "e", 0), ("eu fal", "eu fal", 0), ("eu fa", "eu falei", 0), ("oi. eu f", "eu f", 4), ("oi. ", "eu f", 4), ("ola e", "e", 4), ("ola eu", "eu", 4), ("abc", "c", 0) })
    Equal($"começo da palavra em [{before}] + [{typed}]", at.ToString(), SentenceStart.WordTyped(before, typed).ToString());

// Diário: palavras reescritas à mão
var rewrites = new Rewrites();
string Rewrite(long at, string text) => rewrites.Finish(new TypedWord(text, true, at)) is { } r ? $"{r.Typed}>{r.Left}" : "nada";
Equal("palavra nova não é conserto", "nada", Rewrite(0, "sstema"));
rewrites.Changed(new TypedWord("sstema", true, 0), "sistema");
Equal("depois da troca, as posições acompanham", "nada", Rewrite(8, "novo"));
Equal("trocou a nossa correção", "sstema>sistema", Rewrite(0, "sistemas"));
Equal("a mesma palavra de novo não conta", "nada", Rewrite(0, "sistemas"));
Equal("mudou de ideia não conta", "nada", Rewrite(0, "abacaxi"));
Equal("só a maiúscula não conta", "nada", Rewrite(0, "Abacaxi"));
rewrites.Changed(new TypedWord("Abacaxi", true, 0), "por exemplo");
Equal("divisão em duas não conta", "nada", Rewrite(0, "abacaxis"));
Equal("contexto do diário", "vou no [sistema] novo hoje", ErrorDiary.Around(["no", "vou"], "sistema", " novo, hoje mesmo".Replace(",", "")));
Equal("contexto esconde números e endereços", "… é [meu] … …", ErrorDiary.Around(["é", "99123"], "meu", " fulano@x.com site.com ok"));
string diaryPath = Path.Combine(Path.GetTempPath(), $"diario-{Guid.NewGuid()}.txt");
var diary = new ErrorDiary(diaryPath);
diary.Add(new(DiaryKind.Undone, "nao", "não", "nao", "a [nao] sei"));
diary.Add(new(DiaryKind.Rewritten, "sstema", "sistema", "sistemas", "os [sistemas]"));
Equal("diário volta do arquivo", "Rewritten Undone", string.Join(" ", new ErrorDiary(diaryPath).All.Select(e => e.Kind)));
Equal("diário em texto", "nao  →  não, e você desfez   (a [nao] sei)", ErrorDiary.ToText([diary.All[1]]));
diary.Remove(diary.All);
Equal("apagar o diário apaga o arquivo", "False", File.Exists(diaryPath).ToString());

// Quem não põe acento em nada também não pôs no "é"; quem põe sempre quis dizer "e" mesmo
foreach (string w in "nao voce ja tambem".Split(' ')) engine.FindMistake(w);
Equal("sem acentos: esse jogo e muito", "é", engine.InHindsight("esse jogo e muito", closed: true) is { IsSure: true } drop ? drop.Rights[0] : "nada");
Equal("sem acentos: pai e mãe", "nada", engine.InHindsight("pai e mãe", closed: true)?.Rights[0] ?? "nada");

// Nomes próprios não passam na frente de palavra comum
foreach (var (typed, right) in new[] { ("eltras", "letras"), ("letars", "letras"), ("lertas", "letras"), ("nechia", "enchia") })
    Equal($"ordem trocada: {typed}", "True", (engine.FindMistake(typed)?.Suggestions.Take(2).Contains(right) ?? false).ToString());
Equal("ordem trocada com contexto", "letras True", engine.FindMistake("eltras", ["as"]) is { } tr ? $"{tr.Suggestions[0]} {tr.IsSure}" : "nada");
Equal("um erro só vale mais que dois", "letras", engine.FindMistake("eltras")?.Suggestions[0] ?? "nada");
// Pontuação e espaços
foreach (var (text, right) in new[]
{
    ("oi ,", "oi,"), ("oi  ,", "oi,"), ("10 ,", "10,"), ("(sim) ,", "(sim),"), ("sério ?", "sério?"), ("para !", "para!"), ("quê? !", "quê?!"),
    ("casa,,", "casa,"), ("casa, ,", "casa,"), ("casa ,,", "casa,"), ("fim . ", "fim. "), ("fim.. ", "fim. "), ("oi  tudo ", "oi tudo "), ("oi,  tudo bem,", "oi,  tudo bem,"),
    ("oi,  tudo ", "oi, tudo "), ("fim.  Agora ", "fim. Agora "), ("oi   tudo.", "oi tudo."),
    // estes estão certos ou são de propósito
    ("oi,", "-"), (" ,", "-"), ("oi\n ,", "-"), ("oi     ,", "-"), ("a - ,", "-"), ("quê??", "-"), ("nossa!!", "-"), ("bom... ", "-"), ("fim .", "-"), ("usa .net ", "-"),
    ("oi :", "-"), ("oi ;", "-"), ("nome      valor ", "-"), ("  recuo ", "-"), ("1.. ", "-"), ("\n  item ", "-"),
})
{
    string got = Punctuation.Find(text) is { } fix ? text[..fix.Index] + fix.Right + text[(fix.Index + fix.Typed.Length)..] : "-";
    Equal($"pontuação: [{text}]", right == text ? "-" : right, got);
}
var loose = new TypingBuffer();
foreach (char c in "oi,  tudo ") loose.Process(KeyInput.Of(c));
Equal("espaço no meio do texto pode ser trocado", "True", loose.Contains(new TypedWord("  ", true, 3)).ToString());
// A frase decide entre formas que existem
foreach (string line in """
    a casa dela e linda:é
    o cachorro e o gato:nada
    nao sei se isso e verdade:é
    meu irmão e minha irmã:nada
    ela fico braba comigo:ficou
    eu fico feliz:nada
    quero fala com ela:falar
    a gente fala com ela:nada
    faz tempo que ela não me liga:nada
    """.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
{
    int at = line.IndexOf(':');
    string found = "nada";
    for (int i = 1; i <= at; i++)
        if ((i == at || line[i] == ' ') && engine.InHindsight(line[..i], closed: true) is { IsSure: true } f) { found = f.Rights[0]; break; }
    Equal($"frase: {line[..at]}", line[(at + 1)..], found);
}
Equal("fim da pergunta: onde você esta?", "está", engine.InHindsight("onde você esta", closed: true, '?') is { IsSure: true } q1 ? q1.Rights[0] : "nada");

// Uma opção só: corrige sozinho
foreach (string sure in "porexemplo derepente comcerteza abordagm suficientimente".Split(' ')) Equal($"única opção: {sure}", "corrige", engine.FindMistake(sure) is { } m ? (m.IsSure ? "corrige" : "sugere " + string.Join(", ", m.Suggestions)) : "ignora");
Equal("nome não vira duas palavras", "False", (engine.FindMistake("Jair", startsSentence: true)?.IsSure ?? false).ToString());

for (int i = 0; i < 6; i++) engine.Refuse("do jogos");
Equal("recusar vale só para o par", "nada dos", $"{engine.InHindsight("do jogos", true)?.Rights[0] ?? "nada"} {engine.InHindsight("do amigos", true)?.Rights[0] ?? "nada"}");
engine.ForgetRefusals("do jogos");

Equal("nome desconhecido passa", "True", (engine.FindMistake("Kowalczyk") is null).ToString());
Equal("maiúscula com erro claro não passa", "Você", engine.FindMistake("Voce")?.Suggestions.FirstOrDefault() ?? "");
First("asm", "mas"); First("nãoi", "não"); First("qundpo", "quando");
// Correção automática: só com certeza
foreach (string sure in "joao pao canada voce nao ja tambem ta VocÊ qaundo concerteza".Split(' ')) Equal($"certeza em {sure}", "True", engine.FindMistake(sure)?.IsSure.ToString() ?? "nem apontou");
foreach (string unsure in "bonits asm zapzorp".Split(' ')) Equal($"dúvida em {unsure}", "False", engine.FindMistake(unsure)?.IsSure.ToString() ?? "nem apontou");
string State(string word) => engine.FindMistake(word) is { } m ? (m.IsSure ? "corrige" : "sugere") : "ignora";
string Refuse(string word, int times) { for (int i = 0; i < times; i++) engine.Refuse(word); return State(word); }
Equal("2 recusas: ainda corrige", "corrige", Refuse("voce", 2));
Equal("3 recusas: só sugere", "sugere", Refuse("voce", 1));
engine.Keep("voce");
Equal("deixou passar: volta a corrigir", "corrige", State("voce"));
Equal("6 recusas: ignora", "ignora", Refuse("voce", 4));
for (int i = 0; i < 7; i++) engine.Learn("nao", "não");
Equal("aceita 7 vezes: 5 recusas não bastam", "corrige", Refuse("nao", 5));
Equal("aceita 7 vezes: 6 bastam", "sugere", Refuse("nao", 1));
engine.ForgetRefusals("nao"); engine.ForgetRefusals("voce");
Equal("esquece recusas", "corrige corrige", $"{State("nao")} {State("voce")}");

engine.UseEnglish = false;
Equal("inglês desligado", "False True", $"{engine.Check("friendship")} {engine.Check("amizade")}");
engine.UseEnglish = true;

engine.Learn("asm", "as"); engine.Learn("asm", "as");
First("asm", "as");

clock.Restart();
string[] typos = ["ancioso", "fasso", "nois", "pesquiza", "naum", "voce", "excessao", "recieve", "concerteza", "paralelepipdo", "enviromental"];
foreach (string t in typos) Console.WriteLine($"  {t} → {string.Join(", ", engine.Suggest(t))}");
Console.WriteLine($"Dicionários: {loadMs} ms. Sugestões: {clock.ElapsedMilliseconds / typos.Length} ms por palavra. "
    + $"Memória: {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB");
Console.WriteLine($"{total - failures} de {total} testes passaram.");
return failures == 0 ? 0 : 1;
