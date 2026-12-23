using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace BugJoy;

/// <summary>
/// Servidor DSU ("cemuhook"): envia giroscópio e acelerômetro para emuladores
/// (Cemu, Ryujinx, Dolphin, Citra, Yuzu/Suyu, PCSX2, RPCS3...) pela rede local (127.0.0.1).
/// </summary>
internal sealed class DsuServer : IDisposable
{
    private const ushort Proto = 1001;
    private const uint TypeVersion = 0x100000, TypePorts = 0x100001, TypeData = 0x100002;
    private readonly UdpClient udp;
    private readonly uint serverId = (uint)new Random().Next();
    private readonly Thread thread;
    private volatile bool stop;
    private readonly object gate = new();
    private readonly Dictionary<IPEndPoint, Client> clients = new();
    private readonly Slot[] slots = new Slot[4];
    private uint packet;
    internal int Port { get; }
    internal int ClientCount { get { lock (gate) return clients.Count; } }

    private sealed class Client { internal DateTime Seen; internal bool All; internal readonly bool[] Slots = new bool[4]; }

    internal sealed class Slot
    {
        internal bool Connected, Wireless;
        internal byte[] Mac = new byte[6];
        internal int Battery = -1;
        internal bool Charging;
    }

    internal DsuServer(int port)
    {
        Port = port;
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        // Evita que um cliente que fechou derrube o socket com WSAECONNRESET.
        try { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
        for (int i = 0; i < 4; i++) slots[i] = new Slot();
        thread = new Thread(Receive) { IsBackground = true, Name = "BUGjoy DSU" };
        thread.Start();
    }

    internal void SetSlot(int i, bool connected, bool wireless, string serial, int battery, bool charging)
    {
        if (i < 0 || i > 3) return;
        var s = slots[i];
        s.Connected = connected; s.Wireless = wireless; s.Battery = battery; s.Charging = charging;
        s.Mac = ParseMac(serial, i);
    }

    private static byte[] ParseMac(string serial, int i)
    {
        var mac = new byte[6];
        if (!string.IsNullOrEmpty(serial))
        {
            string hex = serial.Replace(":", "").Replace("-", "");
            if (hex.Length == 12)
            {
                try { for (int k = 0; k < 6; k++) mac[k] = Convert.ToByte(hex.Substring(k * 2, 2), 16); return mac; }
                catch { }
            }
        }
        mac[5] = (byte)(i + 1);
        return mac;
    }

    private void Receive()
    {
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (!stop)
        {
            try
            {
                byte[] d = udp.Receive(ref any);
                if (d.Length < 20 || d[0] != 'D' || d[1] != 'S' || d[2] != 'U' || d[3] != 'C') continue;
                uint type = BitConverter.ToUInt32(d, 16);
                var from = new IPEndPoint(any.Address, any.Port);
                if (type == TypeVersion)
                {
                    var r = new byte[2];
                    BitConverter.GetBytes(Proto).CopyTo(r, 0);
                    Send(from, TypeVersion, r);
                }
                else if (type == TypePorts && d.Length >= 24)
                {
                    int n = Math.Min(4, BitConverter.ToInt32(d, 20));
                    for (int k = 0; k < n && 24 + k < d.Length; k++)
                    {
                        int slot = d[24 + k];
                        if (slot > 3) continue;
                        var r = new byte[12];
                        Shared(r, 0, slot);
                        Send(from, TypePorts, r);
                    }
                }
                else if (type == TypeData && d.Length >= 28)
                {
                    lock (gate)
                    {
                        if (!clients.TryGetValue(from, out var c)) clients[from] = c = new Client();
                        c.Seen = DateTime.UtcNow;
                        byte flags = d[20];
                        if (flags == 0) c.All = true;
                        if ((flags & 1) != 0 && d[21] < 4) c.Slots[d[21]] = true;
                        if ((flags & 2) != 0)
                            for (int i = 0; i < 4; i++)
                            {
                                bool eq = true;
                                for (int k = 0; k < 6; k++) if (slots[i].Mac[k] != d[22 + k]) eq = false;
                                if (eq) c.Slots[i] = true;
                            }
                    }
                }
            }
            catch (SocketException) { if (stop) return; }
            catch (ObjectDisposedException) { return; }
            catch (Exception e) { Log.Write("DSU: " + e.Message); }
        }
    }

    private void Shared(byte[] r, int o, int slot)
    {
        var s = slots[slot];
        r[o] = (byte)slot;
        r[o + 1] = (byte)(s.Connected ? 2 : 0);
        r[o + 2] = (byte)(s.Connected ? 2 : 0);   // giroscópio completo
        r[o + 3] = (byte)(s.Connected ? (s.Wireless ? 2 : 1) : 0);
        Array.Copy(s.Mac, 0, r, o + 4, 6);
        r[o + 10] = s.Charging ? (byte)0xEE : s.Battery < 0 ? (byte)0 : s.Battery >= 95 ? (byte)5 : s.Battery >= 70 ? (byte)4 : s.Battery >= 40 ? (byte)3 : s.Battery >= 10 ? (byte)2 : (byte)1;
    }

    /// <summary>Envia o quadro de um controle a todos os emuladores inscritos.</summary>
    internal void Publish(int slot, OutState st, ulong micros)
    {
        if (slot < 0 || slot > 3) return;
        List<IPEndPoint> targets = null;
        lock (gate)
        {
            if (clients.Count == 0) return;
            var now = DateTime.UtcNow;
            var dead = new List<IPEndPoint>();
            foreach (var kv in clients)
            {
                if ((now - kv.Value.Seen).TotalSeconds > 5) { dead.Add(kv.Key); continue; }
                if (kv.Value.All || kv.Value.Slots[slot]) (targets ??= new()).Add(kv.Key);
            }
            foreach (var k in dead) clients.Remove(k);
        }
        if (targets == null) return;

        var r = new byte[80];
        Shared(r, 0, slot);
        r[11] = 1;
        BitConverter.GetBytes(++packet).CopyTo(r, 12);
        Btn b = st.Buttons;
        byte b1 = 0, b2 = 0;
        if ((b & Btn.Left) != 0) b1 |= 0x80; if ((b & Btn.Down) != 0) b1 |= 0x40;
        if ((b & Btn.Right) != 0) b1 |= 0x20; if ((b & Btn.Up) != 0) b1 |= 0x10;
        if ((b & Btn.Options) != 0) b1 |= 0x08; if ((b & Btn.R3) != 0) b1 |= 0x04;
        if ((b & Btn.L3) != 0) b1 |= 0x02; if ((b & Btn.Share) != 0) b1 |= 0x01;
        float l2 = (b & Btn.L2) != 0 ? 1 : st.L2, r2 = (b & Btn.R2) != 0 ? 1 : st.R2;
        if ((b & Btn.Triangle) != 0) b2 |= 0x80; if ((b & Btn.Circle) != 0) b2 |= 0x40;
        if ((b & Btn.Cross) != 0) b2 |= 0x20; if ((b & Btn.Square) != 0) b2 |= 0x10;
        if ((b & Btn.R1) != 0) b2 |= 0x08; if ((b & Btn.L1) != 0) b2 |= 0x04;
        if (r2 > 0.05f) b2 |= 0x02; if (l2 > 0.05f) b2 |= 0x01;
        r[16] = b1; r[17] = b2;
        r[18] = (byte)((b & Btn.PS) != 0 ? 1 : 0);
        r[19] = (byte)((b & Btn.Touch) != 0 ? 1 : 0);
        r[20] = Stick(st.LX); r[21] = Stick(st.LY); r[22] = Stick(st.RX); r[23] = Stick(st.RY);
        r[24] = Dig(b, Btn.Left); r[25] = Dig(b, Btn.Down); r[26] = Dig(b, Btn.Right); r[27] = Dig(b, Btn.Up);
        r[28] = Dig(b, Btn.Triangle); r[29] = Dig(b, Btn.Circle); r[30] = Dig(b, Btn.Cross); r[31] = Dig(b, Btn.Square);
        r[32] = Dig(b, Btn.R1); r[33] = Dig(b, Btn.L1);
        r[34] = (byte)(StickMath.Clamp01(r2) * 255); r[35] = (byte)(StickMath.Clamp01(l2) * 255);
        Touch(r, 36, st.Touch1, 0, st.T1X, st.T1Y);
        Touch(r, 42, st.Touch2, 1, st.T2X, st.T2Y);
        BitConverter.GetBytes(micros).CopyTo(r, 48);
        // Convenção DSU: aceleração em g com sinal invertido; giroscópio em °/s (pitch, yaw, roll).
        BitConverter.GetBytes(-st.Accel[0] / 9.80665f).CopyTo(r, 56);
        BitConverter.GetBytes(-st.Accel[1] / 9.80665f).CopyTo(r, 60);
        BitConverter.GetBytes(-st.Accel[2] / 9.80665f).CopyTo(r, 64);
        BitConverter.GetBytes(st.Gyro[0]).CopyTo(r, 68);
        BitConverter.GetBytes(st.Gyro[1]).CopyTo(r, 72);
        BitConverter.GetBytes(st.Gyro[2]).CopyTo(r, 76);
        foreach (var t in targets) Send(t, TypeData, r);
    }

    private static byte Stick(float v) => (byte)Math.Round((StickMath.Clamp(v) + 1) * 127.5);
    private static byte Dig(Btn b, Btn x) => (byte)((b & x) != 0 ? 255 : 0);

    private static void Touch(byte[] r, int o, bool down, byte id, float x, float y)
    {
        r[o] = (byte)(down ? 1 : 0); r[o + 1] = id;
        BitConverter.GetBytes((ushort)(StickMath.Clamp01(x) * 1919)).CopyTo(r, o + 2);
        BitConverter.GetBytes((ushort)(StickMath.Clamp01(y) * 941)).CopyTo(r, o + 4);
    }

    private void Send(IPEndPoint to, uint type, byte[] payload)
    {
        var p = new byte[16 + 4 + payload.Length];
        p[0] = (byte)'D'; p[1] = (byte)'S'; p[2] = (byte)'U'; p[3] = (byte)'S';
        BitConverter.GetBytes(Proto).CopyTo(p, 4);
        BitConverter.GetBytes((ushort)(p.Length - 16)).CopyTo(p, 6);
        BitConverter.GetBytes(serverId).CopyTo(p, 12);
        BitConverter.GetBytes(type).CopyTo(p, 16);
        payload.CopyTo(p, 20);
        BitConverter.GetBytes(Crc32(p)).CopyTo(p, 8);
        try { udp.Send(p, p.Length, to); } catch { }
    }

    private static readonly uint[] Table = MakeTable();
    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }
    internal static uint Crc32(byte[] d)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in d) c = Table[(c ^ b) & 0xff] ^ (c >> 8);
        return ~c;
    }

    public void Dispose()
    {
        stop = true;
        try { udp.Close(); } catch { }
    }
}
