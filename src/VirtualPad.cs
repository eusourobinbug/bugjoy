using System;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace BugJoy;

[Flags]
internal enum Btn : uint
{
    None = 0,
    Cross = 1 << 0, Circle = 1 << 1, Square = 1 << 2, Triangle = 1 << 3,
    L1 = 1 << 4, R1 = 1 << 5, L3 = 1 << 6, R3 = 1 << 7,
    Share = 1 << 8, Options = 1 << 9, PS = 1 << 10, Touch = 1 << 11,
    Up = 1 << 12, Down = 1 << 13, Left = 1 << 14, Right = 1 << 15,
    L2 = 1 << 16, R2 = 1 << 17,
}

internal static class BtnNames
{
    internal static readonly (string Key, Btn Bit)[] All =
    {
        ("cross", Btn.Cross), ("circle", Btn.Circle), ("square", Btn.Square), ("triangle", Btn.Triangle),
        ("l1", Btn.L1), ("r1", Btn.R1), ("l2", Btn.L2), ("r2", Btn.R2), ("l3", Btn.L3), ("r3", Btn.R3),
        ("share", Btn.Share), ("options", Btn.Options), ("ps", Btn.PS), ("touch", Btn.Touch),
        ("up", Btn.Up), ("down", Btn.Down), ("left", Btn.Left), ("right", Btn.Right),
    };

    internal static Btn Parse(string key)
    {
        foreach (var (k, b) in All) if (k == key) return b;
        return Btn.None;
    }
}

/// <summary>Estado final enviado ao Windows/jogos.</summary>
internal sealed class OutState
{
    internal float LX, LY, RX, RY;   // -1..1, Y positivo = cima
    internal float L2, R2;           // 0..1
    internal Btn Buttons;
    internal float[] Gyro = new float[3];   // graus/s (convenção SDL)
    internal float[] Accel = new float[3];  // m/s² (convenção SDL)
    internal bool Touch1, Touch2;
    internal float T1X, T1Y, T2X, T2Y;
    internal int Battery = -1;
    internal bool Charging;
}

internal interface IVirtualPad : IDisposable
{
    string Kind { get; }
    void Submit(OutState s);
    /// <summary>Vibração pedida pelo jogo (0..255 cada motor).</summary>
    event Action<byte, byte> Rumble;
    event Action<byte, byte, byte> Lightbar;
}

internal static class VirtualBus
{
    private static ViGEmClient client;
    private static readonly object Gate = new();

    internal static ViGEmClient Client
    {
        get
        {
            lock (Gate) return client ??= new ViGEmClient();
        }
    }

    internal static bool Available()
    {
        try { _ = Client; return true; }
        catch { return false; }
    }

    internal static void Reset()
    {
        lock (Gate) { try { client?.Dispose(); } catch { } client = null; }
    }
}

internal sealed class XboxPad : IVirtualPad
{
    private readonly IXbox360Controller pad;
    public string Kind => "xbox360";
    public event Action<byte, byte> Rumble;
    public event Action<byte, byte, byte> Lightbar { add { } remove { } }

    internal XboxPad()
    {
        pad = VirtualBus.Client.CreateXbox360Controller();
        pad.AutoSubmitReport = false;
        pad.FeedbackReceived += (_, e) => Rumble?.Invoke(e.LargeMotor, e.SmallMotor);
        pad.Connect();
    }

    private static short Axis(float v) => (short)Math.Round(StickMath.Clamp(v) * (v < 0 ? 32768 : 32767));

    public void Submit(OutState s)
    {
        ushort b = 0;
        void Set(Btn x, Xbox360Button t) { if ((s.Buttons & x) != 0) b |= (ushort)t.Value; }
        Set(Btn.Cross, Xbox360Button.A); Set(Btn.Circle, Xbox360Button.B);
        Set(Btn.Square, Xbox360Button.X); Set(Btn.Triangle, Xbox360Button.Y);
        Set(Btn.L1, Xbox360Button.LeftShoulder); Set(Btn.R1, Xbox360Button.RightShoulder);
        Set(Btn.L3, Xbox360Button.LeftThumb); Set(Btn.R3, Xbox360Button.RightThumb);
        Set(Btn.Share, Xbox360Button.Back); Set(Btn.Options, Xbox360Button.Start);
        Set(Btn.PS, Xbox360Button.Guide); Set(Btn.Touch, Xbox360Button.Back);
        Set(Btn.Up, Xbox360Button.Up); Set(Btn.Down, Xbox360Button.Down);
        Set(Btn.Left, Xbox360Button.Left); Set(Btn.Right, Xbox360Button.Right);
        pad.SetButtonsFull(b);
        pad.SetAxisValue(Xbox360Axis.LeftThumbX, Axis(s.LX));
        pad.SetAxisValue(Xbox360Axis.LeftThumbY, Axis(s.LY));
        pad.SetAxisValue(Xbox360Axis.RightThumbX, Axis(s.RX));
        pad.SetAxisValue(Xbox360Axis.RightThumbY, Axis(s.RY));
        float l2 = (s.Buttons & Btn.L2) != 0 ? 1 : s.L2, r2 = (s.Buttons & Btn.R2) != 0 ? 1 : s.R2;
        pad.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)Math.Round(StickMath.Clamp01(l2) * 255));
        pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)Math.Round(StickMath.Clamp01(r2) * 255));
        pad.SubmitReport();
    }

    public void Dispose()
    {
        try { pad.Disconnect(); } catch { }
    }
}

/// <summary>DualShock 4 virtual com relatório completo: inclui giroscópio, acelerômetro e touchpad.</summary>
internal sealed class Ds4Pad : IVirtualPad
{
    private readonly IDualShock4Controller pad;
    private readonly byte[] report = new byte[63];
    private ushort timestamp;
    private byte touchPacket;
    private byte touchId1, touchId2 = 1;
    private bool lastT1, lastT2;
    public string Kind => "ds4";
    public event Action<byte, byte> Rumble;
    public event Action<byte, byte, byte> Lightbar;

    internal Ds4Pad()
    {
        pad = VirtualBus.Client.CreateDualShock4Controller();
        pad.AutoSubmitReport = false;
        pad.Connect();
        new System.Threading.Thread(ReadOutput) { IsBackground = true, Name = "BUGjoy DS4 saída" }.Start();
    }

    private volatile bool closed;

    /// <summary>Lê o relatório de saída que o jogo manda ao DS4 (vibração e cor da luz).</summary>
    private void ReadOutput()
    {
        while (!closed)
        {
            try
            {
                var data = System.Linq.Enumerable.ToArray(pad.AwaitRawOutputReport(250, out bool timedOut));
                if (timedOut || data.Length < 9) continue;
                int o = data[0] == 0x05 ? 0 : -1; // relatório USB 0x05
                if (o < 0) continue;
                byte flags = data[1];
                if ((flags & 0x01) != 0) Rumble?.Invoke(data[5], data[4]);
                if ((flags & 0x02) != 0) Lightbar?.Invoke(data[6], data[7], data[8]);
            }
            catch { if (closed) return; System.Threading.Thread.Sleep(200); }
        }
    }

    private static byte Axis(float v, bool flip) => (byte)Math.Round((StickMath.Clamp(flip ? -v : v) + 1) * 127.5);

    private static void Put16(byte[] r, int o, double v)
    {
        short s = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(v)));
        r[o] = (byte)s; r[o + 1] = (byte)(s >> 8);
    }

    public void Submit(OutState s)
    {
        Btn b = s.Buttons;
        bool up = (b & Btn.Up) != 0, down = (b & Btn.Down) != 0, left = (b & Btn.Left) != 0, right = (b & Btn.Right) != 0;
        int hat = up && right ? 1 : right && down ? 3 : down && left ? 5 : left && up ? 7 : up ? 0 : right ? 2 : down ? 4 : left ? 6 : 8;
        int w = hat;
        if ((b & Btn.Square) != 0) w |= 1 << 4;
        if ((b & Btn.Cross) != 0) w |= 1 << 5;
        if ((b & Btn.Circle) != 0) w |= 1 << 6;
        if ((b & Btn.Triangle) != 0) w |= 1 << 7;
        if ((b & Btn.L1) != 0) w |= 1 << 8;
        if ((b & Btn.R1) != 0) w |= 1 << 9;
        float l2 = (b & Btn.L2) != 0 ? 1 : s.L2, r2 = (b & Btn.R2) != 0 ? 1 : s.R2;
        if (l2 > 0.02f) w |= 1 << 10;
        if (r2 > 0.02f) w |= 1 << 11;
        if ((b & Btn.Share) != 0) w |= 1 << 12;
        if ((b & Btn.Options) != 0) w |= 1 << 13;
        if ((b & Btn.L3) != 0) w |= 1 << 14;
        if ((b & Btn.R3) != 0) w |= 1 << 15;
        int special = ((b & Btn.PS) != 0 ? 1 : 0) | ((b & Btn.Touch) != 0 ? 2 : 0);

        report[0] = Axis(s.LX, false); report[1] = Axis(s.LY, true);
        report[2] = Axis(s.RX, false); report[3] = Axis(s.RY, true);
        report[4] = (byte)w; report[5] = (byte)(w >> 8);
        report[6] = (byte)special;
        report[7] = (byte)Math.Round(StickMath.Clamp01(l2) * 255);
        report[8] = (byte)Math.Round(StickMath.Clamp01(r2) * 255);
        timestamp += 188; // ~1,25 ms por unidade de 5,33 µs, como o controle real
        report[9] = (byte)timestamp; report[10] = (byte)(timestamp >> 8);
        report[11] = 0xff;
        // Sensores no formato bruto do DS4 (16,4 LSB por °/s; 8192 LSB por g).
        Put16(report, 12, s.Gyro[0] * 16.4); Put16(report, 14, s.Gyro[1] * 16.4); Put16(report, 16, s.Gyro[2] * 16.4);
        Put16(report, 18, s.Accel[0] / 9.80665 * 8192); Put16(report, 20, s.Accel[1] / 9.80665 * 8192); Put16(report, 22, s.Accel[2] / 9.80665 * 8192);
        int battery = s.Battery < 0 ? 10 : Math.Min(10, s.Battery / 10);
        report[29] = (byte)((s.Charging ? 0x10 : 0) | battery);
        report[32] = 1;
        if (s.Touch1 && !lastT1) touchId1 = (byte)((touchId1 + 2) & 0x7f);
        if (s.Touch2 && !lastT2) touchId2 = (byte)((touchId2 + 2) & 0x7f);
        lastT1 = s.Touch1; lastT2 = s.Touch2;
        report[33] = touchPacket++;
        Finger(34, s.Touch1, touchId1, s.T1X, s.T1Y);
        Finger(38, s.Touch2, touchId2, s.T2X, s.T2Y);
        pad.SubmitRawReport(report);
    }

    private void Finger(int o, bool down, byte id, float x, float y)
    {
        int px = (int)Math.Round(StickMath.Clamp01(x) * 1919), py = (int)Math.Round(StickMath.Clamp01(y) * 941);
        report[o] = (byte)((down ? 0 : 0x80) | (id & 0x7f));
        report[o + 1] = (byte)px;
        report[o + 2] = (byte)(((px >> 8) & 0x0f) | ((py & 0x0f) << 4));
        report[o + 3] = (byte)(py >> 4);
    }

    public void Dispose()
    {
        closed = true; try { pad.Disconnect(); } catch { }
    }
}
