using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BugJoy;

/// <summary>Bindings mínimos do SDL3 (leitura de DualShock 3, DualShock 4 e DualSense com sensores).</summary>
internal static class Sdl
{
    private const string Dll = "SDL3.dll";
    internal const uint InitGamepad = 0x2000;
    internal const int SensorAccel = 1, SensorGyro = 2;

    // SDL_GamepadType
    internal const int TypePS3 = 4, TypePS4 = 5, TypePS5 = 6;

    // SDL_GamepadButton
    internal const int South = 0, East = 1, West = 2, North = 3, Back = 4, Guide = 5, StartBtn = 6,
        LeftStick = 7, RightStick = 8, LeftShoulder = 9, RightShoulder = 10,
        DpadUp = 11, DpadDown = 12, DpadLeft = 13, DpadRight = 14, Misc1 = 15, Touchpad = 20;

    // SDL_GamepadAxis
    internal const int LeftX = 0, LeftY = 1, RightX = 2, RightY = 3, LeftTrigger = 4, RightTrigger = 5;

    internal static string Str(IntPtr p)
    {
        if (p == IntPtr.Zero) return string.Empty;
        int n = 0;
        while (Marshal.ReadByte(p, n) != 0) n++;
        var b = new byte[n];
        Marshal.Copy(p, b, 0, n);
        return Encoding.UTF8.GetString(b);
    }

    internal static bool Start()
    {
        SDL_SetHint("SDL_JOYSTICK_THREAD", "1");
        SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS3", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS3_SIXAXIS_DRIVER", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS4", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS5", "1");
        SDL_SetHint("SDL_JOYSTICK_ENHANCED_REPORTS", "1");
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS5_PLAYER_LED", "1");
        return SDL_Init(InitGamepad);
    }

    internal static string Error => Str(SDL_GetError());

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_Init(uint flags);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_Quit();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetError();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_UpdateGamepads();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetGamepads(out int count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_free(IntPtr mem);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadTypeForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetGamepadPathForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_OpenGamepad(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void SDL_CloseGamepad(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GamepadConnected(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetGamepadName(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetGamepadPath(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr SDL_GetGamepadSerial(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadType(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ushort SDL_GetGamepadVendor(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ushort SDL_GetGamepadProduct(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadConnectionState(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetGamepadPowerInfo(IntPtr pad, out int percent);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetGamepadPlayerIndex(IntPtr pad, int index);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern short SDL_GetGamepadAxis(IntPtr pad, int axis);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetGamepadButton(IntPtr pad, int button);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint SDL_GetGamepadProperties(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetBooleanProperty(uint props, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.I1)] bool fallback);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SDL_GetNumGamepadTouchpads(IntPtr pad);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetGamepadTouchpadFinger(IntPtr pad, int touchpad, int finger, [MarshalAs(UnmanagedType.I1)] out bool down, out float x, out float y, out float pressure);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GamepadHasSensor(IntPtr pad, int type);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetGamepadSensorEnabled(IntPtr pad, int type, [MarshalAs(UnmanagedType.I1)] bool enabled);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_GetGamepadSensorData(IntPtr pad, int type, [Out] float[] data, int count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_RumbleGamepad(IntPtr pad, ushort low, ushort high, uint ms);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SDL_SetGamepadLED(IntPtr pad, byte r, byte g, byte b);
}

internal static class SdlJoy
{
    private const string Dll = "SDL3.dll";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SDL_GetJoysticks(out int count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SDL_GetJoystickNameForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SDL_GetJoystickPathForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern ushort SDL_GetJoystickVendorForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern ushort SDL_GetJoystickProductForID(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool SDL_IsGamepad(uint id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int SDL_GetGamepadTypeForID(uint id);
}
