# Corretor

Corretor ortográfico para qualquer app do Windows, em português e inglês. Toda a correção é local:
nada do que você digita sai do computador. A única conexão que ele faz é perguntar ao GitHub se há
versão nova, e dá para desligar na página Atualizações.

## Rodar

Precisa do SDK do .NET 10 ou mais novo (`dotnet --list-sdks` mostra os instalados).
Só a primeira compilação usa internet, para baixar o pacote WeCantSpell.Hunspell.

```
dotnet run -c Release --project src/Corretor.App
```

A janela de configurações abre e um ícone azul fica ao lado do relógio; fechar a janela não fecha o
programa. Digite em qualquer app: quando uma palavra parecer
errada, as sugestões aparecem ao lado do cursor.

| Para | Faça |
|---|---|
| Aceitar a primeira | `Tab`, logo depois da palavra |
| Escolher uma | clique, ou `Ctrl+1` a `Ctrl+3` |
| Ensinar a palavra | clique em "Adicionar", ou `Ctrl+0` |
| Ignorar | continue digitando, aperte `Esc` ou espere 8 segundos |

A correção deixa o cursor colado na palavra. Se a próxima tecla for uma letra, entra um espaço sozinho;
se for vírgula, ponto ou espaço, não.

Deixou um erro para trás? Clique na palavra, selecione, volte nela com as setas ou apague até encostar nela,
e a sugestão aparece de novo, com a opção de adicionar ao dicionário.

Esses atalhos só são capturados enquanto a sugestão está na tela.

## A janela

- **Geral:** ligar e desligar, só sugerir ou corrigir sozinho, espaço automático, idiomas, abrir com o Windows.
- **Maiúsculas:** automáticas depois de ponto, em linhas novas e em nomes próprios.
- **Atalhos de texto:** `@mail` ou `/mail` vira o seu e-mail; cadastre quantos quiser.
- **Meu dicionário:** suas palavras.
- **O que ele aprendeu:** as correções que você escolheu, as que recusou e o seu jeito de errar.
- **Diário de erros:** desligado de início. Anota as correções que você desfez e as palavras que reescreveu.
- **Regras por app:** só sugerir, corrigir sozinho, ignorar (não lê nada) e corrigir antes do Enter.
- **Atualizações:** versão, consulta e novidades.

Em "Corrigir sozinho", ele só mexe quando tem certeza; na dúvida, continua sugerindo. `Backspace` logo depois
desfaz e mostra a opção de adicionar a palavra ao dicionário. Uma recusa sozinha não muda nada: são precisas
3 para ele passar a só sugerir e 6 para parar de apontar (até 3 a mais se você já tinha aceitado a correção
antes). Cada vez que você deixa a correção passar, uma recusa é descontada.

Tudo fica em `%APPDATA%\Corretor`.

Para gerar um .exe:

```
dotnet publish src/Corretor.App -c Release -o publicado
```

Testes:

```
dotnet run --project tests/Corretor.Tests
```

## Publicar uma versão

1. Aumente `<Version>` em `Directory.Build.props` e escreva o que mudou em `novidades.txt` (a primeira linha é o número da versão).
2. Envie para a `main`. Se todos os testes passarem, o GitHub gera o programa e cria a Release sozinho.

Sem aumentar `<Version>`, nada é publicado. Se um teste falhar, também não: conserte e envie de novo, com o mesmo número.
Para publicar à mão: **Actions → Publicar versão → Run workflow**.

O repositório precisa ser público, porque os programas instalados consultam as Releases sem senha.

A Release sai com três arquivos: `Corretor-Instalador.exe`, para instalar; `Corretor-win-x64.zip`, que as
atualizações baixam; e `versao.json`, que os programas instalados consultam.

O instalador (`instalador/corretor.iss`, Inno Setup) põe o programa em `%LOCALAPPDATA%\Programs\Corretor`, sem
pedir administrador. Daí em diante ele se atualiza: procura versão nova a cada 6 horas, baixa, confere a
impressão digital do arquivo e troca quando você passa 2 minutos sem digitar. Quem roda com `dotnet run` não
recebe atualizações.

## O caminho de uma tecla

1. `InputHook`: o Windows avisa que uma tecla foi pressionada, em qualquer app.
2. `KeyTranslator`: descobre que caractere ela produz no seu layout. `DeadKeyComposer` junta os acentos.
3. Uma fila leva a tecla para outra thread, para nunca atrasar a digitação.
4. `FocusGuard`: descarta se for campo de senha ou app excluído.
5. `TypingBuffer`: junta as teclas. Espaço, pontuação, Enter ou Tab fecham a palavra.
6. `WordExtractor`: tira a pontuação e ignora URLs, e-mails, código e siglas.
7. `SpellEngine`: verifica no seu dicionário, no português e no inglês. Se está errada, calcula a chance de cada correção:
   - quão fácil é errar assim (`EditCost`): acento esquecido custa pouco, tecla vizinha um pouco mais, letra nada a ver muito.
     Os erros que você mais comete custam menos (`TypingHabits`);
   - quanto a palavra combina com a frase (`Grammar`): que palavras costumam vir depois de quais, em conversa e em texto
     escrito (`PhraseModel`), e que tipo de palavra cabe ali (artigo, verbo, plural...);
   - a chance de você ter digitado certo uma palavra que ele não conhece;
   - o que você já escolheu antes para o mesmo erro (`LearnedCorrections`).
   Com 92% de chance ou mais, corrige sozinho; senão, sugere. Quando a palavra seguinte chega, refaz a conta
   (`SpellEngine.Reconsider`) e também desconfia de palavras que existem, mas não cabem ali (`SpellEngine.Doubt`):
   "eu goto muito". Para as confusões mais comuns ("e" ou "é", "a" ou "há", "manda" ou "mandar", "fico" ou "ficou") há um
   classificador para cada uma (`Chooser`), que olha a frase até ali, duas palavras à frente e a pontuação. Antes de tudo, `Rewriter` procura erros na divisão: "pore xemplo", "acham,os".
8. `CaretLocator`: descobre onde está o cursor na tela, e `SuggestionPopup` abre ali.
9. Você escolhe: `TypingBuffer` calcula o que apagar e escrever, e `TextInjector` "digita" a correção.

Quando você clica ou anda com as setas, as teclas não bastam: `CaretTextReader` lê a palavra direto do app.

`Corrector` liga tudo isso, e a pasta `Ui` tem a janela, o ícone e a lista de sugestões. Os passos 5 a 7 ficam em `Corretor.Core`, que não depende do Windows
e é coberto pelos testes. O resto fica em `Corretor.App`.

## Limites atuais

- O contexto só funciona em português. Em "a casa e o carro" ou "ele e ela" ele só sugere o "é", porque os dois cabem.
  "a" no lugar de "há" ou "à" ainda é o caso mais difícil: ele acha pouco mais da metade.
  O adjetivo é sempre só sugerido, porque "os setores público e privado" está certo.
- Letra roubada, espaço a mais e caractere intruso são consertados em pares de palavras vizinhas, no máximo.
  Ponto colado em minúscula ("fim.agora") não é separado, porque pode ser um endereço.
- De cada 10 palavras trocadas por outra que também existe, ele acha umas 5. As outras passam de propósito, para ele
  quase nunca mexer no que está certo.
- Em jogos (tela cheia sem bordas, ou feitos nos motores mais comuns) ele não lê nada. Dá para desligar isso em Geral.
- Depois de 3 minutos sem digitar, ele para de acompanhar o mouse, e clicar em uma palavra errada não mostra a sugestão
  até você voltar a digitar.
- Reencostar em uma palavra depende de o app informar o texto em volta do cursor.
- Palavra fechada com Tab não é corrigida, porque o campo mudou. Com Enter, só nos apps marcados em Regras por app
  (os de conversa já vêm marcados) e quando não há dúvida, porque a mensagem é enviada. Com Shift+Enter é sempre,
  no modo automático.
- WhatsApp e outros abertos no navegador seguem a regra do navegador, não a do app.
- Em apps que não informam onde está o cursor, a janela abre perto do campo ou no canto do app.
- Nomes que também são palavras comuns (Rosa, Natal) não ganham maiúscula sozinhos. Dos compostos, ele conhece
  uma lista (São Paulo, Porto Alegre...), em `SpellEngine`.
- Não vê o que é digitado em janelas abertas como administrador.
- Campos de senha são ignorados quando o app informa ao Windows que o campo é de senha.
  Se algum app seu não informar, adicione-o em Regras por app, como Ignorar.
- Com o diário desligado, nada do que você digita é gravado em disco; só ficam as palavras que você
  adicionar (`dicionario.txt`), os pares errado/certo que você escolher (`aprendizado.txt`)
  e a contagem das letras que você troca (`habitos.txt`, sem palavras), todos em
  `%APPDATA%\Corretor`. Apagar o arquivo apaga o aprendizado.
  O diário, se você ligar, grava também até 5 palavras em volta de cada erro em `diario.txt`.

## Licenças de terceiros

- Dicionário pt-BR (VERO, de Raimundo Moura): LGPLv3 / MPL. Ver `dicionarios/README_pt_BR.txt`.
- Dicionário en-US (SCOWL e outros): ver `dicionarios/README_en_US.txt`.
- WeCantSpell.Hunspell: MPL 1.1 / GPL 2.0 / LGPL 2.1.
- `frequencia_*.txt`: adaptado do projeto FrequencyWords, de Hermit Dave (dados OpenSubtitles 2018),
  CC BY-SA 4.0, completado com o wordfreq, de Robyn Speer (CC BY-SA 4.0; inclui dados do Google Books Ngrams,
  http://books.google.com/ngrams). Filtrado pelos dicionários com `ferramentas/GerarFrequencia`.
- `concordancia.txt` e `adjetivos.txt`: gerados a partir do MorphoBr (Alencar, Rademaker e Cuconato), Apache 2.0,
  com estatísticas dos mesmos corpora abaixo.
- `pares_pt.txt` e `nomes.txt`: extraídos dos corpora Universal Dependencies Bosque, GSD e PetroGold
  (CC BY-SA 4.0) e Porttinari (CC BY 4.0). Distribuído sob CC BY-SA 4.0.
  Todos são gerados por `ferramentas/gerar_contexto.py`.
- `gramatica.txt`: estatísticas dos mesmos corpora, geradas por `ferramentas/gerar_gramatica.py`. CC BY-SA 4.0.
- `frases.bin`: estatísticas dos mesmos corpora, das frases em português do Tatoeba (tatoeba.org, CC BY 2.0 FR, via
  manythings.org/anki) e do Common Voice (Mozilla, CC0), geradas por `ferramentas/gerar_frases.py`. CC BY-SA 4.0.
- `duvidas.bin`: pesos treinados com as mesmas frases por `ferramentas/TreinarDuvidas`. CC BY-SA 4.0.
