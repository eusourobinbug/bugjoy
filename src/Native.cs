using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace BugJoy;

internal static class Native
{
    [DllImport("winmm.dll")] internal static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] internal static extern uint timeEndPeriod(uint ms);

    // ---------- Interfaces HID de controles Sony presentes (para detectar conexão) ----------
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr w, int f);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SpDid did);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SpDid did, IntPtr det, int sz, out int req, IntPtr di);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [StructLayout(LayoutKind.Sequential)] private struct SpDid { public int cb; public Guid g; public int f; public IntPtr r; }

    private static readonly string[] SonyPads = { "pid_0268", "pid_05c4", "pid_09cc", "pid_0ba0", "pid_0ce6", "pid_0df2" };

    /// <summary>Caminhos HID (minúsculos) de controles PlayStation físicos conectados agora.</summary>
    internal static System.Collections.Generic.List<string> SonyHidPaths()
    {
        var list = new System.Collections.Generic.List<string>();
        HidD_GetHidGuid(out Guid g);
        IntPtr set = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x12); // PRESENT | INTERFACEDEVICE
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
        try
        {
            for (int i = 0; i < 256; i++)
            {
                var did = new SpDid { cb = Marshal.SizeOf<SpDid>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did)) break;
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr det = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(det, 8); // cbSize de SP_DEVICE_INTERFACE_DETAIL_DATA_W em 64 bits
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, out req, IntPtr.Zero)) continue;
                    string path = (Marshal.PtrToStringUni(det + 4) ?? "").ToLowerInvariant();
                    if (path.Contains("vid_054c") && Array.Exists(SonyPads, path.Contains)) list.Add(path);
                }
                finally { Marshal.FreeHGlobal(det); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    // ---------- Mouse (giroscópio / touchpad) ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public MOUSEINPUT mi; }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint n, INPUT[] inputs, int size);

    internal const uint MouseMove = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;

    internal static void Mouse(int dx, int dy, uint flags = MouseMove)
    {
        var i = new INPUT[1];
        i[0].type = 0;
        i[0].mi.dx = dx; i[0].mi.dy = dy; i[0].mi.dwFlags = flags;
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }

    // ---------- Janela em primeiro plano (perfis automáticos) ----------
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    internal static string ForegroundExe()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid == 0) return null;
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName + ".exe";
        }
        catch { return null; }
    }

    // ---------- Árvore de dispositivos (detecta controles virtuais do ViGEm) ----------
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint inst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint inst, StringBuilder buf, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint inst, uint prop, out uint type, byte[] buf, ref uint len, uint flags);
    private const uint CM_DRP_SERVICE = 0x05, CM_DRP_HARDWAREID = 0x02;

    /// <summary>Converte o caminho HID (\\?\hid#vid_054c&amp;pid_05c4#...#{guid}) em ID de instância.</summary>
    internal static string InstanceFromPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string p = path;
        if (p.StartsWith(@"\\?\")) p = p.Substring(4);
        int guid = p.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) p = p.Substring(0, guid);
        return p.Replace('#', '\\').ToUpperInvariant();
    }

    private static string Prop(uint inst, uint prop)
    {
        uint len = 1024;
        var buf = new byte[len];
        if (CM_Get_DevNode_Registry_PropertyW(inst, prop, out _, buf, ref len, 0) != 0) return "";
        return Encoding.Unicode.GetString(buf, 0, (int)Math.Max(0, len)).Replace('\0', ' ').Trim();
    }

    /// <summary>Verdadeiro se o dispositivo (ou um ancestral) pertence ao barramento virtual ViGEm.</summary>
    internal static bool IsVirtual(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId)) return false;
        try
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0) return false;
            for (int depth = 0; depth < 6; depth++)
            {
                string svc = Prop(node, CM_DRP_SERVICE), hw = Prop(node, CM_DRP_HARDWAREID);
                if (svc.IndexOf("ViGEm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    hw.IndexOf("ViGEm", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (CM_Get_Parent(out uint parent, node, 0) != 0) break;
                node = parent;
            }
        }
        catch { }
        return false;
    }

    /// <summary>ID do dispositivo-pai USB/Bluetooth (o que o HidHide deve esconder).</summary>
    internal static string Parent(string instanceId)
    {
        try
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0) return null;
            if (CM_Get_Parent(out uint parent, node, 0) != 0) return null;
            var sb = new StringBuilder(512);
            return CM_Get_Device_IDW(parent, sb, sb.Capacity, 0) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool IsUserAnAdmin();
}
