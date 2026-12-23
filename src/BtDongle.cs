using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BugJoy;

/// <summary>
/// "Bluetooth dedicado": tira o adaptador Bluetooth USB do Windows e entrega ao BUGjoy
/// (driver WinUSB que já vem no Windows, sem certificado nem driver extra). Igual ao que o
/// ScpToolkit fazia: o adaptador passa a servir só para os controles, e o BUGjoy fala
/// direto com ele (src/BtHost.cs). Funciona com adaptadores baratos/falsificados que o
/// Bluetooth do Windows + BthPS3 recusam. "Devolver ao Windows" desfaz tudo.
/// </summary>
internal static class BtDongle
{
    /// <summary>Interface que o WinUSB publica para o adaptador assumido pelo BUGjoy.</summary>
    internal static readonly Guid Interface = new("6C1D1B4E-1B7A-4E8B-9B0F-42554A4F5931");
    private static readonly Guid BthPort = new("0850302A-B344-4FDA-9BE9-90576B8D46F0");
    private static readonly Guid UsbDeviceClass = new("88BAE032-5A81-49F0-BC3D-A4FF138216D6");

    internal sealed class Info
    {
        public string Instance { get; set; }   // USB\VID_xxxx&PID_xxxx\...
        public string Path { get; set; }       // caminho da interface (só quando assumido)
        public bool Owned { get; set; }        // já está com o BUGjoy
    }

    /// <summary>Adaptador Bluetooth USB que o Windows está usando agora (candidato).</summary>
    internal static Info WindowsRadio()
    {
        foreach (var (path, inst) in Interfaces(BthPort))
            if (inst.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) return new Info { Instance = inst, Path = path };
        return null;
    }

    /// <summary>Adaptador já assumido pelo BUGjoy (WinUSB), se estiver conectado.</summary>
    internal static Info Owned()
    {
        foreach (var (path, inst) in Interfaces(Interface)) return new Info { Instance = inst, Path = path, Owned = true };
        return null;
    }

    /// <summary>Teste sem mudar nada: acha o adaptador e confere se o winusb.inf é oferecido.</summary>
    internal static string DryRun()
    {
        var r = WindowsRadio();
        var o = Owned();
        if (o != null) return "assumido: " + o.Instance;
        if (r == null) return "sem adaptador USB";
        using var dev = DeviceSet.Open(r.Instance);
        string inf = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "winusb.inf");
        var d = dev.Probe(inf);
        return r.Instance + " → " + (d ?? "winusb não listado na classe atual (o instalador troca a classe)");
    }

    // ------------------------------------------------------------------
    // Troca de driver (roda como administrador: BUGjoy.exe --bt-takeover / --bt-restore)
    // ------------------------------------------------------------------
    internal static int Takeover(string instance, string hostAddress12)
    {
        try
        {
            if (string.IsNullOrEmpty(instance)) { Log.Write("BT dedicado: sem adaptador."); return 2; }
            using var dev = DeviceSet.Open(instance);
            // 1) O WinUSB lê daqui qual interface publicar.
            using (var key = dev.OpenDeviceParameters())
                key?.SetValue("DeviceInterfaceGUIDs", new[] { Interface.ToString("B") }, RegistryValueKind.MultiString);

            // 2) Instala o WinUSB (winusb.inf do próprio Windows) no adaptador.
            if (!dev.InstallInboxWinUsb(out bool reboot))
            {
                // Desfaz (classe/valor) para o Bluetooth do Windows voltar como estava.
                dev.Dispose();
                Restore(instance);
                return 3;
            }

            // 3) Garante que o WinUSB recarregue com a interface.
            for (int i = 0; i < 30 && Owned() == null; i++) { Thread.Sleep(200); if (i == 10) dev.Restart(); }
            Log.Write("BT dedicado: adaptador assumido " + instance + (reboot ? " (pede reiniciar)" : ""));

            // 4) DS3 pelo cabo passa a gravar o endereço deste adaptador (o Windows não o vê mais).
            if (!string.IsNullOrEmpty(hostAddress12)) DsHidMiniConfig.SetPairing(hostAddress12);
            return Owned() != null ? 0 : 4;
        }
        catch (Exception e) { Log.Write("BT dedicado: " + e); return 1; }
    }

    internal static int Restore(string instance)
    {
        try
        {
            if (string.IsNullOrEmpty(instance)) instance = Owned()?.Instance;
            if (string.IsNullOrEmpty(instance)) return 2;
            using (var dev = DeviceSet.Open(instance))
            {
                using (var key = dev.OpenDeviceParameters()) key?.DeleteValue("DeviceInterfaceGUIDs", false);
                dev.Uninstall();
            }
            DeviceSet.RescanAll(); // o Windows reinstala o driver Bluetooth original sozinho
            DsHidMiniConfig.SetPairing(null);
            Log.Write("BT dedicado: adaptador devolvido ao Windows " + instance);
            return 0;
        }
        catch (Exception e) { Log.Write("BT devolver: " + e); return 1; }
    }

    // ------------------------------------------------------------------
    // SetupAPI
    // ------------------------------------------------------------------
    private static IEnumerable<(string path, string inst)> Interfaces(Guid g)
    {
        var result = new List<(string, string)>();
        IntPtr set = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
        try
        {
            for (int i = 0; i < 32; i++)
            {
                var did = new SpDid { cb = Marshal.SizeOf<SpDid>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did)) break;
                var dd = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, ref dd);
                if (req <= 0) continue;
                IntPtr det = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(det, 8);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, out _, ref dd)) continue;
                    string path = Marshal.PtrToStringUni(det + 4);
                    var sb = new System.Text.StringBuilder(512);
                    SetupDiGetDeviceInstanceId(set, ref dd, sb, sb.Capacity, out _);
                    result.Add((path, sb.ToString()));
                }
                finally { Marshal.FreeHGlobal(det); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    private sealed class DeviceSet : IDisposable
    {
        private readonly IntPtr set;
        private SpDevinfoData data;

        private DeviceSet(IntPtr s, SpDevinfoData d) { set = s; data = d; }

        internal static DeviceSet Open(string instance)
        {
            IntPtr s = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            var d = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
            if (!SetupDiOpenDeviceInfo(s, instance, IntPtr.Zero, 0, ref d))
            {
                int err = Marshal.GetLastWin32Error();
                SetupDiDestroyDeviceInfoList(s);
                throw new InvalidOperationException("Dispositivo não encontrado: " + instance + " (erro " + err + ")");
            }
            return new DeviceSet(s, d);
        }

        internal RegistryKey OpenDeviceParameters()
        {
            IntPtr h = SetupDiCreateDevRegKey(set, ref data, DICS_FLAG_GLOBAL, 0, DIREG_DEV, IntPtr.Zero, null);
            if (h == new IntPtr(-1) || h == IntPtr.Zero) { Log.Write("BT: Device Parameters erro " + Marshal.GetLastWin32Error()); return null; }
            return RegistryKey.FromHandle(new SafeRegistryHandle(h, true));
        }

        /// <summary>Escolhe o "WinUsb Device" do winusb.inf do Windows e instala neste dispositivo.</summary>
        internal bool InstallInboxWinUsb(out bool reboot)
        {
            reboot = false;
            string inf = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "winusb.inf");
            var drv = FindDriver(inf);
            if (drv == null)
            {
                // O winusb.inf é da classe "Dispositivos USB": muda a classe para a lista aceitar.
                Guid usb = UsbDeviceClass;
                string s = usb.ToString("B") + "\0";
                var buf = System.Text.Encoding.Unicode.GetBytes(s);
                IntPtr p = Marshal.AllocHGlobal(buf.Length);
                try { Marshal.Copy(buf, 0, p, buf.Length); SetupDiSetDeviceRegistryProperty(set, ref data, SPDRP_CLASSGUID, p, buf.Length); }
                finally { Marshal.FreeHGlobal(p); }
                data.ClassGuid = usb;
                drv = FindDriver(inf);
            }
            if (drv == null) { Log.Write("BT: winusb.inf não ofereceu driver (erro " + Marshal.GetLastWin32Error() + ")"); return false; }
            var d = drv.Value;
            if (!SetupDiSetSelectedDriver(set, ref data, ref d)) Log.Write("BT: selecionar driver erro " + Marshal.GetLastWin32Error());
            if (!DiInstallDevice(IntPtr.Zero, set, ref data, ref d, 0, out reboot))
            {
                Log.Write("BT: DiInstallDevice erro " + Marshal.GetLastWin32Error());
                return false;
            }
            return true;
        }

        internal string Probe(string inf) => FindDriver(inf)?.Description;

        private SpDrvinfoData? FindDriver(string inf)
        {
            var p = new SpDevinstallParams { cbSize = Marshal.SizeOf<SpDevinstallParams>() };
            if (!SetupDiGetDeviceInstallParams(set, ref data, ref p)) return null;
            p.Flags |= DI_ENUMSINGLEINF;
            p.FlagsEx |= DI_FLAGSEX_ALLOWEXCLUDEDDRVS;
            p.DriverPath = inf;
            if (!SetupDiSetDeviceInstallParams(set, ref data, ref p)) return null;
            SetupDiDestroyDriverInfoList(set, ref data, SPDIT_CLASSDRIVER);
            if (!SetupDiBuildDriverInfoList(set, ref data, SPDIT_CLASSDRIVER)) return null;
            for (int i = 0; i < 16; i++)
            {
                var d = new SpDrvinfoData { cbSize = Marshal.SizeOf<SpDrvinfoData>() };
                if (!SetupDiEnumDriverInfo(set, ref data, SPDIT_CLASSDRIVER, i, ref d)) break;
                if (d.Description.IndexOf("WinUsb", StringComparison.OrdinalIgnoreCase) >= 0) return d;
            }
            return null;
        }

        internal void Restart()
        {
            var pc = new SpPropchangeParams
            {
                cbSize = Marshal.SizeOf<SpClassinstallHeader>(), InstallFunction = DIF_PROPERTYCHANGE,
                StateChange = DICS_PROPCHANGE, Scope = DICS_FLAG_GLOBAL, HwProfile = 0,
            };
            if (SetupDiSetClassInstallParams(set, ref data, ref pc, Marshal.SizeOf<SpPropchangeParams>()))
                SetupDiCallClassInstaller(DIF_PROPERTYCHANGE, set, ref data);
        }

        internal void Uninstall()
        {
            if (!DiUninstallDevice(IntPtr.Zero, set, ref data, 0, out _))
                Log.Write("BT: DiUninstallDevice erro " + Marshal.GetLastWin32Error());
        }

        internal static void RescanAll()
        {
            if (CM_Locate_DevNode(out uint root, null, 0) == 0) CM_Reenumerate_DevNode(root, 1 /* síncrono */);
        }

        private bool disposed;
        public void Dispose() { if (disposed) return; disposed = true; SetupDiDestroyDeviceInfoList(set); }
    }

    // ---------- P/Invoke ----------
    private const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    private const int DICS_FLAG_GLOBAL = 1, DIREG_DEV = 1, DICS_PROPCHANGE = 3, DIF_PROPERTYCHANGE = 0x12;
    private const int SPDIT_CLASSDRIVER = 1, SPDRP_CLASSGUID = 0x8;
    private const int DI_ENUMSINGLEINF = 0x00010000, DI_FLAGSEX_ALLOWEXCLUDEDDRVS = 0x00000800;

    [StructLayout(LayoutKind.Sequential)] private struct SpDid { public int cb; public Guid g; public int f; public IntPtr r; }
    [StructLayout(LayoutKind.Sequential)] private struct SpDevinfoData { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDevinstallParams
    {
        public int cbSize; public int Flags; public int FlagsEx;
        public IntPtr hwndParent, InstallMsgHandler, InstallMsgHandlerContext, FileQueue;
        public UIntPtr ClassInstallReserved; public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDrvinfoData
    {
        public int cbSize; public uint DriverType; public UIntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
        public long DriverDate; public ulong DriverVersion;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SpClassinstallHeader { public int cbSize; public int InstallFunction; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SpPropchangeParams { public int cbSize; public int InstallFunction; public int StateChange; public int Scope; public int HwProfile; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr w, int f);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr g, IntPtr w);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SpDid did);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SpDid did, IntPtr det, int sz, out int req, ref SpDevinfoData dd);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInstanceId(IntPtr s, ref SpDevinfoData d, System.Text.StringBuilder id, int sz, out int req);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiOpenDeviceInfo(IntPtr s, string inst, IntPtr w, int f, ref SpDevinfoData d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiCreateDevRegKey(IntPtr s, ref SpDevinfoData d, int scope, int prof, int type, IntPtr infH, string infSec);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInstallParams(IntPtr s, ref SpDevinfoData d, ref SpDevinstallParams p);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetDeviceInstallParams(IntPtr s, ref SpDevinfoData d, ref SpDevinstallParams p);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiBuildDriverInfoList(IntPtr s, ref SpDevinfoData d, int type);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDriverInfoList(IntPtr s, ref SpDevinfoData d, int type);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiEnumDriverInfo(IntPtr s, ref SpDevinfoData d, int type, int i, ref SpDrvinfoData drv);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetSelectedDriver(IntPtr s, ref SpDevinfoData d, ref SpDrvinfoData drv);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiSetDeviceRegistryProperty(IntPtr s, ref SpDevinfoData d, int prop, IntPtr buf, int size);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiSetClassInstallParams(IntPtr s, ref SpDevinfoData d, ref SpPropchangeParams p, int size);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiCallClassInstaller(int fn, IntPtr s, ref SpDevinfoData d);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool DiInstallDevice(IntPtr hwnd, IntPtr s, ref SpDevinfoData d, ref SpDrvinfoData drv, int flags, out bool reboot);
    [DllImport("newdev.dll", SetLastError = true)] private static extern bool DiUninstallDevice(IntPtr hwnd, IntPtr s, ref SpDevinfoData d, int flags, out bool reboot);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNode(out uint dev, string id, int flags);
    [DllImport("cfgmgr32.dll")] private static extern int CM_Reenumerate_DevNode(uint dev, int flags);
}
