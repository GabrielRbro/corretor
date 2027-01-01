using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Corretor.App;

/// <summary>Decide se podemos olhar o que está sendo digitado: nada de senhas nem apps excluídos.</summary>
internal sealed class FocusGuard(Settings settings, IUIAutomation automation)
{
    private const int UIA_ControlTypePropertyId = 30003, UIA_IsPasswordPropertyId = 30019;
    private const int UIA_WindowControlTypeId = 50032, UIA_PaneControlTypeId = 50033;

    /// <param name="app">O nome do processo da janela, sem .exe.</param>
    public bool CanRead(nint window, string app)
    {
        try
        {
            Native.GetWindowThreadProcessId(window, out uint pid);
            if (pid == Environment.ProcessId) return false; // a nossa própria janela
            if (settings.ModeOf(app) == AppMode.Ignore) return false;

            automation.GetFocusedElement(out var element);
            if (element is null) return false;

            element.GetCurrentPropertyValue(UIA_IsPasswordPropertyId, out object isPassword);
            if (isPassword is true) return false;

            // Chrome, Edge e apps Electron só ligam a acessibilidade depois da primeira consulta.
            // Até lá, respondem com a janela inteira, sem dizer se o campo é de senha: melhor não ler.
            if (IsChromium(window))
            {
                element.GetCurrentPropertyValue(UIA_ControlTypePropertyId, out object type);
                if (type is UIA_WindowControlTypeId or UIA_PaneControlTypeId) return false;
            }
            return true;
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException or Win32Exception
                                      or InvalidCastException or NotImplementedException or UnauthorizedAccessException)
        {
            return false; // na dúvida, não lê
        }
    }

    /// <summary>O nome do processo dono da janela, sem .exe. Vazio se ela já fechou.</summary>
    public static string AppOf(nint window)
    {
        try
        {
            Native.GetWindowThreadProcessId(window, out uint pid);
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return ""; }
    }

    private static bool IsChromium(nint window) => Native.ClassName(window).StartsWith("Chrome_WidgetWin");
}
