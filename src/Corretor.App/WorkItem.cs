using Corretor.Core;

namespace Corretor.App;

/// <summary>O que chega à thread de ortografia. Tudo passa pela mesma fila, então nada sai de ordem.</summary>
internal abstract record WorkItem
{
    public sealed record Key(KeyInput Input, nint Window, long Sequence) : WorkItem;
    /// <summary>Shift+Enter: o hook segurou a tecla para a última palavra ser corrigida antes da quebra de linha.</summary>
    public sealed record BeforeNewLine(nint Window) : WorkItem;
    /// <param name="PopupId">De qual janela veio a escolha, para não aplicar em outra palavra.</param>
    public sealed record Accept(int PopupId, int Index) : WorkItem;
    /// <param name="Automatic">Correção sem perguntar: mantém o espaço e pode ser desfeita com Backspace.</param>
    public sealed record Apply(TypedWord Word, string Replacement, bool Automatic) : WorkItem;
    /// <summary>Pôr maiúscula na letra que está nesta posição do que foi digitado.</summary>
    public sealed record Capitalize(long Position) : WorkItem;
    /// <summary>Backspace logo depois de uma correção automática.</summary>
    public sealed record Undo : WorkItem;
    /// <summary>Voltar uma correção automática ao que foi digitado.</summary>
    /// <param name="ByUser">False quando fomos nós que percebemos que era um endereço ou nome de arquivo.</param>
    public sealed record Revert(TypedWord Word, string Original, bool ByUser) : WorkItem;
    public sealed record AddWord(int PopupId) : WorkItem;
    public sealed record Dismiss : WorkItem;
}
