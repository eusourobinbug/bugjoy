using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace BugJoy;

public sealed class StickSettings
{
    public int Deadzone { get; set; } = 6;        // % do raio (zona morta radial interna)
    public int Outer { get; set; } = 98;          // % do raio que já conta como 100%
    public int AntiDeadzone { get; set; } = 0;    // % somado para vencer a zona morta do jogo
    public string Curve { get; set; } = "linear"; // linear | suave | agressiva | precisa
    public int Sensitivity { get; set; } = 100;   // %
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
}

public sealed class TriggerSettings
{
    public int Deadzone { get; set; } = 2;  // %
    public int Max { get; set; } = 100;     // % do curso que já conta como 100%
    public bool Instant { get; set; }       // gatilho digital (hair trigger)
}

public sealed class WheelSettings
{
    public int Range { get; set; } = 90;          // graus de giro do controle para esterço total
    public int Deadzone { get; set; } = 2;        // graus
    public int AntiDeadzone { get; set; } = 10;   // % (vence a zona morta do jogo)
    public int Linearity { get; set; } = 100;     // 50..250 (100 = linear, >100 mais preciso no centro)
    public int Smoothing { get; set; } = 45;      // 0..100
    public bool Invert { get; set; }
    public string Axis { get; set; } = "lx";      // lx | rx
    public string Gas { get; set; } = "r2";       // r2 | ry | cross
    public string Brake { get; set; } = "l2";     // l2 | ry | square
    public bool EdgeRumble { get; set; } = true;  // vibra levemente no fim do curso
    public bool UseGyro { get; set; } = true;     // funde giroscópio + acelerômetro (DS4/DualSense)
    public bool KeepLeftStick { get; set; }       // permite usar o analógico também
}

public sealed class GyroSettings
{
    public int Sensitivity { get; set; } = 100;     // %
    public string Activate { get; set; } = "always"; // always | l2 | r2 | l1 | r1 | touch | hold-cross
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
    public int Deadzone { get; set; } = 2;          // graus/s
    public int AntiDeadzone { get; set; } = 18;     // % (modo analógico)
}

public sealed class Profile
{
    public string Name { get; set; } = "Padrão";
    public List<string> Games { get; set; } = new();         // executáveis que ativam este perfil
    public string Output { get; set; } = "xbox360";           // xbox360 | ds4 | none
    public StickSettings Left { get; set; } = new();
    public StickSettings Right { get; set; } = new();
    public bool SwapSticks { get; set; }
    public TriggerSettings L2 { get; set; } = new();
    public TriggerSettings R2 { get; set; } = new();
    public Dictionary<string, string> Remap { get; set; } = new();
    public List<string> Turbo { get; set; } = new();
    public int TurboRate { get; set; } = 12;                  // toques por segundo
    public int Rumble { get; set; } = 100;                    // %
    public string LightColor { get; set; } = "#3aa8ff";
    public int LightBrightness { get; set; } = 80;
    public bool LightBattery { get; set; }
    public string GyroMode { get; set; } = "off";             // off | wheel | mouse | stick
    public WheelSettings Wheel { get; set; } = new();
    public GyroSettings Gyro { get; set; } = new();
    public bool TouchMouse { get; set; }
    public int TouchSensitivity { get; set; } = 100;
}

public sealed class AppConfig
{
    public string Theme { get; set; } = "dark";
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool Exclusive { get; set; } = true;       // HidHide: esconde o controle original dos jogos
    public bool DsuEnabled { get; set; } = true;      // servidor de movimento para emuladores
    public int DsuPort { get; set; } = 26760;
    public bool AutoProfiles { get; set; } = true;
    public bool BatteryWarnings { get; set; } = true;
    public bool DisconnectCombo { get; set; } = true; // PS + Options por 3 s desliga o controle sem fio
    public bool FirstRunDone { get; set; }
    public string ActiveProfile { get; set; } = "Padrão";
    public List<Profile> Profiles { get; set; } = new();

    internal static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BUGjoy");
    private static string FilePath => Path.Combine(Folder, "config.json");

    internal static readonly JavaScriptSerializer Json = new() { MaxJsonLength = 16 * 1024 * 1024 };

    internal static AppConfig Load()
    {
        AppConfig cfg = null;
        try
        {
            if (File.Exists(FilePath)) cfg = Json.Deserialize<AppConfig>(File.ReadAllText(FilePath));
        }
        catch (Exception e)
        {
            Log.Write("Config inválida, recriando: " + e.Message);
            try { File.Copy(FilePath, FilePath + ".bak", true); } catch { }
        }
        cfg ??= new AppConfig();
        cfg.Normalize();
        return cfg;
    }

    internal void Normalize()
    {
        Profiles ??= new List<Profile>();
        if (Profiles.Count == 0)
        {
            Profiles.Add(new Profile { Name = "Padrão" });
            Profiles.Add(Presets.Racing());
            Profiles.Add(Presets.Emulator());
        }
        foreach (var p in Profiles)
        {
            p.Games ??= new(); p.Remap ??= new(); p.Turbo ??= new();
            p.Left ??= new(); p.Right ??= new(); p.L2 ??= new(); p.R2 ??= new();
            p.Wheel ??= new(); p.Gyro ??= new();
        }
        if (Profiles.All(p => p.Name != ActiveProfile)) ActiveProfile = Profiles[0].Name;
        if (DsuPort < 1024 || DsuPort > 65535) DsuPort = 26760;
    }

    internal Profile Find(string name) => Profiles.FirstOrDefault(p => p.Name == name) ?? Profiles[0];

    internal void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(this));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }
        catch (Exception e) { Log.Write("Falha ao salvar config: " + e.Message); }
    }
}

internal static class Presets
{
    internal static Profile Racing() => new()
    {
        Name = "Corrida (volante)",
        GyroMode = "wheel",
        Wheel = new WheelSettings { Range = 90, Deadzone = 2, AntiDeadzone = 12, Smoothing = 45, Linearity = 110 },
        L2 = new TriggerSettings { Deadzone = 3, Max = 95 },
        R2 = new TriggerSettings { Deadzone = 3, Max = 95 },
    };

    internal static Profile Emulator() => new()
    {
        Name = "Emuladores (DS4)",
        Output = "ds4",
    };
}

internal static class Log
{
    private static readonly object Gate = new();
    internal static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppConfig.Folder);
                string file = Path.Combine(AppConfig.Folder, "bugjoy.log");
                if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine);
            }
        }
        catch { }
    }
}
