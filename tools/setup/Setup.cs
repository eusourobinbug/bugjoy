using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BugJoySetup;

/// <summary>
/// Instalador do BUGjoy: um único .exe com o app embutido (payload.zip). Instala por usuário
/// (sem administrador) em %LOCALAPPDATA%\Programs\BUGjoy, cria os atalhos e registra em
/// "Aplicativos instalados". A mesma exe, copiada como "Desinstalar BUGjoy.exe", desinstala.
/// </summary>
internal static class Setup
{
    internal const string App = "BUGjoy";
    // --test: instalação de teste (outra chave, outro nome de atalho, sem fechar o BUGjoy aberto nem mexer em drivers)
    internal static bool TestMode;
    internal static string UninstKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BUGjoy" + (TestMode ? "-teste" : "");
    internal static string LinkName => TestMode ? "BUGjoy teste.lnk" : "BUGjoy.lnk";
    internal const string UninstallerName = "Desinstalar BUGjoy.exe";
    internal static string Version = "";
    internal static string Temp;
    internal static string SelfPath => Assembly.GetExecutingAssembly().Location;

    [STAThread]
    private static int Main(string[] args)
    {
        Version = ReadText("version.txt").Trim();
        Trace("início " + string.Join(" ", args));
        bool quiet = args.Contains("--quiet");
        TestMode = args.Contains("--test");
        string Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (args.Contains("--uninstall")) return Uninstaller.Run(quiet);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (quiet)
        {
            string err = Installer.Install(Arg("--dir") ?? Installer.DefaultDir(out _), args.Contains("--desktop"), args.Contains("--startmenu"), false, null);
            if (err != null) Console.Error.WriteLine(err);
            return err == null ? 0 : 1;
        }

        using var single = new Mutex(true, "RobinBug.BUGjoy.Setup", out bool first);
        if (!first) return 0;

        Temp = Path.Combine(Path.GetTempPath(), "BUGjoy-setup-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(Temp);
        try
        {
            // Só o necessário para a janela: WebView2 e o visual do app (CSS, fontes, banner).
            using (var z = OpenPayload())
                foreach (var e in z.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (n.EndsWith("/")) continue;
                    if (n.StartsWith("Microsoft.Web.WebView2.") || n == "WebView2Loader.dll" || n == "ui/app.css" || n == "ui/robin-bug.webp" || n.StartsWith("ui/fonts/"))
                    {
                        string dest = Path.Combine(Temp, n.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        e.ExtractToFile(dest, true);
                    }
                }
            File.WriteAllText(Path.Combine(Temp, "setup.html"), ReadText("setup.html"));
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string p = Path.Combine(Temp, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(p) ? Assembly.LoadFrom(p) : null;
            };
            return RunWindow();
        }
        finally
        {
            for (int i = 0; i < 10; i++) { try { Directory.Delete(Temp, true); break; } catch { Thread.Sleep(300); } }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindow()
    {
        SetupWindow.SetLoaderFolder(Temp);
        Trace("webview2: " + SetupWindow.RuntimeAvailable());
        if (!SetupWindow.RuntimeAvailable())
        {
            // Sem o WebView2 do Windows: instalação simples, com caixas de diálogo.
            string dir = Installer.DefaultDir(out bool existing);
            var r = MessageBox.Show($"{(existing ? "Atualizar" : "Instalar")} o BUGjoy {Version} em:\n{dir}\n\nUm ícone será criado na Área de Trabalho.",
                "BUGjoy · por Robin Bug — @eusourobinbug", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (r != DialogResult.OK) return 1;
            string err = Installer.Install(dir, true, true, true, null);
            MessageBox.Show(err ?? "BUGjoy instalado! O ícone está na sua Área de Trabalho.", "BUGjoy", MessageBoxButtons.OK, err == null ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            return err == null ? 0 : 1;
        }
        Trace("abrindo janela");
        try { Application.Run(new SetupWindow()); } catch (Exception e) { Trace("erro: " + e); throw; }
        Trace("janela fechada");
        return 0;
    }

    internal static void Trace(string s) { try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "BUGjoy-instalador.log"), DateTime.Now.ToString("HH:mm:ss ") + s + Environment.NewLine); } catch { } }

    internal static ZipArchive OpenPayload() =>
        new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new InvalidOperationException("Instalador corrompido (sem payload)."), ZipArchiveMode.Read);

    private static string ReadText(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (s == null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    internal static void OpenUrl(string url)
    {
        if (url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    internal static void DarkTitle(IntPtr h) { int on = 1; try { DwmSetWindowAttribute(h, 20, ref on, 4); } catch { } }
}

/// <summary>Janela do instalador: a página setup.html no WebView2, com o mesmo CSS do app.</summary>
internal sealed class SetupWindow : Form
{
    private readonly Microsoft.Web.WebView2.WinForms.WebView2 web = new();
    private readonly JavaScriptSerializer json = new();
    private string dir;
    private bool existing, busy;

    internal static void SetLoaderFolder(string dir) { try { Microsoft.Web.WebView2.Core.CoreWebView2Environment.SetLoaderDllFolderPath(dir); } catch (Exception e) { Setup.Trace("loader: " + e.Message); } }

    internal static bool RuntimeAvailable()
    {
        try { return !string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { return false; }
    }

    internal SetupWindow()
    {
        Text = "Instalar BUGjoy";
        float s = Math.Max(1f, DeviceDpi / 96f);
        ClientSize = new Size((int)(600 * s), (int)Math.Min(760 * s, Screen.PrimaryScreen.WorkingArea.Height - 60));
        MinimumSize = new Size((int)(480 * s), (int)(520 * s));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(7, 9, 15);
        try { Icon = Icon.ExtractAssociatedIcon(Setup.SelfPath); } catch { }
        web.Dock = DockStyle.Fill;
        web.DefaultBackgroundColor = BackColor;
        Controls.Add(web);
        dir = Installer.DefaultDir(out existing);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Setup.DarkTitle(Handle); }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Setup.Temp, "wv"));
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping("setup.bugjoy", Setup.Temp, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.DenyCors);
            core.NewWindowRequested += (_, a) => { a.Handled = true; Setup.OpenUrl(a.Uri); };
            core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith("https://setup.bugjoy/")) { a.Cancel = true; Setup.OpenUrl(a.Uri); } };
            core.WebMessageReceived += (_, a) => OnMessage(a.WebMessageAsJson);
            core.Navigate("https://setup.bugjoy/setup.html");
        }
        catch (Exception ex)
        {
            Setup.Trace("onload: " + ex);
            MessageBox.Show(this, "Não foi possível abrir o instalador: " + ex.Message, "BUGjoy", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private void Post(object o) { try { web.CoreWebView2?.PostWebMessageAsJson(json.Serialize(o)); } catch { } }

    private void OnMessage(string raw)
    {
        var m = json.Deserialize<Dictionary<string, object>>(raw);
        bool B(string k) => m.TryGetValue(k, out var v) && v is bool b && b;
        switch (m.TryGetValue("cmd", out var c) ? c as string : null)
        {
            case "ready":
                Post(new Dictionary<string, object> { ["type"] = "info", ["version"] = Setup.Version, ["dir"] = dir, ["existing"] = existing });
                break;
            case "pick":
                using (var f = new FolderBrowserDialog { Description = "Escolha onde instalar o BUGjoy", SelectedPath = Directory.Exists(dir) ? dir : Path.GetDirectoryName(dir) })
                    if (f.ShowDialog(this) == DialogResult.OK)
                    {
                        string p = f.SelectedPath;
                        if (!string.Equals(Path.GetFileName(p.TrimEnd('\\')), "BUGjoy", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(p, "BUGjoy");
                        dir = p;
                        Post(new Dictionary<string, object> { ["type"] = "dir", ["dir"] = dir });
                    }
                break;
            case "install":
                if (busy) return;
                busy = true;
                bool desktop = B("desktop"), start = B("startmenu"), launch = B("launch");
                Task.Run(() =>
                {
                    string err = Installer.Install(dir, desktop, start, launch,
                        p => BeginInvoke((Action)(() => Post(new Dictionary<string, object> { ["type"] = "progress", ["p"] = p }))));
                    BeginInvoke((Action)(() =>
                    {
                        busy = false;
                        if (err != null) { Post(new Dictionary<string, object> { ["type"] = "error", ["msg"] = err }); return; }
                        Post(new Dictionary<string, object> { ["type"] = "done", ["desktop"] = desktop, ["launched"] = launch });
                    }));
                });
                break;
            case "open":
                Installer.Launch(dir);
                Close();
                break;
            case "close": Close(); break;
            case "url": Setup.OpenUrl(m.TryGetValue("url", out var u) ? u as string : null); break;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        web.Dispose(); // libera a pasta temporária do WebView2
    }
}

internal static class Installer
{
    internal static string DefaultDir(out bool existing)
    {
        existing = false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Setup.UninstKey);
            if (k?.GetValue("InstallLocation") is string d && File.Exists(Path.Combine(d, "BUGjoy.exe"))) { existing = true; return d; }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BUGjoy");
    }

    internal static string Exe(string dir) => Path.Combine(dir, "BUGjoy.exe");

    /// <summary>Instala ou atualiza. Devolve null se deu certo, ou a mensagem de erro.</summary>
    internal static string Install(string dir, bool desktop, bool startMenu, bool launch, Action<int> progress)
    {
        try
        {
            dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(dir);
            CloseRunning();
            progress?.Invoke(3);

            using (var z = Setup.OpenPayload())
            {
                var files = z.Entries.Where(e => !e.FullName.EndsWith("/")).ToList();
                long total = Math.Max(1, files.Sum(e => e.Length)), done = 0;
                string root = dir.TrimEnd('\\') + "\\";
                foreach (var e in files)
                {
                    string dest = Path.GetFullPath(Path.Combine(dir, e.FullName.Replace('/', '\\')));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // nunca fora da pasta
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    for (int tries = 0; ; tries++)
                    {
                        try { e.ExtractToFile(dest, true); break; }
                        catch (IOException) when (tries < 20) { Thread.Sleep(250); }
                    }
                    done += e.Length;
                    progress?.Invoke(3 + (int)(done * 85 / total));
                }
            }

            string exe = Exe(dir);
            string uninstaller = Path.Combine(dir, Setup.UninstallerName);
            if (!string.Equals(Path.GetFullPath(Setup.SelfPath), uninstaller, StringComparison.OrdinalIgnoreCase))
                File.Copy(Setup.SelfPath, uninstaller, true);
            progress?.Invoke(92);

            if (desktop) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Setup.LinkName), exe, dir);
            if (startMenu) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Setup.LinkName), exe, dir);

            // Se o início automático já estava ligado (de outra cópia), passa a apontar para esta.
            using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                if (!Setup.TestMode && run?.GetValue("BUGjoy") != null) run.SetValue("BUGjoy", "\"" + exe + "\" --tray");

            long kb = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024;
            using (var k = Registry.CurrentUser.CreateSubKey(Setup.UninstKey))
            {
                k.SetValue("DisplayName", "BUGjoy");
                k.SetValue("DisplayVersion", Setup.Version);
                k.SetValue("Publisher", "Robin Bug — @eusourobinbug");
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" --uninstall --quiet");
                k.SetValue("URLInfoAbout", "https://www.youtube.com/@eusourobinbug");
                k.SetValue("Comments", "Controles de PS3 e PS4 no PC, com volante por movimento");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
            }
            progress?.Invoke(100);
            if (launch) Launch(dir);
            return null;
        }
        catch (UnauthorizedAccessException) { return "Sem permissão para gravar nessa pasta. Escolha outra (ex.: dentro da sua pasta de usuário)."; }
        catch (Exception e) { return "Não foi possível instalar: " + e.Message; }
    }

    internal static void Launch(string dir)
    {
        try { Process.Start(new ProcessStartInfo(Exe(dir)) { WorkingDirectory = dir, UseShellExecute = true }); } catch { }
    }

    /// <summary>Fecha o BUGjoy aberto (de qualquer pasta), para poder trocar os arquivos.</summary>
    internal static void CloseRunning()
    {
        if (Setup.TestMode) return;
        foreach (var p in Process.GetProcessesByName("BUGjoy"))
        {
            try { p.Kill(); p.WaitForExit(5000); } catch { }
            finally { p.Dispose(); }
        }
    }

    private static void Shortcut(string lnkPath, string target, string workDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
        var t = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(t);
        try
        {
            dynamic sh = shell;
            dynamic lnk = sh.CreateShortcut(lnkPath);
            lnk.TargetPath = target;
            lnk.WorkingDirectory = workDir;
            lnk.IconLocation = target + ",0";
            lnk.Description = "BUGjoy · controles de PS3 e PS4 no PC — por Robin Bug";
            lnk.Save();
            Marshal.FinalReleaseComObject(lnk);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    internal static string ShortcutTarget(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return null;
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        try { dynamic sh = shell; dynamic lnk = sh.CreateShortcut(lnkPath); string t = lnk.TargetPath; Marshal.FinalReleaseComObject(lnk); return t; }
        catch { return null; }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}

internal static class Uninstaller
{
    internal static int Run(bool quiet)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(Setup.SelfPath));
        string exe = Installer.Exe(dir);
        if (!quiet)
        {
            var r = MessageBox.Show(
                "Remover o BUGjoy deste PC?\n\n" +
                "• Seus perfis e ajustes ficam guardados (pasta %APPDATA%\\BUGjoy), caso instale de novo.\n" +
                "• Se o Bluetooth estiver dedicado ao controle ou o modo exclusivo ligado, o BUGjoy devolve tudo ao normal antes (pode pedir permissão do Windows).\n" +
                "• Os drivers (ViGEmBus, HidHide, DsHidMini, BthPS3) continuam instalados; remova-os em Configurações > Aplicativos se quiser.",
                "Desinstalar BUGjoy", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return 1;
        }

        Installer.CloseRunning();
        if (!Setup.TestMode && File.Exists(exe))
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, "--before-uninstall") { UseShellExecute = false, CreateNoWindow = true });
                p?.WaitForExit(150000);
            }
            catch { }
        }

        foreach (var lnk in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Setup.LinkName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Setup.LinkName),
        })
        {
            string t = Installer.ShortcutTarget(lnk);
            if (t != null && string.Equals(Path.GetFullPath(t), exe, StringComparison.OrdinalIgnoreCase)) try { File.Delete(lnk); } catch { }
        }
        try { Registry.CurrentUser.DeleteSubKeyTree(Setup.UninstKey, false); } catch { }

        // Apaga só o que o instalador colocou (lista do próprio pacote), depois as pastas vazias.
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var z = Setup.OpenPayload())
            foreach (var e in z.Entries)
            {
                string path = Path.GetFullPath(Path.Combine(dir, e.FullName.Replace('/', '\\')));
                if (!path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                for (string d = Path.GetDirectoryName(path); d.Length > dir.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
                if (!e.FullName.EndsWith("/")) for (int i = 0; i < 10; i++) { try { if (File.Exists(path)) File.Delete(path); break; } catch { Thread.Sleep(300); } }
            }
        foreach (var d in dirs.OrderByDescending(d => d.Length))
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }

        // O desinstalador não pode apagar a si mesmo enquanto roda: um cmd faz isso logo depois.
        try
        {
            string cmd = $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{Setup.SelfPath}\" & rmdir \"{dir}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }
        catch { }
        if (!quiet) MessageBox.Show("BUGjoy removido. Valeu por usar! — Robin Bug (@eusourobinbug)", "BUGjoy", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }
}
