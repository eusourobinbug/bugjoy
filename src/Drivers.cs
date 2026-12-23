using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace BugJoy;

/// <summary>Um driver/componente que o BUGjoy sabe baixar, verificar e instalar sozinho.</summary>
internal sealed class Component
{
    internal string Id, Name, Description, Url, Sha256, Args, Version;
    internal bool Msi, Sha512;
    internal Func<bool> Installed;
}

internal static class Drivers
{
    private const string NefariusKey = @"SOFTWARE\Nefarius Software Solutions e.U.\";

    internal static readonly Component[] All =
    {
        new()
        {
            Id = "vigem", Name = "ViGEmBus", Version = "1.22.0",
            Description = "Cria o controle virtual (Xbox 360 / DualShock 4) que todos os jogos reconhecem.",
            Url = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe",
            Sha256 = "89220A7865076B342892F98865F3499FB7C4CFD673159E89D352C360FD014C6A",
            Args = "/exenoui /qn /norestart", Installed = () => ServiceExists("ViGEmBus"),
        },
        new()
        {
            Id = "hidhide", Name = "HidHide", Version = "1.5.230",
            Description = "Esconde o controle original dos jogos para não haver comandos duplicados.",
            Url = "https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe",
            Sha256 = "F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6",
            Args = "/exenoui /qn /norestart", Installed = () => ServiceExists("HidHide") && File.Exists(HidHide.Cli),
        },
        new()
        {
            Id = "dotnet10", Name = ".NET Desktop Runtime 10", Version = "10.0.15",
            Description = "Necessário para o painel oficial do DsHidMini.",
            Url = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.exe",
            Sha256 = "f838960962172f1a769c49fa600e6f60f56f8d08a28e3cb878890ffc2e3a7a2e1b65697588e23efa767b8b8e8523ec01f55e875120507dde16d9a0869102dab3",
            Sha512 = true, Args = "/install /quiet /norestart", Installed = HasDesktopRuntime10,
        },
        new()
        {
            Id = "dshidmini", Name = "DsHidMini", Version = "3.28.0",
            Description = "Driver do DualShock 3 (PS3) por cabo e por Bluetooth, com sensores de movimento.",
            Url = "https://github.com/nefarius/DsHidMini/releases/download/setup-v3.28.0/Nefarius_DsHidMini_Drivers_x64_arm64_v3.28.0.msi",
            Sha256 = "3EC1DD2044AC87A1DDE0F333569F292827F49C1382B6F620723B3C46153782AD",
            Msi = true, Installed = () => NefariusInstalled("Nefarius DsHidMini Driver") || ServiceExists("dshidmini"),
        },
        new()
        {
            Id = "bthps3", Name = "BthPS3", Version = "3.2.1",
            Description = "Ensina o Bluetooth do Windows a aceitar o DualShock 3 (PS3) sem fio.",
            Url = "https://github.com/nefarius/BthPS3/releases/download/setup-v3.2.1/Nefarius_BthPS3_Drivers_x64_arm64_v3.2.1.msi",
            Sha256 = "704DBFC3E7FE961B255ED53AADC21C730CC5C250686EB29FBB6C82C34BFCC1BE",
            Msi = true, Installed = () => NefariusInstalled("Nefarius BthPS3 Bluetooth Drivers") || ServiceExists("BthPS3"),
        },
    };

    internal static Component Get(string id) => All.FirstOrDefault(c => c.Id == id);

    internal static bool ServiceExists(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return k != null;
    }

    private static bool NefariusInstalled(string product)
    {
        using var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = hk.OpenSubKey(NefariusKey + product);
        return k?.GetValue("Version") != null;
    }

    private static bool HasDesktopRuntime10()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
        return Directory.Exists(dir) && Directory.EnumerateDirectories(dir, "10.*").Any();
    }

    internal static bool RestartPending()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        if (k != null) return true;
        using var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var d = hk.OpenSubKey(NefariusKey + "Nefarius DsHidMini Driver");
        return Equals(d?.GetValue("RebootPending"), 1);
    }

    // ------------------------------------------------------------------
    // Detecção de controles conectados (mesmo sem driver).
    // ------------------------------------------------------------------
    internal sealed class Detected
    {
        public string Model { get; set; }
        public string Connection { get; set; }
        public string Service { get; set; }
        public bool Problem { get; set; }
        public string InstanceId { get; set; }
    }

    internal static List<Detected> ScanSony()
    {
        var list = new List<Detected>();
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT DeviceID, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_054C%' OR DeviceID LIKE 'BTHENUM\\\\%054C%' OR DeviceID LIKE 'BTHPS3BUS\\\\%'");
            foreach (ManagementObject o in s.Get())
            {
                string id = (o["DeviceID"] as string ?? "").ToUpperInvariant();
                if (id.Contains("&MI_")) continue;
                string model = id.Contains("PID_0268") || id.Contains("BTHPS3") ? "DualShock 3" :
                    id.Contains("PID_05C4") || id.Contains("PID_09CC") || id.Contains("PID_0BA0") ? "DualShock 4" :
                    id.Contains("PID_0CE6") || id.Contains("PID_0DF2") ? "DualSense" : null;
                if (model == null) continue;
                uint err = Convert.ToUInt32(o["ConfigManagerErrorCode"] ?? 0u);
                list.Add(new Detected
                {
                    Model = model, Connection = id.StartsWith("USB") ? "Cabo USB" : "Bluetooth",
                    Service = DriverLabel(id, o["Service"] as string ?? ""), Problem = err != 0, InstanceId = id,
                });
            }
        }
        catch (Exception e) { Log.Write("ScanSony: " + e.Message); }
        return list;
    }

    /// <summary>
    /// Nome do driver de um dispositivo. O DsHidMini é UMDF, então o "serviço" aparece como
    /// MsHidUmdf; o certo é olhar o fornecedor do driver instalado na chave da classe.
    /// </summary>
    internal static string DriverLabel(string instanceId, string service)
    {
        try
        {
            using var e = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId);
            if (e?.GetValue("Driver") is string drv)
            {
                using var c = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + drv);
                string provider = c?.GetValue("ProviderName") as string ?? "", desc = c?.GetValue("DriverDesc") as string ?? "";
                if (provider.IndexOf("Nefarius", StringComparison.OrdinalIgnoreCase) >= 0 && desc.IndexOf("DS3", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "DsHidMini " + (c.GetValue("DriverVersion") as string ?? "");
            }
        }
        catch { }
        return service;
    }

    // ------------------------------------------------------------------
    // Instalação (roda no processo elevado: BUGjoy.exe --install ids --progress arquivo).
    // ------------------------------------------------------------------
    internal static int RunElevatedInstall(string ids, string progressFile)
    {
        void P(string state, string id, string msg)
        {
            try { File.AppendAllText(progressFile, AppConfig.Json.Serialize(new { state, id, msg }) + "\n"); } catch { }
        }
        bool restart = false;
        string temp = Path.Combine(Path.GetTempPath(), "BUGjoy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            foreach (string id in ids.Split(',').Where(x => x.Length > 0))
            {
                var c = Get(id);
                if (c == null) continue;
                if (c.Installed())
                {
                    P("done", id, c.Name + " já está instalado.");
                    continue;
                }
                if (id == "bthps3" && !Bluetooth.Radio().Present)
                {
                    P("error", id, "Ligue o Bluetooth do PC antes de instalar o BthPS3.");
                    continue;
                }
                try
                {
                    string file = Path.Combine(temp, Path.GetFileName(new Uri(c.Url).LocalPath));
                    P("progress", id, "Baixando " + c.Name + "…");
                    Download(c.Url, file, pct => P("percent", id, pct.ToString()));
                    P("progress", id, "Verificando o hash de " + c.Name + "…");
                    using (var f = File.OpenRead(file))
                    using (HashAlgorithm h = c.Sha512 ? SHA512.Create() : SHA256.Create())
                    {
                        string got = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "");
                        if (!got.Equals(c.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("O arquivo baixado de " + c.Name + " não é o oficial. Tente de novo.");
                    }
                    P("progress", id, "Instalando " + c.Name + "…");
                    var psi = c.Msi
                        ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/i \"" + file + "\" /qn /norestart")
                        : new ProcessStartInfo(file, c.Args);
                    psi.UseShellExecute = false; psi.CreateNoWindow = true;
                    using var proc = Process.Start(psi);
                    proc.WaitForExit();
                    int code = proc.ExitCode;
                    if (code == 3010 || code == 1641) restart = true;
                    else if (code == 1618) throw new Exception("Outra instalação do Windows está em andamento. Aguarde e tente de novo.");
                    else if (code != 0) throw new Exception(c.Name + " retornou o código " + code + ".");
                    if (id == "dshidmini") DsHidMiniConfig.ApplyBugjoyMode();
                    P("done", id, c.Name + " instalado.");
                }
                catch (Exception e) { P("error", id, e.Message); }
                finally { foreach (var f in Directory.GetFiles(temp)) try { File.Delete(f); } catch { } }
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
            P(restart ? "restart" : "finished", "", restart ? "Reinicie o PC para concluir." : "Tudo pronto.");
        }
        return 0;
    }

    private static void Download(string url, string file, Action<int> pct)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "BUGjoy";
        req.Timeout = 60000; req.ReadWriteTimeout = 60000;
        using var resp = req.GetResponse();
        long total = resp.ContentLength;
        using var src = resp.GetResponseStream();
        using var dst = File.Create(file);
        var buf = new byte[81920];
        long done = 0; int last = -1, n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            dst.Write(buf, 0, n);
            done += n;
            if (total > 0)
            {
                int p = (int)(done * 100 / total);
                if (p != last && p % 5 == 0) { pct(p); last = p; }
            }
        }
    }

    /// <summary>Executa o próprio BUGjoy como administrador para uma tarefa. Retorna o processo ou null se cancelado.</summary>
    internal static Process Elevate(string args)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(AppInfo.ExePath, args)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return null; }
    }
}

internal static class AppInfo
{
    internal static string ExePath => Process.GetCurrentProcess().MainModule.FileName;
    internal static string Dir => AppDomain.CurrentDomain.BaseDirectory;
}

/// <summary>
/// Configura o DsHidMini no modo SXS (compatível com SIXAXIS), que expõe botões, analógicos e
/// sensores de movimento do DualShock 3 para o BUGjoy, com pareamento Bluetooth automático pelo cabo.
/// </summary>
internal static class DsHidMiniConfig
{
    /// <summary>Endereço que o DS3 grava quando ligado no cabo (null = automático, o rádio do Windows).</summary>
    internal static bool SetPairing(string address12)
    {
        try
        {
            Dictionary<string, object> root = null;
            if (File.Exists(FilePath)) root = AppConfig.Json.DeserializeObject(File.ReadAllText(FilePath)) as Dictionary<string, object>;
            root ??= new Dictionary<string, object>();
            if (root.GetValueOrDefault("Global") is not Dictionary<string, object> global) root["Global"] = global = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(address12)) { global["DevicePairingMode"] = "Auto"; global.Remove("CustomPairingAddress"); }
            else { global["DevicePairingMode"] = "Custom"; global["CustomPairingAddress"] = address12.Replace(":", "").ToUpperInvariant(); }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, AppConfig.Json.Serialize(root));
            return true;
        }
        catch (Exception e) { Log.Write("DsHidMini pareamento: " + e.Message); return false; }
    }

    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DsHidMini", "DsHidMini.json");

    internal static string CurrentMode()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var root = AppConfig.Json.DeserializeObject(File.ReadAllText(FilePath)) as Dictionary<string, object>;
            return (root?.GetValueOrDefault("Global") as Dictionary<string, object>)?.GetValueOrDefault("HidDeviceMode") as string;
        }
        catch { return null; }
    }

    internal static bool ApplyBugjoyMode()
    {
        try
        {
            Dictionary<string, object> root = null;
            if (File.Exists(FilePath))
                root = AppConfig.Json.DeserializeObject(File.ReadAllText(FilePath)) as Dictionary<string, object>;
            root ??= new Dictionary<string, object>();
            if (root.GetValueOrDefault("Global") is not Dictionary<string, object> global)
                root["Global"] = global = new Dictionary<string, object>();
            global["HidDeviceMode"] = "SXS";
            global["AutoRestartOnHidModeMismatch"] = true;
            if (global.GetValueOrDefault("DevicePairingMode") as string != "Custom") global["DevicePairingMode"] = "Auto";
            if (root.GetValueOrDefault("Devices") is object[] devices)
                foreach (var d in devices.OfType<Dictionary<string, object>>())
                    if (d.GetValueOrDefault("DeviceSettings") is Dictionary<string, object> ds && ds.ContainsKey("HidDeviceMode"))
                        ds["HidDeviceMode"] = "SXS";
            if (!root.ContainsKey("IPCEnabled")) root["IPCEnabled"] = true;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, AppConfig.Json.Serialize(root));
            return true;
        }
        catch (Exception e) { Log.Write("DsHidMini config: " + e.Message); return false; }
    }
}

/// <summary>HidHide pela linha de comando oficial (HidHideCLI.exe).</summary>
internal static class HidHide
{
    internal static string Cli => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nefarius Software Solutions", "HidHide", "x64", "HidHideCLI.exe");

    internal static bool Installed => File.Exists(Cli);

    private static (int Code, string Out) Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(Cli, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(8000);
            return (p.ExitCode, o);
        }
        catch (Exception e) { return (-1, e.Message); }
    }

    internal static string HiddenList() => Run("--dev-list").Out ?? "";

    internal static bool IsHidden(string instance) => HiddenList().IndexOf(instance, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Registra o BUGjoy como app permitido, esconde os dispositivos e liga o HidHide.</summary>
    internal static bool Hide(IEnumerable<string> instances)
    {
        bool ok = Run("--app-reg \"" + AppInfo.ExePath + "\"").Code == 0;
        foreach (string i in instances) ok &= Run("--dev-hide \"" + i + "\"").Code == 0;
        ok &= Run("--cloak-on").Code == 0;
        return ok;
    }

    internal static bool UnhideAll()
    {
        bool ok = true;
        foreach (string line in HiddenList().Split('\n'))
        {
            // A lista vem como linhas  --dev-hide "HID\VID_054C&..."
            string id = line.Trim();
            int q = id.IndexOf('"');
            if (q >= 0) id = id.Substring(q + 1).TrimEnd('"');
            if (id.Length > 4 && id.Contains("\\") && !id.StartsWith("--")) ok &= Run("--dev-unhide \"" + id + "\"").Code == 0;
        }
        return ok;
    }
}

internal static class DictExt
{
    internal static TV GetValueOrDefault<TK, TV>(this IDictionary<TK, TV> d, TK key) => d != null && d.TryGetValue(key, out var v) ? v : default;
}
