using System.Runtime.InteropServices;

namespace Cyrix.Server.Remote;

public static class InputInjector
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseMove = 0x0001;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint RightDown = 0x0008;
    private const uint RightUp = 0x0010;
    private const uint MiddleDown = 0x0020;
    private const uint MiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint Absolute = 0x8000;
    private const uint VirtualDesk = 0x4000;

    private const uint KeyUp = 0x0002;
    private const uint ExtendedKey = 0x0001;

    public static void MoveTo(double x, double y) =>
        Send(MouseEvent(MouseMove | Absolute | VirtualDesk, 0, x, y));

    public static void Button(string button, bool down, double x, double y)
    {
        var flags = MouseMove | Absolute | VirtualDesk;

        flags |= button switch
        {
            "right" => down ? RightDown : RightUp,
            "middle" => down ? MiddleDown : MiddleUp,
            _ => down ? LeftDown : LeftUp,
        };

        Send(MouseEvent(flags, 0, x, y));
    }

    public static void Wheel(int delta, double x, double y) =>
        Send(MouseEvent(MouseMove | Absolute | VirtualDesk | MouseWheel, delta, x, y));

    public static void ReleaseButton(string button)
    {
        var flags = button switch
        {
            "right" => RightUp,
            "middle" => MiddleUp,
            _ => LeftUp,
        };

        Send(MouseEvent(flags, 0, 0, 0));
    }

    public static void Key(int virtualKey, bool down)
    {
        if (virtualKey is < 1 or > 254)
        {
            return;
        }

        var flags = down ? 0u : KeyUp;

        if (IsExtendedKey(virtualKey))
        {
            flags |= ExtendedKey;
        }

        Send(new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInputData
                {
                    VirtualKey = (ushort)virtualKey,
                    Flags = flags,
                },
            },
        });
    }

    private static Input MouseEvent(uint flags, int mouseData, double x, double y) =>
        new()
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MouseInputData
                {
                    Dx = AbsoluteCoordinate(x),
                    Dy = AbsoluteCoordinate(y),
                    MouseData = (uint)mouseData,
                    Flags = flags,
                },
            },
        };

    private static int AbsoluteCoordinate(double value) =>
        (int)Math.Round(Math.Clamp(value, 0, 1) * 65535);

    private static bool IsExtendedKey(int virtualKey) =>
        virtualKey is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
            or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x6F or 0x90 or 0xA3 or 0xA5;

    private static void Send(params Input[] inputs)
    {
        if (inputs.Length == 0)
        {
            return;
        }

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;

        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInputData Mouse;

        [FieldOffset(0)]
        public KeyboardInputData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int Dx;

        public int Dy;

        public uint MouseData;

        public uint Flags;

        public uint Time;

        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort VirtualKey;

        public ushort ScanCode;

        public uint Flags;

        public uint Time;

        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int size);
}
