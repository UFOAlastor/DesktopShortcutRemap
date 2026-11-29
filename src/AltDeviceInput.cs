using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    // A second observation of Alt from the keyboard device. Only left/right Alt
    // transitions enter the state machine; other raw keys are discarded.
    internal sealed class AltDeviceInput : NativeWindow, IDisposable
    {
        private const int WmInput = 0x00FF, WmInputDeviceChange = 0x00FE;
        private const uint DesktopSwitch = 0x0020;
        private readonly RemapStateMachine state;
        private readonly WinEventProc desktopChanged;
        private IntPtr desktopHook;
        private bool registered;

        internal AltDeviceInput(RemapStateMachine state)
        {
            this.state = state;
            desktopChanged = delegate { state.ResetAlt(); };
            try
            {
                CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
                desktopHook = SetWinEventHook(DesktopSwitch, DesktopSwitch, IntPtr.Zero, desktopChanged, 0, 0, 0);
                if (desktopHook == IntPtr.Zero) throw new Win32Exception();
                // RIDEV_INPUTSINK | RIDEV_DEVNOTIFY, with normal keyboard messages preserved.
                registered = Register(0x2100, Handle);
                if (!registered) throw new Win32Exception();
            }
            catch { Dispose(); throw; }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmInput)
            {
                RawKeyboard packet;
                uint size = 48; // sizeof(RAWINPUT) on x64; a keyboard packet needs the first 40 bytes.
                uint copied = GetRawInputData(message.LParam, 0x10000003, out packet, ref size, 24);
                if (copied >= 40 && copied <= 48
                    && packet.Type == 1 && packet.Device != IntPtr.Zero && !InputHooks.IsShortcutTag(packet.Extra))
                {
                    Modifiers side;
                    switch (packet.Key)
                    {
                        case 0x12: side = (packet.Flags & 2) == 0 ? Modifiers.LeftAlt : Modifiers.RightAlt; break;
                        case 0xA4: side = Modifiers.LeftAlt; break;
                        case 0xA5: side = Modifiers.RightAlt; break;
                        default: side = Modifiers.None; break;
                    }
                    if (side != Modifiers.None) state.ObserveDeviceAlt(side, (packet.Flags & 1) == 0, GetMessageTime());
                }
            }
            else if (message.Msg == WmInputDeviceChange && message.WParam == new IntPtr(2))
                state.ResetAlt(); // A disconnected keyboard may never send its break.
            base.WndProc(ref message);
        }

        private static bool Register(uint flags, IntPtr target)
        {
            var keyboard = new RawInputDevice { Page = 1, Usage = 6, Flags = flags, Target = target };
            return RegisterRawInputDevices(ref keyboard, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
        }

        public void Dispose()
        {
            if (registered) { Register(1, IntPtr.Zero); registered = false; }
            if (desktopHook != IntPtr.Zero) { UnhookWinEvent(desktopHook); desktopHook = IntPtr.Zero; }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice { public ushort Page, Usage; public uint Flags; public IntPtr Target; }

        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct RawKeyboard
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public IntPtr Device;
            [FieldOffset(26)] public ushort Flags;
            [FieldOffset(30)] public ushort Key;
            [FieldOffset(36)] public uint Extra;
        }

        private delegate void WinEventProc(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(ref RawInputDevice device, uint count, uint size);
        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr input, uint command, out RawKeyboard packet, ref uint size, uint headerSize);
        [DllImport("user32.dll")] private static extern int GetMessageTime();
    }
}
