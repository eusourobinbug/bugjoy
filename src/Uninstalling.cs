using System;
using Microsoft.Win32;

namespace BugJoy;

/// <summary>
/// Chamado pelo desinstalador antes de apagar os arquivos: devolve ao Windows o que o BUGjoy
/// mudou e que deixaria o PC estranho sem ele (controle escondido pelo HidHide, adaptador
/// Bluetooth dedicado, início automático).
/// </summary>
internal static class Uninstalling
{
    internal static int Cleanup()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            k?.DeleteValue("BUGjoy", false);
        }
        catch (Exception e) { Log.Write("Desinstalar (início automático): " + e.Message); }

        bool hidden = false, owned = false;
        try { hidden = HidHide.Installed && HidHide.HiddenList().IndexOf("--dev-hide", StringComparison.OrdinalIgnoreCase) >= 0; } catch { }
        try { owned = BtDongle.Owned() != null; } catch { }
        if (hidden && HidHide.UnhideAll()) hidden = false;
        if (!hidden && !owned) return 0;

        // Uma única permissão de administrador para as duas coisas.
        using var p = Drivers.Elevate("--cleanup-admin");
        if (p == null) return 2;
        p.WaitForExit(120000);
        return p.HasExited ? p.ExitCode : 3;
    }

    /// <summary>Parte que precisa de administrador.</summary>
    internal static int CleanupAdmin()
    {
        int code = 0;
        try { if (HidHide.Installed && !HidHide.UnhideAll()) code = 4; } catch (Exception e) { Log.Write("Desinstalar (HidHide): " + e.Message); code = 4; }
        try
        {
            var owned = BtDongle.Owned();
            if (owned != null && BtDongle.Restore(owned.Instance) != 0) code = 5;
        }
        catch (Exception e) { Log.Write("Desinstalar (Bluetooth): " + e.Message); code = 5; }
        Log.Write("Desinstalar: limpeza concluída (código " + code + ").");
        return code;
    }
}
