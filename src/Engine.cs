using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace BugJoy;

/// <summary>Um controle físico aberto pelo SDL.</summary>
internal sealed class Pad
{
    internal uint Id;
    internal IntPtr H;
    internal string Name, Model, Serial, Path, Instance;
    internal int Type, Slot;
    internal bool Wireless, Charging, HasGyro, HasAccel, HasTouch, HasLed, HasRumble;
    internal int Battery = -1;
    internal IVirtualPad Out;
    internal Ds3Motion Motion;
    internal BtDs3 Bt;                       // DS3 pela pilha Bluetooth própria
    internal readonly byte[] BtBuf = new byte[49];
    internal string OutError;
    internal readonly WheelFusion Wheel = new();
    internal readonly float[] Gyro = new float[3], Accel = new float[3];
    internal readonly float[] Tmp = new float[3];
    internal readonly OutState State = new();
    internal float RLX, RLY, RRX, RRY, RL2, RR2;
    internal Btn Raw;
    internal volatile int GameLarge, GameSmall;
    internal int AppliedLarge = -1, AppliedSmall = -1;
    internal long RumbleRefresh, PulseUntil, OpenedAt;
    internal bool LoggedSample;
    internal long DisconnectSince, RecenterSince, WheelToggleSince;
    internal double MouseRemX, MouseRemY;
    internal bool TouchWasDown, TouchClickDown, TouchRightDown;
    internal float TouchLastX, TouchLastY;
    internal int LightKey = -1;
    internal volatile int GameLight = -1;
    internal bool WarnedBattery;
    internal string Exclusive = "off";
}

internal sealed class Engine : IDisposable
{
    private readonly AppConfig config;
    private readonly Thread thread;
    private volatile bool stop;
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly Dictionary<uint, Pad> pads = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private DsuServer dsu;
    private string autoProfile;
    private volatile string snapshot = "{}";
    private volatile bool vigemOk;
    internal string LastError;
    private bool wheelGlobalOff;
    private BtHost bt;
    internal volatile string BtState = "";   // para o painel: "", "on:<endereço>:<n>", "erro:<msg>"

    internal event Action<string> Notify;          // mensagens para bandeja/toast
    internal event Action<Profile> ProfileEdited;   // calibração alterou o perfil
    internal event Action<List<string>> NeedHide;   // dispositivos a esconder (HidHide)

    internal Engine(AppConfig cfg)
    {
        config = cfg;
        thread = new Thread(Run) { IsBackground = true, Name = "BUGjoy Engine", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    internal string Snapshot => snapshot;
    internal string EffectiveProfileName => autoProfile ?? config.ActiveProfile;
    internal Profile Active => config.Find(EffectiveProfileName);
    internal void Post(Action a) => queue.Enqueue(a);

    private long Ms => clock.ElapsedMilliseconds;

    private void Run()
    {
        Native.timeBeginPeriod(1);
        try
        {
            if (!Sdl.Start()) { LastError = "SDL: " + Sdl.Error; Log.Write(LastError); return; }
            vigemOk = VirtualBus.Available();
            long lastScan = -10000, lastSnap = 0, lastAuto = 0, lastDsu = -10000, lastPnp = 0, lastBt = -10000;
            double lastT = clock.Elapsed.TotalSeconds;
            string lastOutput = null;
            while (!stop)
            {
                while (queue.TryDequeue(out var a))
                {
                    try { a(); } catch (Exception e) { Log.Write("Comando: " + e); }
                }
                Sdl.SDL_UpdateGamepads();
                long now = Ms;
                if (now - lastScan > 700) { Scan(); lastScan = now; }
                if (now - lastPnp > 2000) { WatchHotplug(now); lastPnp = now; }
                if (now - lastBt > 3000) { UpdateBtHost(); lastBt = now; }
                if (now - lastDsu > 1000) { UpdateDsu(); lastDsu = now; }
                if (now - lastAuto > 1000) { AutoProfile(); lastAuto = now; }

                Profile p = Active;
                if (p.Output != lastOutput) { foreach (var pad in pads.Values) Rebuild(pad, p); lastOutput = p.Output; }

                double t = clock.Elapsed.TotalSeconds, dt = Math.Min(0.05, t - lastT);
                lastT = t;
                ulong micros = (ulong)(clock.ElapsedTicks * (1_000_000.0 / Stopwatch.Frequency));
                foreach (var pad in pads.Values)
                {
                    try { Process(pad, p, dt, now); dsu?.Publish(pad.Slot, pad.State, micros); }
                    catch (Exception e) { Log.Write("Process: " + e.Message); pad.OutError = e.Message; }
                }
                if (now - lastSnap > 33) { snapshot = BuildSnapshot(p); lastSnap = now; }
                Thread.Sleep(pads.Count > 0 ? 1 : 15);
            }
        }
        catch (Exception e) { LastError = e.Message; Log.Write("Engine: " + e); }
        finally
        {
            foreach (var pad in pads.Values) Close(pad);
            pads.Clear();
            dsu?.Dispose();
            try { bt?.Dispose(); } catch { }
            try { Sdl.SDL_Quit(); } catch { }
            Native.timeEndPeriod(1);
        }
    }

    // ------------------------------------------------------------------
    // Rede de segurança: se o Windows mostra um controle PlayStation que o SDL não
    // listou (acontece quando o driver é trocado ou o controle é religado com o app
    // aberto), reinicia o SDL para ele enxergar de novo.
    private string missingKey, restartedFor;
    private int missingCount;

    private void WatchHotplug(long now)
    {
        List<string> present;
        try { present = Native.SonyHidPaths(); } catch { return; }
        var open = new HashSet<string>(pads.Values.Select(x => (x.Path ?? "").ToLowerInvariant()));
        var missing = present.Where(p => !open.Contains(p) && !Native.IsVirtual(Native.InstanceFromPath(p))).OrderBy(p => p).ToList();
        string key = string.Join("|", missing);
        if (missing.Count == 0) { missingKey = restartedFor = null; missingCount = 0; return; }
        if (key != missingKey) { missingKey = key; missingCount = 0; }
        if (++missingCount < 2 || key == restartedFor) return; // espera ~4 s e só tenta uma vez por situação
        restartedFor = key;
        Log.Write("Controle no Windows sem aparecer no SDL — reiniciando a leitura: " + key);
        foreach (var pad in pads.Values) Close(pad);
        pads.Clear();
        try { Sdl.SDL_Quit(); } catch { }
        if (!Sdl.Start()) { LastError = "SDL: " + Sdl.Error; Log.Write(LastError); }
    }

    // ------------------------------------------------------------------
    // Bluetooth próprio (adaptador assumido pelo BUGjoy, como no ScpToolkit)
    // ------------------------------------------------------------------
    private long btPausedUntil;

    /// <summary>Solta o adaptador (antes de devolvê-lo ao Windows).</summary>
    internal void ReleaseBluetooth() => Post(() =>
    {
        btPausedUntil = Ms + 30000;
        foreach (var id in pads.Where(x => x.Value.Bt != null).Select(x => x.Key).ToList()) { Close(pads[id]); pads.Remove(id); }
        try { bt?.Dispose(); } catch { }
        bt = null; BtState = "";
    });

    private void UpdateBtHost()
    {
        if (Ms < btPausedUntil) return;
        if (bt != null && !bt.Alive)
        {
            BtState = "erro:" + (bt.Error ?? "parou");
            foreach (var id in pads.Where(x => x.Value.Bt != null).Select(x => x.Key).ToList()) { Close(pads[id]); pads.Remove(id); }
            try { bt.Dispose(); } catch { }
            bt = null;
        }
        if (bt != null) { BtState = "on:" + bt.Address + ":" + bt.Devices.Count(); return; }
        BtDongle.Info owned;
        try { owned = BtDongle.Owned(); } catch { owned = null; }
        if (owned == null) { if (!BtState.StartsWith("erro")) BtState = ""; return; }
        try
        {
            bt = BtHost.Open(owned.Path);
            BtState = "on:" + bt.Address + ":0";
        }
        catch (Exception e) { BtState = "erro:" + e.Message; Log.Write("BT próprio: " + e.Message); }
    }

    private void SyncBluetoothPads()
    {
        if (bt == null) return;
        var live = bt.Devices.ToList();
        foreach (var kv in pads.Where(x => x.Value.Bt != null && !live.Contains(x.Value.Bt)).ToList())
        {
            Notify?.Invoke("DualShock 3 desconectado (Bluetooth).");
            Close(kv.Value);
            pads.Remove(kv.Key);
        }
        foreach (var dev in live)
        {
            if (pads.Values.Any(x => x.Bt == dev)) continue;
            uint id = 0x40000000u | dev.Handle;
            var used = pads.Values.Select(x => x.Slot).ToHashSet();
            var pad = new Pad
            {
                Id = id, Bt = dev, Type = Sdl.TypePS3, Name = "PLAYSTATION(R)3 Controller", Model = "DualShock 3",
                Serial = dev.Mac, Wireless = true, HasAccel = true, HasRumble = true, OpenedAt = Ms,
                Slot = Enumerable.Range(0, 8).First(s => !used.Contains(s)),
            };
            pads[id] = pad;
            Rebuild(pad, Active);
            Notify?.Invoke("DualShock 3 conectado (Bluetooth).");
            Log.Write($"Aberto: DualShock 3 Bluetooth próprio {dev.Mac} saída={(pad.Out != null ? Active.Output : pad.OutError ?? "nenhuma")}");
        }
    }

    private void Scan()
    {
        IntPtr list = Sdl.SDL_GetGamepads(out int count);
        var seen = new HashSet<uint>();
        try
        {
            for (int i = 0; i < count && list != IntPtr.Zero; i++)
            {
                uint id = unchecked((uint)Marshal.ReadInt32(list, i * 4));
                int type = Sdl.SDL_GetGamepadTypeForID(id);
                if (type != Sdl.TypePS3 && type != Sdl.TypePS4 && type != Sdl.TypePS5) continue;
                seen.Add(id);
                if (pads.ContainsKey(id)) continue;
                string path = Sdl.Str(Sdl.SDL_GetGamepadPathForID(id));
                string inst = Native.InstanceFromPath(path);
                if (Native.IsVirtual(inst)) continue; // o nosso próprio DS4 virtual
                IntPtr h = Sdl.SDL_OpenGamepad(id);
                if (h == IntPtr.Zero) continue;
                Open(id, h, type, path, inst);
            }
        }
        finally { Sdl.SDL_free(list); }

        SyncBluetoothPads();

        foreach (uint id in pads.Keys.Where(k => !seen.Contains(k) && pads[k].Bt == null).ToList())
        {
            var pad = pads[id];
            Notify?.Invoke(pad.Model + " desconectado.");
            Close(pad);
            pads.Remove(id);
        }

        foreach (var pad in pads.Values)
        {
            if (pad.Bt != null) continue;
            int st = Sdl.SDL_GetGamepadPowerInfo(pad.H, out int pct);
            pad.Battery = pct; pad.Charging = st == 3 || st == 4;
            pad.Wireless = Sdl.SDL_GetGamepadConnectionState(pad.H) == 2;
            if (config.BatteryWarnings && pad.Wireless && pct >= 0 && pct <= 20 && !pad.Charging && !pad.WarnedBattery)
            {
                pad.WarnedBattery = true;
                Notify?.Invoke($"Bateria baixa no {pad.Model} ({pct}%).");
            }
        }
    }

    private void Open(uint id, IntPtr h, int type, string path, string inst)
    {
        var pad = new Pad
        {
            Id = id, H = h, Type = type, Path = path, Instance = inst, OpenedAt = Ms,
            Name = Sdl.Str(Sdl.SDL_GetGamepadName(h)),
            Serial = Sdl.Str(Sdl.SDL_GetGamepadSerial(h)),
            Model = type == Sdl.TypePS3 ? "DualShock 3" : type == Sdl.TypePS5 ? "DualSense" : "DualShock 4",
        };
        uint props = Sdl.SDL_GetGamepadProperties(h);
        pad.HasLed = Sdl.SDL_GetBooleanProperty(props, "SDL.joystick.cap.rgb_led", false);
        pad.HasRumble = Sdl.SDL_GetBooleanProperty(props, "SDL.joystick.cap.rumble", false);
        pad.HasTouch = Sdl.SDL_GetNumGamepadTouchpads(h) > 0;
        pad.HasAccel = Sdl.SDL_GamepadHasSensor(h, Sdl.SensorAccel) && Sdl.SDL_SetGamepadSensorEnabled(h, Sdl.SensorAccel, true);
        pad.HasGyro = Sdl.SDL_GamepadHasSensor(h, Sdl.SensorGyro) && Sdl.SDL_SetGamepadSensorEnabled(h, Sdl.SensorGyro, true);
        if (type == Sdl.TypePS3 && !pad.HasAccel)
        {
            pad.Motion = Ds3Motion.TryOpen(path);
            pad.HasAccel = pad.Motion != null;
        }
        var used = pads.Values.Select(x => x.Slot).ToHashSet();
        pad.Slot = Enumerable.Range(0, 8).First(s => !used.Contains(s));
        Sdl.SDL_SetGamepadPlayerIndex(h, pad.Slot);
        pad.Wireless = Sdl.SDL_GetGamepadConnectionState(h) == 2;
        pads[id] = pad;
        Rebuild(pad, Active);
        Notify?.Invoke(pad.Model + " conectado" + (pad.Wireless ? " (Bluetooth)." : " (cabo)."));
        Log.Write($"Aberto: {pad.Name} [{pad.Model}] {inst} serial={pad.Serial} gyro={pad.HasGyro} accel={pad.HasAccel}{(pad.Motion != null ? " (DsHidMini)" : "")} saída={(pad.Out != null ? Active.Output : pad.OutError ?? "nenhuma")}");

        if (config.Exclusive && HidHide.Installed && inst != null)
            NeedHide?.Invoke(new List<string> { inst });
    }

    private void Rebuild(Pad pad, Profile p)
    {
        try { pad.Out?.Dispose(); } catch { }
        pad.Out = null; pad.OutError = null;
        if (p.Output == "none") return;
        if (!vigemOk) vigemOk = VirtualBus.Available();
        if (!vigemOk) { pad.OutError = "Instale o ViGEmBus na aba Drivers."; return; }
        try
        {
            pad.Out = p.Output == "ds4" ? new Ds4Pad() : new XboxPad();
            pad.Out.Rumble += (l, s) => { pad.GameLarge = l; pad.GameSmall = s; };
            pad.Out.Lightbar += (r, g, b) => pad.GameLight = (r << 16) | (g << 8) | b;
        }
        catch (Exception e)
        {
            pad.OutError = "Controle virtual indisponível: " + e.Message;
            VirtualBus.Reset();
            vigemOk = false;
        }
    }

    private void Close(Pad pad)
    {
        try { pad.Out?.Dispose(); } catch { }
        try { pad.Motion?.Dispose(); } catch { }
        if (pad.H != IntPtr.Zero) try { Sdl.SDL_CloseGamepad(pad.H); } catch { }
    }

    internal void RefreshVirtual() => Post(() =>
    {
        VirtualBus.Reset();
        vigemOk = VirtualBus.Available();
        foreach (var pad in pads.Values) Rebuild(pad, Active);
    });

    private void UpdateDsu()
    {
        if (config.DsuEnabled && (dsu == null || dsu.Port != config.DsuPort))
        {
            dsu?.Dispose(); dsu = null;
            try { dsu = new DsuServer(config.DsuPort); }
            catch (Exception e) { LastError = "Porta DSU " + config.DsuPort + " em uso: " + e.Message; }
        }
        else if (!config.DsuEnabled && dsu != null) { dsu.Dispose(); dsu = null; }
        if (dsu == null) return;
        for (int i = 0; i < 4; i++)
        {
            var pad = pads.Values.FirstOrDefault(x => x.Slot == i);
            dsu.SetSlot(i, pad != null, pad?.Wireless ?? false, pad?.Serial, pad?.Battery ?? -1, pad?.Charging ?? false);
        }
    }

    private void AutoProfile()
    {
        string want = null;
        if (config.AutoProfiles)
        {
            string exe = Native.ForegroundExe();
            if (exe != null)
                want = config.Profiles.FirstOrDefault(p => p.Games.Any(g => string.Equals(g.Trim(), exe, StringComparison.OrdinalIgnoreCase)))?.Name;
        }
        if (want == autoProfile) return;
        autoProfile = want;
        Notify?.Invoke("Perfil: " + EffectiveProfileName);
    }

    // ------------------------------------------------------------------
    private static float Axis(IntPtr h, int a) => Sdl.SDL_GetGamepadAxis(h, a) / (a >= 4 ? 32767f : 32768f);

    private void Process(Pad pad, Profile p, double dt, long now)
    {
        IntPtr h = pad.H;
        // ---- Leitura ----
        Btn raw = 0;
        if (pad.Bt != null) { if (pad.Bt.Read(pad.BtBuf)) ReadDs3Report(pad, pad.BtBuf); raw = pad.Raw; }
        else ReadSdl(pad, h, ref raw);

        var o = pad.State;
        ProcessRest(pad, p, dt, now, h, raw, o);
    }

    /// <summary>Relatório do DS3 (formato USB/Bluetooth, [0] = 0x01). Offsets iguais aos do SDL.</summary>
    private static void ReadDs3Report(Pad pad, byte[] d)
    {
        Btn raw = 0;
        void B(bool on, Btn b) { if (on) raw |= b; }
        B((d[2] & 0x01) != 0, Btn.Share); B((d[2] & 0x02) != 0, Btn.L3); B((d[2] & 0x04) != 0, Btn.R3); B((d[2] & 0x08) != 0, Btn.Options);
        B((d[2] & 0x10) != 0, Btn.Up); B((d[2] & 0x20) != 0, Btn.Right); B((d[2] & 0x40) != 0, Btn.Down); B((d[2] & 0x80) != 0, Btn.Left);
        B((d[3] & 0x04) != 0, Btn.L1); B((d[3] & 0x08) != 0, Btn.R1); B((d[3] & 0x10) != 0, Btn.Triangle); B((d[3] & 0x20) != 0, Btn.Circle);
        B((d[3] & 0x40) != 0, Btn.Cross); B((d[3] & 0x80) != 0, Btn.Square); B((d[4] & 0x01) != 0, Btn.PS);
        pad.Raw = raw;
        static float S(byte v) => Math.Max(-1f, (v - 128) / 127f);
        pad.RLX = S(d[6]); pad.RLY = -S(d[7]); pad.RRX = S(d[8]); pad.RRY = -S(d[9]);
        pad.RL2 = d[18] / 255f; pad.RR2 = d[19] / 255f;
        static float A(byte hi, byte lo) => ((hi << 8 | lo) - 511) / 113f * 9.80665f;
        pad.Accel[0] = A(d[41], d[42]); pad.Accel[1] = -A(d[45], d[46]); pad.Accel[2] = -A(d[43], d[44]);
        byte bat = d[30];
        pad.Charging = bat == 0xEE;
        pad.Battery = bat == 0xEE || bat == 0xEF ? 100 : bat <= 5 ? new[] { 0, 5, 25, 50, 75, 100 }[bat] : -1;
    }

    private void ReadSdl(Pad pad, IntPtr h, ref Btn raw)
    {
        Btn r = 0;
        void B(int sdl, Btn b) { if (Sdl.SDL_GetGamepadButton(h, sdl)) r |= b; }
        B(Sdl.South, Btn.Cross); B(Sdl.East, Btn.Circle); B(Sdl.West, Btn.Square); B(Sdl.North, Btn.Triangle);
        B(Sdl.LeftShoulder, Btn.L1); B(Sdl.RightShoulder, Btn.R1); B(Sdl.LeftStick, Btn.L3); B(Sdl.RightStick, Btn.R3);
        B(Sdl.Back, Btn.Share); B(Sdl.StartBtn, Btn.Options); B(Sdl.Guide, Btn.PS); B(Sdl.Touchpad, Btn.Touch);
        B(Sdl.DpadUp, Btn.Up); B(Sdl.DpadDown, Btn.Down); B(Sdl.DpadLeft, Btn.Left); B(Sdl.DpadRight, Btn.Right);
        raw = r;
        pad.Raw = raw;
        pad.RLX = Axis(h, Sdl.LeftX); pad.RLY = -Axis(h, Sdl.LeftY);
        pad.RRX = Axis(h, Sdl.RightX); pad.RRY = -Axis(h, Sdl.RightY);
        pad.RL2 = Math.Max(0, Axis(h, Sdl.LeftTrigger)); pad.RR2 = Math.Max(0, Axis(h, Sdl.RightTrigger));
        if (pad.Motion != null) { if (pad.Motion.Read(pad.Tmp)) Array.Copy(pad.Tmp, pad.Accel, 3); }
        else if (pad.HasAccel && Sdl.SDL_GetGamepadSensorData(h, Sdl.SensorAccel, pad.Tmp, 3))
            Array.Copy(pad.Tmp, pad.Accel, 3);
        if (pad.HasGyro && Sdl.SDL_GetGamepadSensorData(h, Sdl.SensorGyro, pad.Tmp, 3))
            for (int i = 0; i < 3; i++) pad.Gyro[i] = (float)(pad.Tmp[i] * 180 / Math.PI);
    }

    private void ProcessRest(Pad pad, Profile p, double dt, long now, IntPtr h, Btn raw, OutState o)
    {
        // ---- Combos ----
        Combos(pad, p, raw, now);

        // ---- Remapeamento + turbo ----
        Btn mapped = 0;
        bool turboOn = (now * Math.Max(2, p.TurboRate) * 2 / 1000) % 2 == 0;
        foreach (var (key, bit) in BtnNames.All)
        {
            if (bit == Btn.L2 || bit == Btn.R2) continue;
            if ((raw & bit) == 0) continue;
            if (p.TouchMouse && bit == Btn.Touch) continue;
            if (p.Turbo.Contains(key) && !turboOn) continue;
            Btn target = p.Remap.TryGetValue(key, out var t) ? (t == "none" ? Btn.None : BtnNames.Parse(t)) : bit;
            mapped |= target;
        }

        // ---- Analógicos ----
        float lx = pad.RLX, ly = pad.RLY, rx = pad.RRX, ry = pad.RRY;
        if (p.SwapSticks) { (lx, rx) = (rx, lx); (ly, ry) = (ry, ly); }
        StickMath.Shape(ref lx, ref ly, p.Left);
        StickMath.Shape(ref rx, ref ry, p.Right);

        // ---- Gatilhos (podem ser remapeados como botão digital) ----
        float l2 = StickMath.Trigger(pad.RL2, p.L2), r2 = StickMath.Trigger(pad.RR2, p.R2);
        if (p.Remap.TryGetValue("l2", out var rl2) && rl2 != "l2") { if (l2 > 0.5f && rl2 != "none") mapped |= BtnNames.Parse(rl2); l2 = 0; }
        if (p.Remap.TryGetValue("r2", out var rr2) && rr2 != "r2") { if (r2 > 0.5f && rr2 != "none") mapped |= BtnNames.Parse(rr2); r2 = 0; }
        if (p.Turbo.Contains("l2") && !turboOn) l2 = 0;
        if (p.Turbo.Contains("r2") && !turboOn) r2 = 0;

        // ---- Giroscópio ----
        string mode = wheelGlobalOff && p.GyroMode == "wheel" ? "off" : p.GyroMode;
        bool hasMotion = pad.HasAccel || pad.HasGyro;
        if (mode == "wheel" && pad.HasAccel)
        {
            var w = p.Wheel;
            float steer = (float)pad.Wheel.Update(pad.Accel, pad.Gyro, pad.HasGyro, dt, w);
            if (w.Axis == "rx") { rx = w.KeepLeftStick && Math.Abs(rx) > Math.Abs(steer) ? rx : steer; ry = 0; }
            else { lx = w.KeepLeftStick && Math.Abs(lx) > Math.Abs(steer) ? lx : steer; if (!w.KeepLeftStick) ly = 0; }
            float gas = w.Gas == "ry" ? Math.Max(0, pad.RRY) : w.Gas == "cross" ? ((raw & Btn.Cross) != 0 ? 1 : 0) : r2;
            float brake = w.Brake == "ry" ? Math.Max(0, -pad.RRY) : w.Brake == "square" ? ((raw & Btn.Square) != 0 ? 1 : 0) : l2;
            if (w.Gas == "cross") mapped &= ~Btn.Cross;
            if (w.Brake == "square") mapped &= ~Btn.Square;
            if (w.Gas == "ry" || w.Brake == "ry") { ry = 0; }
            r2 = gas; l2 = brake;
            if (w.EdgeRumble && pad.Wheel.AtEdge && pad.HasRumble) pad.PulseUntil = Math.Max(pad.PulseUntil, now + 30);
        }
        else if ((mode == "mouse" || mode == "stick") && pad.HasGyro && GyroActive(p.Gyro.Activate, raw, pad.RL2, pad.RR2))
        {
            var g = p.Gyro;
            double sens = g.Sensitivity / 100.0;
            double yaw = -pad.Gyro[1], pitch = -pad.Gyro[0];
            if (g.InvertX) yaw = -yaw;
            if (g.InvertY) pitch = -pitch;
            double dz = g.Deadzone;
            yaw = Math.Abs(yaw) < dz ? 0 : yaw - Math.Sign(yaw) * dz;
            pitch = Math.Abs(pitch) < dz ? 0 : pitch - Math.Sign(pitch) * dz;
            if (mode == "mouse")
            {
                pad.MouseRemX += yaw * sens * dt * 18;
                pad.MouseRemY += pitch * sens * dt * 18;
                int mx = (int)pad.MouseRemX, my = (int)pad.MouseRemY;
                if (mx != 0 || my != 0) { Native.Mouse(mx, my); pad.MouseRemX -= mx; pad.MouseRemY -= my; }
            }
            else
            {
                double full = 360 / Math.Max(0.1, sens); // °/s que viram analógico 100%
                float gx = (float)(yaw / full), gy = (float)(-pitch / full);
                float m = (float)Math.Sqrt(gx * gx + gy * gy);
                if (m > 0.001f)
                {
                    float ad = g.AntiDeadzone / 100f, nm = Math.Min(1, ad + (1 - ad) * m);
                    gx = gx / m * nm; gy = gy / m * nm;
                }
                rx = StickMath.Clamp(rx + gx); ry = StickMath.Clamp(ry + gy);
            }
        }

        // ---- Touchpad como mouse ----
        if (p.TouchMouse && pad.HasTouch) TouchMouse(pad, p, raw);

        o.LX = lx; o.LY = ly; o.RX = rx; o.RY = ry; o.L2 = l2; o.R2 = r2; o.Buttons = mapped;
        if (!pad.LoggedSample && now - pad.OpenedAt > 2500)
        {
            pad.LoggedSample = true;
            Log.Write($"Leitura {pad.Model}: analógicos {pad.RLX:0.00},{pad.RLY:0.00} / {pad.RRX:0.00},{pad.RRY:0.00} gatilhos {pad.RL2:0.00},{pad.RR2:0.00} botões={raw} acc={pad.Accel[0]:0.0},{pad.Accel[1]:0.0},{pad.Accel[2]:0.0} → saída {lx:0.00},{ly:0.00} / {rx:0.00},{ry:0.00}");
        }
        if (hasMotion) { Array.Copy(pad.Gyro, o.Gyro, 3); Array.Copy(pad.Accel, o.Accel, 3); }
        o.Battery = pad.Battery; o.Charging = pad.Charging;
        if (pad.HasTouch && !p.TouchMouse)
        {
            Sdl.SDL_GetGamepadTouchpadFinger(h, 0, 0, out o.Touch1, out o.T1X, out o.T1Y, out _);
            Sdl.SDL_GetGamepadTouchpadFinger(h, 0, 1, out o.Touch2, out o.T2X, out o.T2Y, out _);
        }
        else o.Touch1 = o.Touch2 = false;

        pad.Out?.Submit(o);

        // ---- Vibração e luz ----
        Feedback(pad, p, now);
    }

    private static bool GyroActive(string act, Btn raw, float l2, float r2) => act switch
    {
        "l2" => l2 > 0.3f,
        "r2" => r2 > 0.3f,
        "l1" => (raw & Btn.L1) != 0,
        "r1" => (raw & Btn.R1) != 0,
        "touch" => (raw & Btn.Touch) != 0,
        _ => true,
    };

    private void Combos(Pad pad, Profile p, Btn raw, long now)
    {
        // L3 + R3 por 0,6 s: centraliza o volante.
        if ((raw & (Btn.L3 | Btn.R3)) == (Btn.L3 | Btn.R3))
        {
            if (pad.RecenterSince == 0) pad.RecenterSince = now;
            else if (pad.RecenterSince > 0 && now - pad.RecenterSince > 600)
            {
                pad.Wheel.Calibrate(pad.Accel);
                pad.PulseUntil = now + 120;
                pad.RecenterSince = -1;
            }
        }
        else pad.RecenterSince = 0;

        // PS + R1 por 0,8 s: liga/desliga o volante.
        if ((raw & (Btn.PS | Btn.R1)) == (Btn.PS | Btn.R1) && p.GyroMode == "wheel")
        {
            if (pad.WheelToggleSince == 0) pad.WheelToggleSince = now;
            else if (pad.WheelToggleSince > 0 && now - pad.WheelToggleSince > 800)
            {
                wheelGlobalOff = !wheelGlobalOff;
                if (!wheelGlobalOff) pad.Wheel.Calibrate(pad.Accel);
                pad.PulseUntil = now + (wheelGlobalOff ? 80 : 250);
                pad.WheelToggleSince = -1;
                Notify?.Invoke(wheelGlobalOff ? "Volante desligado (PS + R1 liga de novo)." : "Volante ligado e centralizado.");
            }
        }
        else pad.WheelToggleSince = 0;

        // PS + Options por 3 s: desliga o controle sem fio.
        if (config.DisconnectCombo && pad.Wireless && (raw & (Btn.PS | Btn.Options)) == (Btn.PS | Btn.Options))
        {
            if (pad.DisconnectSince == 0) pad.DisconnectSince = now;
            else if (pad.DisconnectSince > 0 && now - pad.DisconnectSince > 3000)
            {
                pad.DisconnectSince = -1;
                string mac = pad.Serial;
                if (pad.Bt != null) pad.Bt.Disconnect();
                else ThreadPool.QueueUserWorkItem(_ => Bluetooth.Disconnect(mac));
            }
        }
        else pad.DisconnectSince = 0;
    }

    private void TouchMouse(Pad pad, Profile p, Btn raw)
    {
        Sdl.SDL_GetGamepadTouchpadFinger(pad.H, 0, 0, out bool down, out float x, out float y, out _);
        Sdl.SDL_GetGamepadTouchpadFinger(pad.H, 0, 1, out bool down2, out _, out _, out _);
        if (down && pad.TouchWasDown)
        {
            double s = p.TouchSensitivity / 100.0 * 900;
            pad.MouseRemX += (x - pad.TouchLastX) * s;
            pad.MouseRemY += (y - pad.TouchLastY) * s * 0.55;
            int mx = (int)pad.MouseRemX, my = (int)pad.MouseRemY;
            if (mx != 0 || my != 0) { Native.Mouse(mx, my); pad.MouseRemX -= mx; pad.MouseRemY -= my; }
        }
        pad.TouchWasDown = down; pad.TouchLastX = x; pad.TouchLastY = y;
        bool click = (raw & Btn.Touch) != 0;
        bool right = click && down2;
        if (right != pad.TouchRightDown) { Native.Mouse(0, 0, right ? Native.RightDown : Native.RightUp); pad.TouchRightDown = right; }
        bool left = click && !right;
        if (left != pad.TouchClickDown) { Native.Mouse(0, 0, left ? Native.LeftDown : Native.LeftUp); pad.TouchClickDown = left; }
    }

    private void Feedback(Pad pad, Profile p, long now)
    {
        if (pad.Bt != null)
        {
            double kb = Math.Max(0, Math.Min(150, p.Rumble)) / 100.0;
            int big = (int)Math.Min(255, pad.GameLarge * kb), little = (int)Math.Min(255, pad.GameSmall * kb);
            if (now < pad.PulseUntil) { big = Math.Max(big, 110); little = 255; }
            pad.Bt.SetOutput((byte)big, little > 40, pad.Slot);
            return;
        }
        if (pad.HasRumble)
        {
            double k = Math.Max(0, Math.Min(150, p.Rumble)) / 100.0;
            int large = (int)Math.Min(65535, pad.GameLarge * 257 * k), small = (int)Math.Min(65535, pad.GameSmall * 257 * k);
            if (now < pad.PulseUntil) { large = Math.Max(large, 26000); small = Math.Max(small, 30000); }
            if (large != pad.AppliedLarge || small != pad.AppliedSmall || (large + small > 0 && now > pad.RumbleRefresh))
            {
                Sdl.SDL_RumbleGamepad(pad.H, (ushort)large, (ushort)small, large + small > 0 ? 1500u : 0u);
                pad.AppliedLarge = large; pad.AppliedSmall = small; pad.RumbleRefresh = now + 1000;
            }
        }
        if (pad.HasLed)
        {
            int rgb;
            if (pad.GameLight >= 0 && p.Output == "ds4") rgb = pad.GameLight;
            else if (p.LightBattery && pad.Battery >= 0)
            {
                double b = pad.Battery / 100.0;
                rgb = ((int)(255 * (1 - b)) << 16) | ((int)(210 * b) << 8) | 40;
            }
            else rgb = ParseColor(p.LightColor);
            double br = Math.Max(0, Math.Min(100, p.LightBrightness)) / 100.0;
            int key = (int)(((rgb >> 16) & 255) * br) << 16 | (int)(((rgb >> 8) & 255) * br) << 8 | (int)((rgb & 255) * br);
            if (key != pad.LightKey)
            {
                Sdl.SDL_SetGamepadLED(pad.H, (byte)(key >> 16), (byte)(key >> 8), (byte)key);
                pad.LightKey = key;
            }
        }
    }

    internal static int ParseColor(string hex)
    {
        try { return Convert.ToInt32((hex ?? "#3aa8ff").TrimStart('#'), 16) & 0xFFFFFF; }
        catch { return 0x3aa8ff; }
    }

    // ------------------------------------------------------------------
    // Comandos vindos do painel.
    // ------------------------------------------------------------------
    internal void Rumble(uint id) => Post(() =>
    {
        if (pads.TryGetValue(id, out var pad)) pad.PulseUntil = Ms + 500;
    });

    internal void WheelCenter() => Post(() =>
    {
        foreach (var pad in pads.Values) if (pad.HasAccel) { pad.Wheel.Calibrate(pad.Accel); pad.PulseUntil = Ms + 120; }
    });

    /// <summary>Assistente: o jogador gira até o máximo para a direita; definimos curso e direção.</summary>
    internal void WheelSetRight() => Post(() =>
    {
        var pad = pads.Values.FirstOrDefault(x => x.HasAccel && x.Wheel.Calibrated);
        if (pad == null) { Notify?.Invoke("Conecte um controle com sensor de movimento."); return; }
        var prof = Active;
        double deg = pad.Wheel.FilteredDeg;
        if (Math.Abs(deg) < 12) { Notify?.Invoke("Gire mais o controle para a direita e tente de novo."); return; }
        if (deg < 0) prof.Wheel.Invert = !prof.Wheel.Invert;
        prof.Wheel.Range = (int)Math.Max(20, Math.Min(180, Math.Round(Math.Abs(deg) / 5) * 5));
        pad.PulseUntil = Ms + 200;
        ProfileEdited?.Invoke(prof);
        Notify?.Invoke($"Volante calibrado: {prof.Wheel.Range}° para esterço total.");
    });

    internal void Disconnect(uint id) => Post(() =>
    {
        if (pads.TryGetValue(id, out var bp) && bp.Bt != null) { bp.Bt.Disconnect(); return; }
        if (pads.TryGetValue(id, out var pad) && pad.Wireless && !string.IsNullOrEmpty(pad.Serial))
        {
            string mac = pad.Serial;
            ThreadPool.QueueUserWorkItem(_ => { if (!Bluetooth.Disconnect(mac)) Notify?.Invoke("Não foi possível desligar este controle."); });
        }
    });

    internal void SetExclusiveState(string instance, string state) => Post(() =>
    {
        foreach (var pad in pads.Values) if (pad.Instance == instance) pad.Exclusive = state;
    });

    internal List<string> PadInstances() => pads.Values.Select(x => x.Instance).Where(x => x != null).ToList();

    // ------------------------------------------------------------------
    private string BuildSnapshot(Profile p)
    {
        var list = new List<object>();
        foreach (var pad in pads.Values.OrderBy(x => x.Slot))
        {
            var o = pad.State;
            list.Add(new Dictionary<string, object>
            {
                ["id"] = pad.Id, ["name"] = pad.Name, ["model"] = pad.Model, ["slot"] = pad.Slot + 1,
                ["wireless"] = pad.Wireless, ["battery"] = pad.Battery, ["charging"] = pad.Charging,
                ["serial"] = pad.Serial, ["gyro"] = pad.HasGyro, ["accel"] = pad.HasAccel, ["touch"] = pad.HasTouch,
                ["led"] = pad.HasLed, ["rumble"] = pad.HasRumble,
                ["output"] = pad.Out?.Kind ?? "", ["outError"] = pad.OutError ?? "", ["exclusive"] = pad.Exclusive,
                ["raw"] = new object[] { R(pad.RLX), R(pad.RLY), R(pad.RRX), R(pad.RRY), R(pad.RL2), R(pad.RR2) },
                ["rawBtn"] = (uint)pad.Raw,
                ["out"] = new object[] { R(o.LX), R(o.LY), R(o.RX), R(o.RY), R(o.L2), R(o.R2) },
                ["outBtn"] = (uint)o.Buttons,
                ["g"] = new object[] { R(pad.Gyro[0], 1), R(pad.Gyro[1], 1), R(pad.Gyro[2], 1) },
                ["a"] = new object[] { R(pad.Accel[0], 2), R(pad.Accel[1], 2), R(pad.Accel[2], 2) },
                ["wheelDeg"] = R(pad.Wheel.FilteredDeg, 1), ["wheelOut"] = R((float)pad.Wheel.Output),
                ["wheelOn"] = p.GyroMode == "wheel" && !wheelGlobalOff,
                ["t1"] = o.Touch1 ? new object[] { R(o.T1X), R(o.T1Y) } : null,
                ["t2"] = o.Touch2 ? new object[] { R(o.T2X), R(o.T2Y) } : null,
            });
        }
        return AppConfig.Json.Serialize(new Dictionary<string, object>
        {
            ["type"] = "live", ["pads"] = list, ["vigem"] = vigemOk, ["profile"] = EffectiveProfileName,
            ["auto"] = autoProfile != null, ["dsuClients"] = dsu?.ClientCount ?? 0, ["dsuOn"] = dsu != null,
            ["error"] = LastError ?? "",
        });
    }

    private static double R(float v, int d = 3) => Math.Round(v, d);
    private static double R(double v, int d = 3) => Math.Round(v, d);

    public void Dispose()
    {
        stop = true;
        thread.Join(2000);
    }
}
