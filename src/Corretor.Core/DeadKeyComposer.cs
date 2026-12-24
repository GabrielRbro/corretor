using System.Text;

namespace Corretor.Core;

/// <summary>
/// Junta tecla morta + letra (´ + a = á).
///
/// Por que não deixar o Windows fazer isso? Porque a API que compõe (ToUnicodeEx) mexe no
/// estado do teclado: se o hook a usasse do jeito normal, "roubaria" o acento do app em que
/// você está digitando. Então só perguntamos qual é a tecla e compomos por conta própria.
/// </summary>
public sealed class DeadKeyComposer
{
    private char? _pending;

    public void Reset() => _pending = null;

    public bool IsPending => _pending is not null;

    /// <summary>Descarta o acento pendente. Retorna false se não havia nenhum.</summary>
    public bool Cancel()
    {
        bool had = _pending is not null;
        _pending = null;
        return had;
    }

    public string PressDead(char dead)
    {
        // Dois acentos seguidos (´´): o Windows escreve os dois.
        if (_pending is { } previous)
        {
            _pending = null;
            return $"{previous}{dead}";
        }

        _pending = dead;
        return "";
    }

    /// <param name="text">
    /// O que o Windows diz que a tecla produz. Dependendo de o app já ter processado o acento ou não,
    /// para ´ + a ele pode responder "a" ou já "á". É preciso reconhecer os dois casos:
    /// somar o acento de novo ao "á" transformaria "tá" em "t´á".
    /// </param>
    public string Press(string text)
    {
        if (_pending is not { } dead) return text;
        _pending = null;
        if (text.Length != 1 || AlreadyComposed(text[0], dead)) return text;
        return Combine(dead, text[0]);
    }

    private static bool AlreadyComposed(char c, char dead) =>
        c == dead || "aeiouycnAEIOUYCN".Any(b => Combine(dead, b) == c.ToString());

    private static string Combine(char dead, char c)
    {
        if (c == ' ') return dead.ToString();

        // Layout US-Internacional: ' também é tecla morta, e ' + c = ç
        char mark;
        string bases;
        switch (dead)
        {
            case '´' or '\'':
                if (c == 'c') return "ç";
                if (c == 'C') return "Ç";
                (mark, bases) = ('\u0301', "aeiouy");
                break;
            case '`': (mark, bases) = ('\u0300', "aeiou"); break;
            case '^': (mark, bases) = ('\u0302', "aeiou"); break;
            case '~': (mark, bases) = ('\u0303', "aon"); break;
            case '¨' or '"': (mark, bases) = ('\u0308', "aeiouy"); break;
            default: return $"{dead}{c}";
        }

        return bases.Contains(char.ToLowerInvariant(c))
            ? $"{c}{mark}".Normalize(NormalizationForm.FormC)
            : $"{dead}{c}"; // não combina: saem os dois, como em 't de don't
    }
}
