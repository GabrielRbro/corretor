namespace Corretor.Core;

public enum KeyKind
{
    /// <summary>Um caractere foi digitado (letra, espaço, pontuação...).</summary>
    Char,
    Backspace,
    Enter,
    Tab,
    /// <summary>O cursor foi para outro lugar do texto: clique, setas, Home, End...</summary>
    Move,
    /// <summary>
    /// Algo mais que nos faz perder a noção de onde o cursor está:
    /// Ctrl+V, atalhos, troca de janela...
    /// </summary>
    Break,
}

public readonly record struct KeyInput(KeyKind Kind, char Char = '\0')
{
    public static KeyInput Of(char c) => new(KeyKind.Char, c);
}
