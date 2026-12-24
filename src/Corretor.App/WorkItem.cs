using Corretor.Core;

namespace Corretor.App;

/// <summary>O que chega à thread de ortografia. Tudo passa pela mesma fila, então nada sai de ordem.</summary>
internal abstract record WorkItem
{
    public sealed record Key(KeyInput Input, nint Window) : WorkItem;
    /// <param name="PopupId">De qual janela veio a escolha, para não aplicar em outra palavra.</param>
    public sealed record Accept(int PopupId, int Index) : WorkItem;
    /// <summary>Uma escolha que esperou você terminar de digitar o que já estava na fila.</summary>
    public sealed record Apply(TypedWord Word, string Replacement) : WorkItem;
    public sealed record AddWord(int PopupId) : WorkItem;
    public sealed record Dismiss : WorkItem;
}
