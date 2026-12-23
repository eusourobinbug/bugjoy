using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BugJoy;

/// <summary>
/// Pilha Bluetooth mínima do BUGjoy, falando HCI direto com o adaptador (via WinUSB).
/// Só o necessário para o DualShock 3: aceitar a conexão que o controle inicia, abrir os
/// canais L2CAP de HID (controle 0x11 e interrupção 0x13), ligar o envio de dados e ler
/// os relatórios. Sem consulta de nome, sem autenticação — por isso funciona em
/// adaptadores que o Bluetooth do Windows não consegue usar com o DS3.
/// </summary>
internal sealed class BtHost : IDisposable
{
    private readonly SafeFileHandle file;
    private readonly IntPtr usb;
    private readonly byte epEvents, epAclIn, epAclOut;
    private readonly Thread evThread, aclThread;
    private volatile bool stop;
    private readonly object writeGate = new();
    private readonly ConcurrentDictionary<ushort, BtDs3> links = new();
    private readonly Dictionary<string, bool> roleSwitchFailed = new();
    private readonly AutoResetEvent cmdDone = new(false);
    private ushort waitingOpcode;
    private byte[] lastReturn;
    private byte sigId = 1;

    internal string Address { get; private set; }
    internal string Path { get; }
    internal string Error { get; private set; }
    internal bool Alive => !stop && Error == null;

    /// <summary>Controles conectados e prontos.</summary>
    internal IEnumerable<BtDs3> Devices => links.Values.Where(d => d.Ready);

    private BtHost(string path, SafeFileHandle f, IntPtr u, byte ev, byte ain, byte aout)
    {
        Path = path; file = f; usb = u; epEvents = ev; epAclIn = ain; epAclOut = aout;
        evThread = new Thread(EventLoop) { IsBackground = true, Name = "BT eventos", Priority = ThreadPriority.AboveNormal };
        aclThread = new Thread(AclLoop) { IsBackground = true, Name = "BT dados", Priority = ThreadPriority.AboveNormal };
    }

    internal static BtHost Open(string path)
    {
        var f = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080 /* OVERLAPPED|NORMAL */, IntPtr.Zero);
        if (f.IsInvalid) throw new InvalidOperationException("Não abriu o adaptador (erro " + Marshal.GetLastWin32Error() + "). Outro programa está usando?");
        if (!WinUsb_Initialize(f, out IntPtr u)) { int e = Marshal.GetLastWin32Error(); f.Dispose(); throw new InvalidOperationException("WinUSB erro " + e); }
        byte ev = 0, ain = 0, aout = 0;
        if (WinUsb_QueryInterfaceSettings(u, 0, out UsbInterfaceDescriptor desc))
            for (byte i = 0; i < desc.bNumEndpoints; i++)
                if (WinUsb_QueryPipe(u, 0, i, out PipeInfo p))
                {
                    bool input = (p.PipeId & 0x80) != 0;
                    if (p.PipeType == 3 && input && ev == 0) ev = p.PipeId;        // interrupção: eventos HCI
                    else if (p.PipeType == 2 && input && ain == 0) ain = p.PipeId; // bulk in: ACL
                    else if (p.PipeType == 2 && !input && aout == 0) aout = p.PipeId;
                }
        if (ev == 0 || ain == 0 || aout == 0)
        {
            WinUsb_Free(u); f.Dispose();
            throw new InvalidOperationException("O adaptador não parece um rádio Bluetooth (endpoints não encontrados).");
        }
        var host = new BtHost(path, f, u, ev, ain, aout);
        host.Start();
        return host;
    }

    private void Start()
    {
        evThread.Start();
        aclThread.Start();
        if (Cmd(0x0C03) == null) Thread.Sleep(300);                      // Reset
        var addr = Cmd(0x1009);                                           // Read_BD_ADDR
        if (addr != null && addr.Length >= 7 && addr[0] == 0)
            Address = string.Join(":", Enumerable.Range(0, 6).Select(i => addr[6 - i].ToString("X2")));
        var name = new byte[248];
        System.Text.Encoding.ASCII.GetBytes("BUGjoy").CopyTo(name, 0);
        Cmd(0x0C13, name);                                                // Write_Local_Name
        Cmd(0x0C24, 0x08, 0x05, 0x00);                                    // Class of Device (genérico)
        Cmd(0x0C20, 0x00);                                                // sem autenticação
        Cmd(0x0C16, 0x00, 0x7D);                                          // Connection_Accept_Timeout ~20 s
        Cmd(0x0C1A, 0x02);                                                // Page scan: aceita conexões
        if (Address == null) Error = "O adaptador não respondeu.";
        Log.Write("BT próprio: adaptador " + (Address ?? "sem resposta") + " pronto para controles.");
    }

    // ------------------------------------------------------------------
    // HCI
    // ------------------------------------------------------------------
    /// <summary>Envia um comando HCI e espera o "Command Complete" (até 1,5 s).</summary>
    private byte[] Cmd(ushort opcode, params byte[] param)
    {
        lock (cmdDone)
        {
            waitingOpcode = opcode; lastReturn = null;
            cmdDone.Reset();
            if (!SendCmd(opcode, param)) return null;
            return cmdDone.WaitOne(1500) ? lastReturn : null;
        }
    }

    private bool SendCmd(ushort opcode, params byte[] param)
    {
        var buf = new byte[3 + param.Length];
        buf[0] = (byte)opcode; buf[1] = (byte)(opcode >> 8); buf[2] = (byte)param.Length;
        Array.Copy(param, 0, buf, 3, param.Length);
        var setup = new SetupPacket { RequestType = 0x20, Request = 0, Value = 0, Index = 0, Length = (ushort)buf.Length };
        lock (writeGate)
            return WinUsb_ControlTransfer(usb, setup, buf, (uint)buf.Length, out _, IntPtr.Zero);
    }

    private void EventLoop()
    {
        var buf = new byte[512];
        var stream = new List<byte>(1024);
        while (!stop)
        {
            if (!WinUsb_ReadPipe(usb, epEvents, buf, (uint)buf.Length, out uint n, IntPtr.Zero))
            {
                if (stop) return;
                int err = Marshal.GetLastWin32Error();
                Error = "Adaptador desconectado (erro " + err + ")."; Log.Write("BT próprio: " + Error);
                stop = true; return;
            }
            for (int i = 0; i < n; i++) stream.Add(buf[i]);
            while (stream.Count >= 2 && stream.Count >= 2 + stream[1])
            {
                byte code = stream[0]; int len = stream[1];
                var p = stream.GetRange(2, len).ToArray();
                stream.RemoveRange(0, 2 + len);
                try { OnEvent(code, p); } catch (Exception e) { Log.Write("BT evento: " + e.Message); }
            }
        }
    }

    private static string Mac(byte[] p, int o) => string.Join(":", Enumerable.Range(0, 6).Select(i => p[o + 5 - i].ToString("X2")));

    private void OnEvent(byte code, byte[] p)
    {
        switch (code)
        {
            case 0x0E: // Command Complete: [num][opcode lo][hi][retorno...]
                if (p.Length >= 3 && (p[1] | (p[2] << 8)) == waitingOpcode)
                {
                    lastReturn = p.Skip(3).ToArray();
                    cmdDone.Set();
                }
                break;
            case 0x0F: // Command Status: [status][num][opcode]
                if (p.Length >= 4 && (p[2] | (p[3] << 8)) == waitingOpcode) { lastReturn = new[] { p[0] }; cmdDone.Set(); }
                break;
            case 0x04: // Connection Request: [bdaddr 6][cod 3][tipo]
            {
                string mac = Mac(p, 0);
                byte role = roleSwitchFailed.ContainsKey(mac) ? (byte)0x01 : (byte)0x00;
                var a = new byte[7]; Array.Copy(p, 0, a, 0, 6); a[6] = role;
                SendCmd(0x0409, a); // Accept_Connection_Request
                Log.Write($"BT próprio: {mac} pediu conexão (aceitando, papel {role}).");
                break;
            }
            case 0x03: // Connection Complete: [status][handle 2][bdaddr 6][tipo][enc]
            {
                string mac = Mac(p, 3);
                ushort h = (ushort)((p[1] | (p[2] << 8)) & 0x0FFF);
                if (p[0] != 0)
                {
                    roleSwitchFailed[mac] = !roleSwitchFailed.ContainsKey(mac); // tenta o outro papel na próxima
                    Log.Write($"BT próprio: conexão de {mac} falhou (status 0x{p[0]:X2}).");
                    break;
                }
                links[h] = new BtDs3(this, h, mac);
                Log.Write($"BT próprio: {mac} conectado (handle {h}).");
                break;
            }
            case 0x05: // Disconnection Complete: [status][handle 2][motivo]
            {
                ushort h = (ushort)((p[1] | (p[2] << 8)) & 0x0FFF);
                if (links.TryRemove(h, out var d)) { d.Gone = true; Log.Write($"BT próprio: {d.Mac} desconectado (motivo 0x{p[3]:X2})."); }
                break;
            }
            case 0x17: // Link Key Request → não temos chave (o DS3 não usa)
                SendCmd(0x040C, p.Take(6).ToArray());
                break;
            case 0x16: // PIN Code Request → recusa
                SendCmd(0x040E, p.Take(6).ToArray());
                break;
        }
    }

    // ------------------------------------------------------------------
    // ACL / L2CAP
    // ------------------------------------------------------------------
    private void AclLoop()
    {
        var buf = new byte[4096];
        var stream = new List<byte>(8192);
        var partial = new Dictionary<ushort, List<byte>>();
        while (!stop)
        {
            if (!WinUsb_ReadPipe(usb, epAclIn, buf, (uint)buf.Length, out uint n, IntPtr.Zero)) { if (stop) return; Thread.Sleep(50); continue; }
            for (int i = 0; i < n; i++) stream.Add(buf[i]);
            while (stream.Count >= 4)
            {
                int len = stream[2] | (stream[3] << 8);
                if (stream.Count < 4 + len) break;
                ushort hf = (ushort)(stream[0] | (stream[1] << 8));
                ushort h = (ushort)(hf & 0x0FFF);
                int pb = (hf >> 12) & 0x3;
                var data = stream.GetRange(4, len);
                stream.RemoveRange(0, 4 + len);
                // Remonta L2CAP que vem em mais de um pacote ACL.
                if (pb == 0x1 && partial.TryGetValue(h, out var acc)) acc.AddRange(data);
                else partial[h] = acc = new List<byte>(data);
                if (acc.Count >= 4 && acc.Count >= 4 + (acc[0] | (acc[1] << 8)))
                {
                    var frame = acc.ToArray();
                    partial.Remove(h);
                    if (links.TryGetValue(h, out var dev))
                        try { dev.OnL2cap(frame); } catch (Exception e) { Log.Write("BT L2CAP: " + e.Message); }
                }
            }
        }
    }

    internal void SendL2cap(ushort handle, ushort cid, byte[] payload)
    {
        var buf = new byte[8 + payload.Length];
        ushort hf = (ushort)(handle | 0x2000); // primeiro pacote, ponto-a-ponto
        buf[0] = (byte)hf; buf[1] = (byte)(hf >> 8);
        int l2 = payload.Length + 4;
        buf[2] = (byte)l2; buf[3] = (byte)(l2 >> 8);
        buf[4] = (byte)payload.Length; buf[5] = (byte)(payload.Length >> 8);
        buf[6] = (byte)cid; buf[7] = (byte)(cid >> 8);
        Array.Copy(payload, 0, buf, 8, payload.Length);
        lock (writeGate) WinUsb_WritePipe(usb, epAclOut, buf, (uint)buf.Length, out _, IntPtr.Zero);
    }

    internal byte NextSigId() { lock (writeGate) { if (++sigId == 0) sigId = 1; return sigId; } }

    internal void Disconnect(ushort handle) => SendCmd(0x0406, (byte)handle, (byte)(handle >> 8), 0x13);

    public void Dispose()
    {
        stop = true;
        foreach (var h in links.Keys.ToList()) Disconnect(h);
        Thread.Sleep(80);
        try { WinUsb_AbortPipe(usb, epEvents); WinUsb_AbortPipe(usb, epAclIn); } catch { }
        evThread.Join(500); aclThread.Join(500);
        WinUsb_Free(usb);
        file.Dispose();
    }

    // ---------- WinUSB ----------
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SetupPacket { public byte RequestType, Request; public ushort Value, Index, Length; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct UsbInterfaceDescriptor { public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints, bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PipeInfo { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Initialize(SafeFileHandle f, out IntPtr h);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Free(IntPtr h);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryInterfaceSettings(IntPtr h, byte alt, out UsbInterfaceDescriptor d);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryPipe(IntPtr h, byte alt, byte index, out PipeInfo p);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_ControlTransfer(IntPtr h, SetupPacket s, byte[] buf, uint len, out uint done, IntPtr ov);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_ReadPipe(IntPtr h, byte pipe, byte[] buf, uint len, out uint done, IntPtr ov);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_WritePipe(IntPtr h, byte pipe, byte[] buf, uint len, out uint done, IntPtr ov);
    [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_AbortPipe(IntPtr h, byte pipe);
}

/// <summary>Um DualShock 3 conectado pela pilha própria.</summary>
internal sealed class BtDs3
{
    private readonly BtHost host;
    internal readonly ushort Handle;
    internal readonly string Mac;
    internal volatile bool Gone;

    // canais L2CAP: nosso CID → (CID do controle, PSM, configurado nos dois sentidos)
    private sealed class Chan { public ushort Remote; public ushort Psm; public bool InDone, OutDone; }
    private readonly Dictionary<ushort, Chan> chans = new();
    private ushort nextCid = 0x0040;
    private bool enabled;

    private readonly object gate = new();
    private readonly byte[] report = new byte[49];
    private long lastReport;
    private byte[] lastOut;
    private long lastOutAt;

    internal BtDs3(BtHost h, ushort handle, string mac) { host = h; Handle = handle; Mac = mac; }

    internal bool Ready => !Gone && enabled && lastReport != 0;

    private Chan Control { get { lock (chans) return chans.Values.FirstOrDefault(c => c.Psm == 0x11); } }

    internal void OnL2cap(byte[] f)
    {
        int len = f[0] | (f[1] << 8);
        ushort cid = (ushort)(f[2] | (f[3] << 8));
        if (cid == 0x0001) { lock (chans) Signal(f, 4, len); return; }
        Chan ch;
        lock (chans) if (!chans.TryGetValue(cid, out ch)) return;
        if (ch.Psm == 0x13 && len >= 2 && f[4] == 0xA1 && f[5] == 0x01)
        {
            lock (gate)
            {
                Array.Clear(report, 0, report.Length);
                Array.Copy(f, 5, report, 0, Math.Min(report.Length, len - 1));
                lastReport = Environment.TickCount;
            }
        }
    }

    private void Signal(byte[] f, int o, int len)
    {
        int end = o + len;
        while (o + 4 <= end)
        {
            byte code = f[o], id = f[o + 1];
            int clen = f[o + 2] | (f[o + 3] << 8);
            int d = o + 4;
            ushort U(int i) => (ushort)(f[d + i] | (f[d + i + 1] << 8));
            switch (code)
            {
                case 0x02: // Connection Request: psm, scid
                {
                    ushort psm = U(0), scid = U(2), ours = nextCid++;
                    chans[ours] = new Chan { Remote = scid, Psm = psm };
                    Sig(0x03, id, ours, scid, 0, 0);                 // Connection Response: sucesso
                    Sig(0x04, host.NextSigId(), scid, 0);           // nossa Configuration Request (padrões)
                    break;
                }
                case 0x04: // Configuration Request: dcid (nosso), flags, opções
                {
                    ushort dcid = U(0);
                    if (chans.TryGetValue(dcid, out var ch)) { Sig(0x05, id, ch.Remote, 0, 0); ch.InDone = true; Check(); }
                    break;
                }
                case 0x05: // Configuration Response: scid (nosso), flags, resultado
                {
                    if (chans.TryGetValue(U(0), out var ch)) { ch.OutDone = true; Check(); }
                    break;
                }
                case 0x06: // Disconnection Request: dcid (nosso), scid
                {
                    ushort dcid = U(0), scid = U(2);
                    chans.Remove(dcid);
                    Sig(0x07, id, dcid, scid);
                    break;
                }
                case 0x0A: // Information Request → não suportado
                    Sig(0x0B, id, U(0), 0x0001);
                    break;
            }
            o = d + clen;
        }
    }

    private void Sig(byte code, byte id, params ushort[] words)
    {
        var p = new byte[4 + words.Length * 2];
        p[0] = code; p[1] = id; p[2] = (byte)(words.Length * 2); p[3] = 0;
        for (int i = 0; i < words.Length; i++) { p[4 + i * 2] = (byte)words[i]; p[5 + i * 2] = (byte)(words[i] >> 8); }
        host.SendL2cap(Handle, 0x0001, p);
    }

    /// <summary>Com os dois canais prontos, liga o envio contínuo de relatórios do DS3.</summary>
    private void Check()
    {
        if (enabled) return;
        var c = Control;
        var i = chans.Values.FirstOrDefault(x => x.Psm == 0x13);
        if (c == null || i == null || !(c.InDone && c.OutDone && i.InDone && i.OutDone)) return;
        enabled = true;
        host.SendL2cap(Handle, c.Remote, new byte[] { 0x53, 0xF4, 0x42, 0x03, 0x00, 0x00 }); // SET_REPORT feature 0xF4
        Log.Write("BT próprio: DualShock 3 " + Mac + " pronto.");
    }

    /// <summary>Copia o último relatório (mesmo formato do USB: [0] = 0x01).</summary>
    internal bool Read(byte[] o)
    {
        lock (gate)
        {
            if (lastReport == 0 || Environment.TickCount - lastReport > 1500) return false;
            Array.Copy(report, o, report.Length);
            return true;
        }
    }

    /// <summary>Vibração (motor grande 0–255, pequeno liga/desliga) e luz do jogador (0–3).</summary>
    internal void SetOutput(byte large, bool small, int player)
    {
        var c = Control;
        if (c == null || !enabled) return;
        var e = new byte[50];
        e[0] = 0x52; e[1] = 0x01;            // SET_REPORT output, relatório 1
        byte[] fx =
        {
            0x00, 0xff, 0x00, 0xff, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00,
            0xff, 0x27, 0x10, 0x00, 0x32,
            0xff, 0x27, 0x10, 0x00, 0x32,
            0xff, 0x27, 0x10, 0x00, 0x32,
            0xff, 0x27, 0x10, 0x00, 0x32,
            0x00, 0x00, 0x00, 0x00, 0x00,
        };
        fx[2] = (byte)(small ? 1 : 0);
        fx[4] = large;
        fx[9] = (byte)(0x02 << (player & 3));
        Array.Copy(fx, 0, e, 2, fx.Length);
        long now = Environment.TickCount;
        bool same = lastOut != null && lastOut.SequenceEqual(e);
        if (same && (large == 0 && !small || now - lastOutAt < 1000)) return; // repete só para manter a vibração
        lastOut = e; lastOutAt = now;
        host.SendL2cap(Handle, c.Remote, e);
    }

    internal void Disconnect() => host.Disconnect(Handle);
}
