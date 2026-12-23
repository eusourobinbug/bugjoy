using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace BugJoy;

/// <summary>
/// Bluetooth do Windows: estado do rádio, busca e pareamento automático do DualShock 4/DualSense,
/// esquecer pareamento e desligar controles sem fio.
/// </summary>
internal static class Bluetooth
{
    private const string Dll = "BluetoothApis.dll";

    [StructLayout(LayoutKind.Sequential)]
    private struct FindRadioParams { public int dwSize; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RadioInfo
    {
        public int dwSize;
        public ulong address;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        public uint ulClassofDevice;
        public ushort lmpSubversion;
        public ushort manufacturer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime { public ushort y, m, dow, d, h, min, s, ms; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DeviceInfo
    {
        public int dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        public int fConnected, fRemembered, fAuthenticated;
        private SystemTime lastSeen, lastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SearchParams
    {
        public int dwSize, fReturnAuthenticated, fReturnRemembered, fReturnUnknown, fReturnConnected, fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AuthParams
    {
        public DeviceInfo deviceInfo;
        public int authenticationMethod, ioCapability, authenticationRequirements;
        public uint numeric;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct AuthResponse
    {
        [FieldOffset(0)] public ulong address;
        [FieldOffset(8)] public int method;
        [FieldOffset(12)] public uint numeric;
        [FieldOffset(44)] public byte negative;
    }

    private delegate bool AuthCallback(IntPtr param, ref AuthParams p);

    [DllImport(Dll, SetLastError = true)] private static extern IntPtr BluetoothFindFirstRadio(ref FindRadioParams p, out IntPtr radio);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothFindNextRadio(IntPtr find, out IntPtr radio);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothGetRadioInfo(IntPtr radio, ref RadioInfo info);
    [DllImport(Dll, SetLastError = true)] private static extern IntPtr BluetoothFindFirstDevice(ref SearchParams p, ref DeviceInfo info);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothFindNextDevice(IntPtr find, ref DeviceInfo info);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothFindDeviceClose(IntPtr find);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothAuthenticateDeviceEx(IntPtr hwnd, IntPtr radio, ref DeviceInfo info, IntPtr oob, int auth);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothRegisterForAuthenticationEx(ref DeviceInfo info, out IntPtr handle, AuthCallback cb, IntPtr param);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothUnregisterAuthentication(IntPtr handle);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothSendAuthenticationResponseEx(IntPtr radio, ref AuthResponse r);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothSetServiceState(IntPtr radio, ref DeviceInfo info, ref Guid svc, int flags);
    [DllImport(Dll, SetLastError = true)] private static extern int BluetoothRemoveDevice(ref ulong address);
    [DllImport(Dll, SetLastError = true)] private static extern bool BluetoothIsDiscoverable(IntPtr radio);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr dev, uint code, ref ulong inBuf, int inLen, IntPtr outBuf, int outLen, out int ret, IntPtr ov);

    private static Guid HidService = new("00001124-0000-1000-8000-00805F9B34FB");
    private const uint IoctlDisconnect = 0x41000C;

    internal sealed class Device
    {
        public string Address { get; set; }
        public string Name { get; set; }
        public bool Paired { get; set; }
        public bool Connected { get; set; }
        public string Kind { get; set; }
    }

    internal static string RadioAddress { get; private set; }

    private static IntPtr OpenRadio()
    {
        var p = new FindRadioParams { dwSize = Marshal.SizeOf(typeof(FindRadioParams)) };
        IntPtr find = BluetoothFindFirstRadio(ref p, out IntPtr radio);
        if (find == IntPtr.Zero) return IntPtr.Zero;
        BluetoothFindRadioClose(find);
        return radio;
    }

    /// <summary>"off" = sem adaptador ou desligado; "on" = pronto.</summary>
    internal static (bool Present, string Name, string Address) Radio()
    {
        try
        {
            IntPtr r = OpenRadio();
            if (r == IntPtr.Zero) return (false, null, null);
            try
            {
                var info = new RadioInfo { dwSize = Marshal.SizeOf(typeof(RadioInfo)) };
                if (BluetoothGetRadioInfo(r, ref info) != 0) return (true, "Bluetooth", null);
                RadioAddress = Mac(info.address);
                return (true, string.IsNullOrWhiteSpace(info.szName) ? "Bluetooth" : info.szName, RadioAddress);
            }
            finally { CloseHandle(r); }
        }
        catch (DllNotFoundException) { return (false, null, null); }
    }

    /// <summary>Adaptadores "CSR" falsificados (0A12:0001) vêm todos com endereço 00:1A:7D:DA:71:xx.</summary>
    internal static bool IsCloneCsr(string address) =>
        address != null && address.StartsWith("00:1A:7D:DA:71", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// O BthPS3 recusou um DualShock 3 nas últimas 24 h porque o nome dele chegou vazio
    /// (o rádio não completou a consulta de nome). Lido do registro de eventos do sistema.
    /// </summary>
    internal static bool Ds3DeniedRecently()
    {
        try
        {
            const string q = "*[System[Provider[@Name='Nefarius BthPS3 Profile Driver'] and (EventID=7) and TimeCreated[timediff(@SystemTime) <= 86400000]]]";
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
                new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, q));
            using var e = reader.ReadEvent();
            return e != null;
        }
        catch { return false; }
    }

    internal static string Mac(ulong a)
    {
        var b = BitConverter.GetBytes(a);
        return $"{b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2}";
    }

    internal static ulong ParseMac(string s)
    {
        string hex = (s ?? "").Replace(":", "").Replace("-", "");
        return hex.Length == 12 ? Convert.ToUInt64(hex, 16) : 0;
    }

    private static string KindOf(string name, uint cod)
    {
        name ??= "";
        if (name.IndexOf("Wireless Controller", StringComparison.OrdinalIgnoreCase) >= 0) return "PlayStation";
        if (name.IndexOf("DualSense", StringComparison.OrdinalIgnoreCase) >= 0) return "DualSense";
        if (name.IndexOf("PLAYSTATION", StringComparison.OrdinalIgnoreCase) >= 0) return "PlayStation";
        if (((cod >> 8) & 0x1f) == 0x05 && ((cod >> 2) & 0x0f) == 0x02) return "Gamepad";
        return null;
    }

    /// <summary>Lista controles conhecidos e (opcionalmente) procura novos por alguns segundos.</summary>
    internal static List<Device> Scan(bool inquiry)
    {
        var list = new List<Device>();
        IntPtr radio = OpenRadio();
        if (radio == IntPtr.Zero) return list;
        try
        {
            var sp = new SearchParams
            {
                dwSize = Marshal.SizeOf(typeof(SearchParams)),
                fReturnAuthenticated = 1, fReturnRemembered = 1, fReturnUnknown = 1, fReturnConnected = 1,
                fIssueInquiry = inquiry ? 1 : 0, cTimeoutMultiplier = (byte)(inquiry ? 6 : 0), hRadio = radio
            };
            var di = new DeviceInfo { dwSize = Marshal.SizeOf(typeof(DeviceInfo)) };
            IntPtr find = BluetoothFindFirstDevice(ref sp, ref di);
            if (find == IntPtr.Zero) return list;
            do
            {
                string kind = KindOf(di.szName, di.ulClassofDevice);
                if (kind != null)
                    list.Add(new Device
                    {
                        Address = Mac(di.Address), Name = string.IsNullOrWhiteSpace(di.szName) ? "Controle" : di.szName,
                        Paired = di.fAuthenticated != 0 || di.fRemembered != 0, Connected = di.fConnected != 0, Kind = kind
                    });
                di = new DeviceInfo { dwSize = Marshal.SizeOf(typeof(DeviceInfo)) };
            } while (BluetoothFindNextDevice(find, ref di));
            BluetoothFindDeviceClose(find);
        }
        finally { CloseHandle(radio); }
        return list;
    }

    /// <summary>Pareia sem PIN (DualShock 4 / DualSense) e liga o serviço HID.</summary>
    internal static string Pair(string address)
    {
        IntPtr radio = OpenRadio();
        if (radio == IntPtr.Zero) return "Bluetooth desligado ou sem adaptador.";
        IntPtr reg = IntPtr.Zero;
        try
        {
            var di = new DeviceInfo { dwSize = Marshal.SizeOf(typeof(DeviceInfo)), Address = ParseMac(address) };
            AuthCallback cb = (IntPtr _, ref AuthParams p) =>
            {
                var r = new AuthResponse { address = p.deviceInfo.Address, method = p.authenticationMethod, numeric = p.numeric, negative = 0 };
                BluetoothSendAuthenticationResponseEx(radio, ref r);
                return true;
            };
            BluetoothRegisterForAuthenticationEx(ref di, out reg, cb, IntPtr.Zero);
            int err = BluetoothAuthenticateDeviceEx(IntPtr.Zero, radio, ref di, IntPtr.Zero, 0x02 /* sem MITM, com vínculo */);
            GC.KeepAlive(cb);
            if (err != 0 && err != 183 /* já pareado */)
                return "O Windows recusou o pareamento (código " + err + "). Coloque o controle em modo de pareamento e tente de novo.";
            int svc = BluetoothSetServiceState(radio, ref di, ref HidService, 1);
            if (svc != 0 && svc != 183) Log.Write("SetServiceState HID: " + svc);
            return null;
        }
        catch (Exception e) { return e.Message; }
        finally
        {
            if (reg != IntPtr.Zero) BluetoothUnregisterAuthentication(reg);
            CloseHandle(radio);
        }
    }

    internal static string Remove(string address)
    {
        ulong a = ParseMac(address);
        int r = BluetoothRemoveDevice(ref a);
        return r == 0 ? null : "Não foi possível remover (código " + r + ").";
    }

    /// <summary>Desliga um controle conectado por Bluetooth (economiza bateria).</summary>
    internal static bool Disconnect(string address)
    {
        ulong a = ParseMac(address);
        if (a == 0) return false;
        IntPtr radio = OpenRadio();
        if (radio == IntPtr.Zero) return false;
        try { return DeviceIoControl(radio, IoctlDisconnect, ref a, 8, IntPtr.Zero, 0, out _, IntPtr.Zero); }
        finally { CloseHandle(radio); }
    }

    /// <summary>Liga/desliga o rádio Bluetooth pela API de rádios do Windows (sem abrir Configurações).</summary>
    internal static bool SetRadio(bool on)
    {
        string state = on ? "On" : "Off";
        string script =
            "Add-Type -AssemblyName System.Runtime.WindowsRuntime;" +
            "$m=([System.WindowsRuntimeSystemExtensions].GetMethods()|?{$_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'})[0];" +
            "function W($o,$t){$k=$m.MakeGenericMethod($t).Invoke($null,@($o));$k.Wait(-1)|Out-Null;$k.Result};" +
            "[Windows.Devices.Radios.Radio,Windows.System.Devices,ContentType=WindowsRuntime]|Out-Null;" +
            "[Windows.Devices.Radios.RadioAccessStatus,Windows.System.Devices,ContentType=WindowsRuntime]|Out-Null;" +
            "W ([Windows.Devices.Radios.Radio]::RequestAccessAsync()) ([Windows.Devices.Radios.RadioAccessStatus])|Out-Null;" +
            "$r=W ([Windows.Devices.Radios.Radio]::GetRadiosAsync()) ([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]]);" +
            "$b=$r|?{$_.Kind -eq 'Bluetooth'};if(!$b){exit 2};" +
            "foreach($x in $b){W ($x.SetStateAsync('" + state + "')) ([Windows.Devices.Radios.RadioAccessStatus])|Out-Null};exit 0";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return false; }
            Thread.Sleep(800);
            return p.ExitCode == 0;
        }
        catch (Exception e) { Log.Write("SetRadio: " + e.Message); return false; }
    }
}
