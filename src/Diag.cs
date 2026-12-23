using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BugJoy;

/// <summary>Diagnóstico: lista tudo o que o SDL enxerga e lê os sensores por alguns segundos.</summary>
internal static class Diag
{
    internal static int Run(string outFile)
    {
        var log = new List<string>();
        try
        {
            log.Add("SDL init: " + Sdl.Start() + " " + Sdl.Error);
            Thread.Sleep(1500);
            Sdl.SDL_UpdateGamepads();
            IntPtr list = SdlJoy.SDL_GetJoysticks(out int n);
            log.Add("joysticks: " + n);
            var ids = new List<uint>();
            for (int i = 0; i < n; i++) ids.Add(unchecked((uint)Marshal.ReadInt32(list, i * 4)));
            Sdl.SDL_free(list);
            foreach (uint id in ids)
            {
                log.Add($"  id={id} nome='{Sdl.Str(SdlJoy.SDL_GetJoystickNameForID(id))}' vid={SdlJoy.SDL_GetJoystickVendorForID(id):X4} pid={SdlJoy.SDL_GetJoystickProductForID(id):X4} gamepad={SdlJoy.SDL_IsGamepad(id)} tipo={SdlJoy.SDL_GetGamepadTypeForID(id)}");
                log.Add("     path=" + Sdl.Str(SdlJoy.SDL_GetJoystickPathForID(id)));
                if (!SdlJoy.SDL_IsGamepad(id)) continue;
                IntPtr h = Sdl.SDL_OpenGamepad(id);
                if (h == IntPtr.Zero) { log.Add("     abrir falhou: " + Sdl.Error); continue; }
                bool acc = Sdl.SDL_GamepadHasSensor(h, Sdl.SensorAccel), gyr = Sdl.SDL_GamepadHasSensor(h, Sdl.SensorGyro);
                log.Add($"     accel={acc} gyro={gyr} conexão={Sdl.SDL_GetGamepadConnectionState(h)}");
                if (acc) Sdl.SDL_SetGamepadSensorEnabled(h, Sdl.SensorAccel, true);
                if (!acc && SdlJoy.SDL_GetGamepadTypeForID(id) == Sdl.TypePS3)
                {
                    log.Add("     driver: " + Drivers.DriverLabel(Native.InstanceFromPath(Sdl.Str(SdlJoy.SDL_GetJoystickPathForID(id))) ?? "", "?"));
                    using var m = Ds3Motion.TryOpen(Sdl.Str(SdlJoy.SDL_GetJoystickPathForID(id)));
                    log.Add("     sensor DS3 direto: " + (m != null ? "OK" : "falhou"));
                    var a = new float[3];
                    for (int k = 0; m != null && k < 5; k++) { Thread.Sleep(150); if (m.Read(a)) log.Add($"       acc={a[0]:0.0},{a[1]:0.0},{a[2]:0.0} m/s²"); }
                }
                var d = new float[3];
                for (int k = 0; k < 10; k++)
                {
                    Thread.Sleep(100);
                    Sdl.SDL_UpdateGamepads();
                    string s = $"     lx={Sdl.SDL_GetGamepadAxis(h, 0)} ly={Sdl.SDL_GetGamepadAxis(h, 1)} cross={Sdl.SDL_GetGamepadButton(h, 0)}";
                    if (acc && Sdl.SDL_GetGamepadSensorData(h, Sdl.SensorAccel, d, 3)) s += $" acc={d[0]:0.0},{d[1]:0.0},{d[2]:0.0}";
                    if (k % 3 == 0) log.Add(s);
                }
                Sdl.SDL_CloseGamepad(h);
            }
            Sdl.SDL_Quit();
            log.Add("ViGEmBus (controle virtual): " + (VirtualBus.Available() ? "OK" : "indisponível"));
            try { log.Add("Bluetooth dedicado (teste): " + BtDongle.DryRun()); } catch (Exception e) { log.Add("Bluetooth dedicado (teste): " + e.Message); }
        }
        catch (Exception e) { log.Add("EXCEÇÃO " + e); }
        File.WriteAllLines(outFile ?? Path.Combine(AppConfig.Folder, "diag.log"), log);
        return 0;
    }
}
