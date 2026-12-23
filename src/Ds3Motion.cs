using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BugJoy;

/// <summary>
/// Acelerômetro do DualShock 3 lido direto do DsHidMini (modo SXS).
/// O SDL não entrega os sensores do DS3 no Windows; o DsHidMini publica o relatório
/// completo do controle no "feature report" 0 (igual ao sixaxis.sys da Sony), onde
/// os eixos do acelerômetro ficam em 10 bits little-endian, centro ≈ 511, 113 = 1 g.
/// </summary>
internal sealed class Ds3Motion : IDisposable
{
    [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);

    private const float G = 9.80665f;
    private readonly SafeFileHandle handle;
    private readonly Thread thread;
    private volatile bool stop;
    private readonly object gate = new();
    private readonly float[] accel = new float[3];
    private long stamp;
    private int failures;

    private Ds3Motion(SafeFileHandle h)
    {
        handle = h;
        thread = new Thread(Loop) { IsBackground = true, Name = "DS3 motion", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// <summary>Abre o caminho HID do controle. Devolve null se o driver não tiver o relatório.</summary>
    internal static Ds3Motion TryOpen(string hidPath)
    {
        if (string.IsNullOrEmpty(hidPath) || !hidPath.StartsWith(@"\\?\hid", StringComparison.OrdinalIgnoreCase)) return null;
        var h = CreateFile(hidPath, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) h = CreateFile(hidPath, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) { Log.Write("DS3 sensor: não abriu " + hidPath + " erro " + Marshal.GetLastWin32Error()); return null; }
        var buf = new byte[50];
        if (!HidD_GetFeature(h, buf, buf.Length) || !Parse(buf, new float[3]))
        {
            Log.Write("DS3 sensor: driver sem relatório de movimento (deixe o DsHidMini no modo SXS).");
            h.Dispose();
            return null;
        }
        return new Ds3Motion(h);
    }

    /// <summary>Converte para o mesmo referencial do SDL (m/s²; controle deitado = +Y).</summary>
    internal static bool Parse(byte[] b, float[] o)
    {
        int x = b[42] | (b[43] << 8), y = b[44] | (b[45] << 8), z = b[46] | (b[47] << 8);
        if (x > 1023 || y > 1023 || z > 1023 || (x == 0 && y == 0 && z == 0)) return false;
        o[0] = (x - 511) / 113f * G;
        o[1] = -(z - 511) / 113f * G;
        o[2] = -(y - 511) / 113f * G;
        return true;
    }

    private void Loop()
    {
        var buf = new byte[50];
        var tmp = new float[3];
        while (!stop)
        {
            buf[0] = 0;
            if (HidD_GetFeature(handle, buf, buf.Length) && Parse(buf, tmp))
            {
                lock (gate) { Array.Copy(tmp, accel, 3); stamp = Environment.TickCount; }
                failures = 0;
                Thread.Sleep(4);
            }
            else
            {
                if (++failures > 250) return; // controle saiu
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>Último valor (até 0,5 s de idade).</summary>
    internal bool Read(float[] o)
    {
        lock (gate)
        {
            if (stamp == 0 || Environment.TickCount - stamp > 500) return false;
            Array.Copy(accel, o, 3);
            return true;
        }
    }

    public void Dispose()
    {
        stop = true;
        try { thread.Join(300); } catch { }
        handle.Dispose();
    }
}
