using System.Runtime.InteropServices;
using Windows.Gaming.Input;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

internal static class Controller
{
    public static bool TryRead(out GamepadFrame frame)
    {
        var gamepads = Gamepad.Gamepads;
        bool connected = false;
        foreach (var gamepad in gamepads)
        {
            connected = true;
            frame = Translate(gamepad.GetCurrentReading());
            if (frame != default)
                return true;
        }

        // A virtual or idle device can appear before the Bluetooth controller.
        for (uint index = 0; index < 4; index++)
        {
            if (XInputGetState(index, out var state) != 0)
                continue;
            connected = true;
            frame = Translate(state.Gamepad);
            if (frame != default)
                return true;
        }
        frame = default;
        return connected;
    }

    private static GamepadFrame Translate(GamepadReading value)
    {
        uint buttons = (uint)value.Buttons;
        const uint menuAndView = (uint)(GamepadButtons.Menu | GamepadButtons.View);
        // The WGI button bits are in protocol order, starting at bit zero.
        ushort mask = (ushort)((buttons & 0x3fff) << 2);
        if ((buttons & menuAndView) == menuAndView)
            mask = (ushort)((mask & ~12) | 2);
        return new(mask, Axis(value.LeftThumbstickX), Axis(value.LeftThumbstickY),
            Axis(value.RightThumbstickX), Axis(value.RightThumbstickY),
            (float)value.LeftTrigger, (float)value.RightTrigger);
    }

    private static GamepadFrame Translate(XInputGamepad value)
    {
        uint buttons = value.Buttons;
        // XInput orders D-pad and stick buttons before the face buttons.
        ushort mask = (ushort)(((buttons & 0x000f) << 8) | ((buttons & 0x0030) >> 2) |
            ((buttons & 0x00c0) << 8) | ((buttons & 0x0300) << 4) | ((buttons & 0xf000) >> 8));
        if ((mask & 12) == 12)
            mask = (ushort)((mask & ~12) | 2);
        return new(mask, Axis(Math.Clamp(value.LeftX / 32767d, -1, 1)),
            Axis(Math.Clamp(value.LeftY / 32767d, -1, 1)),
            Axis(Math.Clamp(value.RightX / 32767d, -1, 1)),
            Axis(Math.Clamp(value.RightY / 32767d, -1, 1)),
            value.LeftTrigger / 255f, value.RightTrigger / 255f);
    }

    private static float Axis(double value) => Math.Abs(value) < 0.10 ? 0 : (float)value;

    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    private static extern uint XInputGetState(uint index, out XInputState state);

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint Packet;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short LeftX;
        public short LeftY;
        public short RightX;
        public short RightY;
    }
}
