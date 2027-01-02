using Corretor.Core;

namespace Corretor.App;

/// <summary>O que chega à thread de ortografia. Tudo passa pela mesma fila, então nada sai de ordem.</summary>
internal abstract record WorkItem
{
    public sealed record Key(KeyInput Input, nint Window, long Sequence) : WorkItem;
    /// <summary>O hook segurou o Enter para resolvermos a última palavra antes dele.</summary>
    public sealed record BeforeNewLine(nint Window, NewLine Kind) : WorkItem;
    /// <param name="PopupId">De qual janela veio a escolha, para não aplicar em outra palavra.</param>
    public sealed record Accept(int PopupId, int Index) : WorkItem;
    /// <param name="Automatic">Correção sem perguntar: mantém o espaço e pode ser desfeita com Backspace.</param>
    /// <param name="RefusalKey">Com que nome guardar uma recusa; null para usar a própria palavra.</param>
    /// <param name="Original">O que você digitou, se uma correção anterior já tinha mudado; é para lá que o desfazer volta.</param>
    /// <param name="IsShortcut">Um atalho de texto, não uma correção: não há o que aprender com ele.</param>
    public sealed record Apply(TypedWord Word, string Replacement, bool Automatic, bool IsShortcut = false, bool KeepSpace = false, string? RefusalKey = null, string? Original = null) : WorkItem;
    /// <summary>Pôr maiúscula na letra que está nesta posição do que foi digitado.</summary>
    public sealed record Capitalize(long Position) : WorkItem;
    /// <summary>Backspace logo depois de uma correção automática.</summary>
    public sealed record Undo : WorkItem;
    /// <summary>Voltar uma correção automática ao que foi digitado.</summary>
    /// <param name="ByUser">False quando fomos nós que percebemos que era um endereço ou nome de arquivo.</param>
    public sealed record Revert(TypedWord Word, string Original, bool ByUser, string? RefusalKey = null) : WorkItem;
    /// <summary>A vez de uma correção que ficou esperando você parar de digitar.</summary>
    public sealed record Retry(int Id) : WorkItem;
    public sealed record AddWord(int PopupId) : WorkItem;
    public sealed record Dismiss(bool ByUser = false) : WorkItem;
}

internal enum NewLine
{
    /// <summary>Enter comum: só completa atalhos de texto.</summary>
    Plain,
    /// <summary>Shift+Enter: a linha continua na sua frente, dá para corrigir à vontade.</summary>
    Break,
    /// <summary>Enter em um app de conversa: a mensagem vai embora, então só o que não deixa dúvida.</summary>
    Send,
}
