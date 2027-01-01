namespace Corretor.App;

/// <summary>
/// Reconhece jogos. Neles as teclas são comandos, não texto: "WASD" não é palavra, e uma correção
/// viraria teclas apertadas no meio da partida. Também é onde cada milissegundo de mouse conta.
/// </summary>
internal static class GameDetector
{
    private static readonly string[] Engines = ["UnrealWindow", "UnityWndClass", "GLFW30", "SDL_app", "Valve001", "LWJGL", "CryENGINE"];

    // Ocupam a tela inteira e têm texto de verdade: navegador com F11, área de trabalho, apps da loja
    private static readonly string[] NotGames = ["Chrome_WidgetWin", "MozillaWindowClass", "Progman", "WorkerW", "ApplicationFrameWindow", "Windows.UI.Core", "XamlExplorer", "Shell_"];

    private const int KeepFor = 2000; // ms; um jogo pode entrar em tela cheia depois de aberto
    private static nint _window;
    private static long _checked;
    private static bool _isGame;

    /// <summary>Chamado a cada tecla pela thread do hook: a resposta fica guardada por um instante.</summary>
    public static bool IsGame(nint window)
    {
        long now = Environment.TickCount64;
        if (window == _window && now - _checked < KeepFor) return _isGame;
        (_window, _checked) = (window, now);
        return _isGame = window != 0 && Look(window);
    }

    private static bool Look(nint window)
    {
        string name = Native.ClassName(window);
        if (Engines.Any(name.StartsWith)) return true;
        if (NotGames.Any(name.StartsWith) || Native.IsZoomed(window)) return false;

        // Sem barra de título e cobrindo o monitor inteiro, até por cima da barra de tarefas
        if ((Native.GetWindowLongW(window, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION) return false;
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        return Native.GetWindowRect(window, out var rect)
            && Native.GetMonitorInfoW(Native.MonitorFromWindow(window, 2), ref info)
            && rect.Left <= info.rcMonitor.Left && rect.Top <= info.rcMonitor.Top
            && rect.Right >= info.rcMonitor.Right && rect.Bottom >= info.rcMonitor.Bottom;
    }
}
