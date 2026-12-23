using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("BUGjoy")]
[assembly: AssemblyDescription("Controles de PS3 e PS4 no PC, com volante por movimento — por Robin Bug")]
[assembly: AssemblyProduct("BUGjoy")]
[assembly: AssemblyCompany("Robin Bug — @eusourobinbug")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]

namespace BugJoy;

internal static class Program
{
    internal const string Version = "1.0.1";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

            // ----- Tarefas elevadas (rodam como administrador, sem janela) -----
            if (args.Contains("--install")) return Drivers.RunElevatedInstall(Arg("--install"), Arg("--progress"));
            if (args.Contains("--hidhide-hide")) return HidHide.Hide((Arg("--hidhide-hide") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) ? 0 : 1;
            if (args.Contains("--hidhide-unhide")) return HidHide.UnhideAll() ? 0 : 1;
            if (args.Contains("--dshm-sxs")) return DsHidMiniConfig.ApplyBugjoyMode() ? 0 : 1;
            if (args.Contains("--bt-takeover")) return BtDongle.Takeover(Arg("--bt-takeover"), Arg("--addr"));
            if (args.Contains("--bt-restore")) return BtDongle.Restore(Arg("--bt-restore"));
            if (args.Contains("--cleanup-admin")) return Uninstalling.CleanupAdmin();
            if (args.Contains("--before-uninstall")) return Uninstalling.Cleanup();
            if (args.Contains("--self-test")) return SelfTest.Run();
            if (args.Contains("--diag")) return Diag.Run(Arg("--diag"));

            // ----- Instância única: um segundo clique só traz a janela para a frente -----
            using var mutex = new Mutex(true, "RobinBug.BUGjoy.Single", out bool first);
            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, "RobinBug.BUGjoy.Show");
            if (!first) { wake.Set(); return 0; }

            WinForms.Application.EnableVisualStyles();
            WinForms.Application.SetCompatibleTextRenderingDefault(false);
            WinForms.Application.SetUnhandledExceptionMode(WinForms.UnhandledExceptionMode.CatchException);
            WinForms.Application.ThreadException += (_, e) => Log.Write("UI: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);

            var config = AppConfig.Load();
            bool hidden = args.Contains("--tray") || config.StartMinimized;
            using var window = new MainWindow(config, hidden);
            var waiter = new Thread(() =>
            {
                while (true)
                {
                    wake.WaitOne();
                    try { window.BeginInvoke(new Action(window.ShowWindow)); } catch { return; }
                }
            }) { IsBackground = true };
            waiter.Start();
            WinForms.Application.Run(window);
            return 0;
        }
        catch (Exception e)
        {
            Log.Write("Main: " + e);
            WinForms.MessageBox.Show(e.Message, "BUGjoy", WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Error);
            return 1;
        }
    }
}

/// <summary>Autoteste do build: matemática do volante, filtros, DSU, configuração e SDL.</summary>
internal static class SelfTest
{
    internal static int Run()
    {
        var log = new List<string>();
        bool ok = true;
        void Check(string name, bool cond) { log.Add((cond ? "OK   " : "FALHA ") + name); ok &= cond; }
        try
        {
            // Volante: girar o controle para a direita (sentido horário visto pelo jogador) dá saída positiva.
            var w = new WheelFusion();
            var s = new WheelSettings { Range = 90, Deadzone = 0, AntiDeadzone = 0, Smoothing = 0, Linearity = 100, UseGyro = false };
            w.Calibrate(new float[] { 0, 9.8f, 0 });
            double th = 45 * Math.PI / 180;
            double outR = 0;
            for (int i = 0; i < 400; i++) outR = w.Update(new float[] { (float)(-Math.Sin(th) * 9.8), (float)(Math.Cos(th) * 9.8), 0 }, null, false, 0.004, s);
            Check($"volante direita 45° ≈ 0,5 ({outR:0.000})", Math.Abs(outR - 0.5) < 0.03);
            double outL = 0;
            for (int i = 0; i < 400; i++) outL = w.Update(new float[] { (float)(Math.Sin(th) * 9.8), (float)(Math.Cos(th) * 9.8), 0 }, null, false, 0.004, s);
            Check($"volante esquerda 45° ≈ -0,5 ({outL:0.000})", Math.Abs(outL + 0.5) < 0.03);

            // Volante inclinado (controle em pé, de frente para o jogador).
            var w2 = new WheelFusion();
            w2.Calibrate(new float[] { 0, 0, 9.8f });
            double up = 0;
            for (int i = 0; i < 400; i++) up = w2.Update(new float[] { (float)(-Math.Sin(th) * 9.8), 0, (float)(Math.Cos(th) * 9.8) }, null, false, 0.004, s);
            Check($"volante em pé direita ≈ 0,5 ({up:0.000})", Math.Abs(up - 0.5) < 0.03);

            // Fusão com giroscópio: sem movimento, ângulo estável.
            var w3 = new WheelFusion();
            var s3 = new WheelSettings { Range = 90, Deadzone = 0, AntiDeadzone = 0, Smoothing = 30, UseGyro = true };
            w3.Calibrate(new float[] { 0, 9.8f, 0 });
            double still = 1;
            for (int i = 0; i < 500; i++) still = w3.Update(new float[] { 0, 9.8f, 0 }, new float[] { 0, 0, 0 }, true, 0.004, s3);
            Check($"fusão parada = 0 ({still:0.0000})", Math.Abs(still) < 0.001);

            // Anti-zona-morta e curva.
            float x = 0.05f, y = 0;
            StickMath.Shape(ref x, ref y, new StickSettings { Deadzone = 10 });
            Check("zona morta do analógico", x == 0 && y == 0);
            x = 1; y = 0;
            StickMath.Shape(ref x, ref y, new StickSettings { Deadzone = 10, Outer = 95 });
            Check("analógico no máximo = 1", Math.Abs(x - 1) < 1e-4);
            x = 0.3f; y = 0;
            StickMath.Shape(ref x, ref y, new StickSettings { Deadzone = 0, AntiDeadzone = 20 });
            Check($"anti-zona-morta ({x:0.000})", Math.Abs(x - (0.2f + 0.8f * 0.3f / 0.98f)) < 0.01);
            Check("gatilho instantâneo", StickMath.Trigger(0.1f, new TriggerSettings { Instant = true, Deadzone = 5 }) == 1);
            Check("gatilho gasto (curso 46%)", StickMath.Trigger(0.49f, new TriggerSettings { Deadzone = 2, Max = 46 }) == 1 && Math.Abs(StickMath.Trigger(0.24f, new TriggerSettings { Deadzone = 2, Max = 46 }) - 0.5f) < 0.01f);

            // One Euro converge.
            var f = new OneEuro(1, 0);
            double v = 0;
            for (int i = 0; i < 1000; i++) v = f.Filter(10, 0.004);
            Check("filtro converge", Math.Abs(v - 10) < 0.01);

            // CRC32 padrão ("123456789" = CBF43926).
            Check("CRC32 DSU", DsuServer.Crc32(System.Text.Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926);

            // Caminho HID → instância.
            Check("instância HID", Native.InstanceFromPath(@"\\?\hid#vid_054c&pid_09cc&mi_03#7&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}") == @"HID\VID_054C&PID_09CC&MI_03\7&1A2B3C&0&0000");

            // Configuração ida e volta.
            var cfg = new AppConfig();
            cfg.Normalize();
            var back = AppConfig.Json.Deserialize<AppConfig>(AppConfig.Json.Serialize(cfg));
            back.Normalize();
            Check("config JSON", back.Profiles.Count == 3 && back.Profiles[1].GyroMode == "wheel");

            // MAC Bluetooth.
            Check("MAC", Bluetooth.Mac(Bluetooth.ParseMac("A4:15:66:01:02:03")) == "A4:15:66:01:02:03");

            // SDL e arquivos do painel.
            bool sdl = Sdl.Start();
            Check("SDL3 inicia", sdl);
            if (sdl) Sdl.SDL_Quit();
            foreach (string file in new[] { "ui\\index.html", "ui\\app.css", "ui\\app.js", "ui\\robin-bug.webp", "WebView2Loader.dll", "Nefarius.ViGEm.Client.dll" })
                Check("arquivo " + file, File.Exists(Path.Combine(AppInfo.Dir, file)));
        }
        catch (Exception e) { log.Add("EXCEÇÃO " + e); ok = false; }
        try
        {
            Directory.CreateDirectory(AppConfig.Folder);
            File.WriteAllLines(Path.Combine(AppConfig.Folder, "selftest.log"), log);
        }
        catch { }
        Console.WriteLine(string.Join(Environment.NewLine, log));
        return ok ? 0 : 1;
    }
}
