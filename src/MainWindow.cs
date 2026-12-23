using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace BugJoy;

internal sealed class MainWindow : Form
{
    private readonly AppConfig config;
    private readonly Engine engine;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(7, 9, 15) };
    private readonly NotifyIcon tray = new();
    private readonly System.Windows.Forms.Timer live = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer installPoll = new() { Interval = 300 };
    private bool ready, quitting;
    private string lastLive;
    private Process installer;
    private string installFile;
    private long installRead;
    private readonly bool startHidden;

    internal MainWindow(AppConfig cfg, bool hidden)
    {
        config = cfg;
        startHidden = hidden;
        Text = "BUGjoy";
        Icon = Icon.ExtractAssociatedIcon(AppInfo.ExePath);
        BackColor = Color.FromArgb(7, 9, 15);
        MinimumSize = new Size(980, 640);
        Size = new Size(1240, 820);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(web);

        engine = new Engine(cfg);
        engine.Notify += msg => BeginInvokeSafe(() => Toast(msg));
        engine.ProfileEdited += p => BeginInvokeSafe(() => { config.Save(); SendConfig(); });
        engine.NeedHide += ids => Task.Run(() => HideDevices(ids, false));

        tray.Icon = Icon;
        tray.Text = "BUGjoy";
        tray.Visible = true;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir BUGjoy", null, (_, _) => ShowWindow());
        menu.Items.Add("Centralizar volante", null, (_, _) => engine.WheelCenter());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Quit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowWindow();

        live.Tick += (_, _) => PushLive();
        installPoll.Tick += (_, _) => PollInstall();
        Load += async (_, _) => await InitWeb();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (startHidden && !IsHandleCreated) { CreateHandle(); value = false; _ = InitWeb(); }
        base.SetVisibleCore(value);
    }

    private bool webStarted;
    private async Task InitWeb()
    {
        if (webStarted) return;
        webStarted = true;
        try
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BUGjoy", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("app.bugjoy", Path.Combine(AppInfo.Dir, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.Settings.AreDevToolsEnabled = Environment.GetCommandLineArgs().Contains("--dev");
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.WebMessageReceived += (_, e) => OnMessage(e.WebMessageAsJson);
            core.NewWindowRequested += (_, e) => { e.Handled = true; OpenUrl(e.Uri); };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://app.bugjoy/")) { e.Cancel = true; OpenUrl(e.Uri); }
            };
            core.Navigate("https://app.bugjoy/index.html");
            live.Start();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var r = MessageBox.Show("O BUGjoy precisa do Microsoft Edge WebView2 (já vem no Windows 11).\n\nInstalar agora?", "BUGjoy",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) OpenUrl("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
            Quit();
        }
        catch (Exception e)
        {
            Log.Write("WebView2: " + e);
            MessageBox.Show("Não foi possível abrir o painel: " + e.Message, "BUGjoy", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ------------------------------------------------------------------
    private void Send(object o)
    {
        if (!ready || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(AppConfig.Json.Serialize(o)); } catch { }
    }

    private void SendRaw(string json)
    {
        if (!ready || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
    }

    private void PushLive()
    {
        if (!ready || !Visible || WindowState == FormWindowState.Minimized) return;
        string s = engine.Snapshot;
        if (ReferenceEquals(s, lastLive)) return;
        lastLive = s;
        SendRaw(s);
    }

    private void SendConfig() => Send(new Dictionary<string, object>
    {
        ["type"] = "config", ["config"] = config, ["version"] = Program.Version,
        ["autostart"] = AutoStart,
    });

    private void SendDrivers() => Task.Run(() =>
    {
        var radio = Bluetooth.Radio();
        var info = new Dictionary<string, object>
        {
            ["type"] = "drivers",
            ["items"] = Drivers.All.Select(c => new Dictionary<string, object>
            {
                ["id"] = c.Id, ["name"] = c.Name, ["desc"] = c.Description, ["version"] = c.Version, ["installed"] = SafeInstalled(c),
            }).ToList(),
            ["detected"] = Drivers.ScanSony(),
            ["radio"] = new Dictionary<string, object> { ["present"] = radio.Present, ["name"] = radio.Name, ["address"] = radio.Address,
                ["clone"] = Bluetooth.IsCloneCsr(radio.Address), ["ds3Denied"] = Bluetooth.Ds3DeniedRecently() },
            ["dongle"] = DongleInfo(),
            ["dshmMode"] = DsHidMiniConfig.CurrentMode() ?? "",
            ["restart"] = Drivers.RestartPending(),
            ["hidhide"] = HidHide.Installed,
            ["installing"] = installer != null,
        };
        BeginInvokeSafe(() => Send(info));
    });

    private static bool SafeInstalled(Component c)
    {
        try { return c.Installed(); } catch { return false; }
    }

    private void OnMessage(string json)
    {
        Dictionary<string, object> m;
        try { m = AppConfig.Json.DeserializeObject(json) as Dictionary<string, object>; }
        catch { return; }
        if (m == null) return;
        string cmd = m.GetValueOrDefault("cmd") as string;
        string Str(string k) => m.GetValueOrDefault(k)?.ToString();
        try
        {
            switch (cmd)
            {
                case "ready":
                    ready = true;
                    SendConfig(); SendDrivers();
                    break;
                case "saveProfile":
                {
                    var p = AppConfig.Json.ConvertToType<Profile>(m["profile"]);
                    string original = Str("original") ?? p.Name;
                    int idx = config.Profiles.FindIndex(x => x.Name == original);
                    if (string.IsNullOrWhiteSpace(p.Name)) p.Name = original;
                    if (idx >= 0) config.Profiles[idx] = p; else config.Profiles.Add(p);
                    if (config.ActiveProfile == original) config.ActiveProfile = p.Name;
                    config.Normalize(); config.Save();
                    if (Str("echo") == "1") SendConfig();
                    break;
                }
                case "newProfile":
                {
                    string baseName = Str("name") ?? "Novo perfil", name = baseName;
                    for (int i = 2; config.Profiles.Any(x => x.Name == name); i++) name = baseName + " " + i;
                    var src = config.Profiles.FirstOrDefault(x => x.Name == Str("copyOf"));
                    var p = src != null ? AppConfig.Json.Deserialize<Profile>(AppConfig.Json.Serialize(src)) : Str("preset") == "racing" ? Presets.Racing() : new Profile();
                    p.Name = name; p.Games = new();
                    config.Profiles.Add(p); config.ActiveProfile = name; config.Normalize(); config.Save(); SendConfig();
                    break;
                }
                case "deleteProfile":
                    if (config.Profiles.Count > 1) config.Profiles.RemoveAll(x => x.Name == Str("name"));
                    config.Normalize(); config.Save(); SendConfig();
                    break;
                case "selectProfile":
                    config.ActiveProfile = Str("name"); config.Normalize(); config.Save(); SendConfig();
                    break;
                case "saveSettings":
                {
                    var s = AppConfig.Json.ConvertToType<AppConfig>(m["settings"]);
                    config.Theme = s.Theme; config.StartMinimized = s.StartMinimized; config.CloseToTray = s.CloseToTray;
                    config.Exclusive = s.Exclusive; config.DsuEnabled = s.DsuEnabled; config.DsuPort = s.DsuPort;
                    config.AutoProfiles = s.AutoProfiles; config.BatteryWarnings = s.BatteryWarnings;
                    config.DisconnectCombo = s.DisconnectCombo; config.FirstRunDone = s.FirstRunDone;
                    config.Normalize(); config.Save();
                    if (m.GetValueOrDefault("autostart") is bool a) AutoStart = a;
                    if (config.Exclusive && HidHide.Installed) { var ids = engine.PadInstances(); Task.Run(() => HideDevices(ids, false)); }
                    break;
                }
                case "rumble": engine.Rumble(Convert.ToUInt32(m["id"])); break;
                case "disconnect": engine.Disconnect(Convert.ToUInt32(m["id"])); break;
                case "wheelCenter": engine.WheelCenter(); break;
                case "wheelRight": engine.WheelSetRight(); break;
                case "drivers": SendDrivers(); break;
                case "install": StartInstall(Str("ids")); break;
                case "hideNow": { var ids = engine.PadInstances(); Task.Run(() => HideDevices(ids, true)); break; }
                case "unhideAll": Task.Run(UnhideAll); break;
                case "dshmSxs": Task.Run(FixDsHidMini); break;
                case "btTakeover": BtDedicated(true); break;
                case "btRestore": BtDedicated(false); break;
                case "btScan": BtScan(true); break;
                case "btList": BtScan(false); break;
                case "btPair": BtAction(() => Bluetooth.Pair(Str("address")), "Controle pareado! Pressione PS para conectar."); break;
                case "btRemove": BtAction(() => Bluetooth.Remove(Str("address")), "Pareamento removido."); break;
                case "btRadio":
                    Task.Run(() =>
                    {
                        bool ok = Bluetooth.SetRadio(true);
                        BeginInvokeSafe(() => { Toast(ok ? "Bluetooth ligado." : "Não consegui ligar sozinho; abrindo as configurações."); if (!ok) OpenUrl("ms-settings:bluetooth"); SendDrivers(); });
                    });
                    break;
                case "open":
                {
                    string u = Str("url") ?? "";
                    if (u.StartsWith("https://") || u.StartsWith("ms-settings:")) OpenUrl(u);
                    else if (u == "joy.cpl") OpenUrl(Path.Combine(Environment.SystemDirectory, "control.exe"), "joy.cpl");
                    else if (u == "devmgmt") OpenUrl("devmgmt.msc");
                    else if (u == "logs") OpenUrl(AppConfig.Folder);
                    break;
                }
                case "restart":
                    if (MessageBox.Show(this, "Reiniciar o computador agora?", "BUGjoy", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true });
                    break;
                case "theme": config.Theme = Str("theme") == "light" ? "light" : "dark"; config.Save(); break;
                case "minimize": Hide(); break;
            }
        }
        catch (Exception e)
        {
            Log.Write("Mensagem " + cmd + ": " + e);
            Toast("Erro: " + e.Message);
        }
    }

    // ------------------------------------------------------------------
    // Drivers
    // ------------------------------------------------------------------
    private void StartInstall(string ids)
    {
        if (installer != null || string.IsNullOrWhiteSpace(ids)) return;
        installFile = Path.Combine(Path.GetTempPath(), "bugjoy-install-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllText(installFile, "");
        installRead = 0;
        installer = Drivers.Elevate($"--install {ids} --progress \"{installFile}\"");
        if (installer == null)
        {
            Send(new { type = "install", state = "error", id = "", msg = "Autorização de administrador cancelada." });
            Send(new { type = "install", state = "finished", id = "", msg = "" });
            return;
        }
        installPoll.Start();
        Send(new { type = "install", state = "progress", id = "", msg = "Preparando…" });
    }

    private void PollInstall()
    {
        try
        {
            using var fs = new FileStream(installFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > installRead)
            {
                fs.Seek(installRead, SeekOrigin.Begin);
                var buf = new byte[fs.Length - installRead];
                int n = fs.Read(buf, 0, buf.Length);
                installRead += n;
                foreach (string line in System.Text.Encoding.UTF8.GetString(buf, 0, n).Split('\n'))
                    if (line.Trim().Length > 0)
                    {
                        var d = AppConfig.Json.DeserializeObject(line) as Dictionary<string, object>;
                        if (d == null) continue;
                        d["type"] = "install";
                        Send(d);
                    }
            }
        }
        catch { }
        if (installer != null && installer.HasExited)
        {
            installPoll.Stop();
            installer.Dispose(); installer = null;
            try { File.Delete(installFile); } catch { }
            engine.RefreshVirtual();
            SendDrivers();
            if (config.Exclusive && HidHide.Installed) { var ids = engine.PadInstances(); Task.Run(() => HideDevices(ids, false)); }
        }
    }

    private void HideDevices(List<string> ids, bool allowElevate)
    {
        if (!HidHide.Installed || ids.Count == 0) return;
        bool ok = HidHide.Hide(ids);
        if (!ok && allowElevate)
        {
            using var p = Drivers.Elevate("--hidhide-hide \"" + string.Join(";", ids) + "\"");
            p?.WaitForExit(30000);
            ok = p != null && p.ExitCode == 0;
        }
        foreach (var i in ids) engine.SetExclusiveState(i, ok ? "on" : "admin");
        if (allowElevate) BeginInvokeSafe(() => Toast(ok ? "Modo exclusivo ativo: os jogos só veem o controle do BUGjoy." : "Não foi possível esconder o controle original."));
    }

    private void UnhideAll()
    {
        bool ok = HidHide.UnhideAll();
        if (!ok) { using var p = Drivers.Elevate("--hidhide-unhide"); p?.WaitForExit(30000); ok = p != null && p.ExitCode == 0; }
        foreach (var i in engine.PadInstances()) engine.SetExclusiveState(i, "off");
        BeginInvokeSafe(() => Toast(ok ? "Controles originais liberados para os jogos." : "Não foi possível liberar."));
    }

    private Dictionary<string, object> DongleInfo()
    {
        BtDongle.Info owned = null, win = null;
        try { owned = BtDongle.Owned(); win = owned == null ? BtDongle.WindowsRadio() : null; } catch { }
        string st = engine.BtState ?? "";
        var parts = st.Split(new[] { ':' }, 2);
        string addr = null; int count = 0;
        if (parts[0] == "on" && parts.Length > 1)
        {
            int last = parts[1].LastIndexOf(':');
            addr = last > 0 ? parts[1].Substring(0, last) : parts[1];
            if (last > 0) int.TryParse(parts[1].Substring(last + 1), out count);
        }
        return new Dictionary<string, object>
        {
            ["owned"] = owned != null, ["canTake"] = win != null, ["running"] = parts[0] == "on",
            ["address"] = addr ?? "", ["count"] = count, ["error"] = parts[0] == "erro" && parts.Length > 1 ? parts[1] : "",
        };
    }

    private void FixDsHidMini()
    {
        bool ok = DsHidMiniConfig.ApplyBugjoyMode();
        if (!ok) { using var p = Drivers.Elevate("--dshm-sxs"); p?.WaitForExit(30000); ok = p != null && p.ExitCode == 0; }
        BeginInvokeSafe(() => { Toast(ok ? "DualShock 3 configurado. Reconecte o controle." : "Não foi possível configurar o DsHidMini."); SendDrivers(); });
    }

    /// <summary>Assume o adaptador Bluetooth para o BUGjoy (true) ou devolve ao Windows (false).</summary>
    private void BtDedicated(bool take)
    {
        Task.Run(() =>
        {
            string args;
            if (take)
            {
                var radio = BtDongle.WindowsRadio();
                if (radio == null) { BeginInvokeSafe(() => Toast("Nenhum adaptador Bluetooth USB encontrado.")); return; }
                string addr = Bluetooth.Radio().Address?.Replace(":", "") ?? "";
                args = $"--bt-takeover \"{radio.Instance}\" --addr {addr}";
            }
            else
            {
                var owned = BtDongle.Owned();
                args = "--bt-restore \"" + (owned?.Instance ?? "") + "\"";
                engine.ReleaseBluetooth(); // solta o adaptador antes de trocar o driver
                System.Threading.Thread.Sleep(600);
            }
            using var p = Drivers.Elevate(args);
            if (p == null) { BeginInvokeSafe(() => Toast("Cancelado.")); return; }
            p.WaitForExit(120000);
            int code = p.HasExited ? p.ExitCode : -1;
            BeginInvokeSafe(() =>
            {
                Toast(code == 0
                    ? (take ? "Pronto! O adaptador agora é só dos controles. Aperte PS no DualShock 3." : "Bluetooth devolvido ao Windows.")
                    : "Não deu certo (código " + code + "). Veja o registro em Ajustes.");
                SendDrivers();
            });
        });
    }

    private void BtScan(bool inquiry)
    {
        Send(new { type = "bt", scanning = inquiry, devices = (object)null });
        Task.Run(() =>
        {
            var list = Bluetooth.Scan(inquiry);
            BeginInvokeSafe(() => Send(new { type = "bt", scanning = false, devices = list }));
        });
    }

    private void BtAction(Func<string> action, string success)
    {
        Task.Run(() =>
        {
            string err = action();
            BeginInvokeSafe(() => { Toast(err ?? success); BtScan(false); });
        });
    }

    // ------------------------------------------------------------------
    private static bool AutoStart
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return k?.GetValue("BUGjoy") != null;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (value) k.SetValue("BUGjoy", "\"" + AppInfo.ExePath + "\" --tray");
            else k.DeleteValue("BUGjoy", false);
        }
    }

    private void Toast(string msg)
    {
        Send(new { type = "toast", msg });
        if (!Visible && !string.IsNullOrEmpty(msg))
        {
            tray.BalloonTipTitle = "BUGjoy";
            tray.BalloonTipText = msg;
            tray.ShowBalloonTip(2500);
        }
    }

    private static void OpenUrl(string url, string args = "")
    {
        try { using (Process.Start(new ProcessStartInfo(url, args) { UseShellExecute = true })) { } }
        catch (Exception e) { Log.Write("Abrir " + url + ": " + e.Message); }
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    internal void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void Quit()
    {
        quitting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && config.CloseToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!config.FirstRunDone || !trayHintShown)
            {
                trayHintShown = true;
                tray.BalloonTipTitle = "BUGjoy continua rodando";
                tray.BalloonTipText = "Seus controles seguem funcionando. Clique no ícone da bandeja para abrir.";
                tray.ShowBalloonTip(3000);
            }
            return;
        }
        if (installer != null && !quitting) { e.Cancel = true; Toast("Aguarde a instalação terminar."); return; }
        base.OnFormClosing(e);
    }
    private bool trayHintShown;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            live.Dispose(); installPoll.Dispose();
            tray.Visible = false; tray.Dispose();
            engine.Dispose();
            web.Dispose();
        }
        base.Dispose(disposing);
    }
}
