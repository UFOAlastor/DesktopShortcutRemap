using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace DesktopGameRemap
{
    internal sealed class InputHooks : IDisposable
    {
        private const int KeyboardHook = 13, MouseHook = 14;
        private const uint KeyDown = 0x0100, KeyUp = 0x0101, SysKeyDown = 0x0104, SysKeyUp = 0x0105;
        private const uint XDown = 0x020B, XUp = 0x020C, Quit = 0x0012, Timer = 0x0113;
        private const uint SendPending = 0x8001, BeginStop = 0x8002;
        private const int DrainMilliseconds = 200;
        private const ushort VkTab = 0x09, VkShift = 0x10, VkControl = 0x11, VkAlt = 0x12;
        private const ushort VkLWin = 0x5B, VkRWin = 0x5C, VkLShift = 0xA0, VkRShift = 0xA1;
        private const ushort VkLControl = 0xA2, VkRControl = 0xA3, VkLAlt = 0xA4, VkRAlt = 0xA5;
        private const ushort MenuMask = 0xE8; // Unassigned VK; masks a restored Alt press without typing a character.
        private const uint ExtendedFlag = 1, KeyUpFlag = 2;

        private readonly ForegroundPolicy policy;
        private readonly object lifecycle = new object();
        private readonly HookProc keyboardProc;
        private readonly HookProc mouseProc;
        private readonly Pending[] queue = new Pending[32];
        private readonly NativeInput[] altBatch = new NativeInput[8];
        private readonly NativeInput[] winBatch = new NativeInput[4];
        private readonly int inputSize = Marshal.SizeOf(typeof(NativeInput));
        private Thread worker;
        private uint threadId;
        private volatile bool stopping;
        private bool disposed;
        private volatile string status = "Not started";

        // These fields are accessed only on the hook thread.
        private RemapStateMachine state;
        private int head, count;
        private bool wakePosted, active;

        public volatile bool Paused;
        public volatile int SideButton = 2;
        public string Status { get { return status; } }

        public InputHooks(ForegroundPolicy policy)
        {
            if (policy == null) throw new ArgumentNullException("policy");
            this.policy = policy;
            keyboardProc = OnKeyboard;
            mouseProc = OnMouse;
        }

        public void Start()
        {
            lock (lifecycle)
            {
                if (disposed) throw new ObjectDisposedException("InputHooks");
                if (worker != null) return;
                using (var ready = new ManualResetEvent(false))
                {
                    worker = new Thread(delegate() { Run(ready); }) { IsBackground = true, Name = "Remap hooks" };
                    try { worker.Start(); }
                    catch { worker = null; throw; }
                    ready.WaitOne();
                }
            }
        }

        public void Dispose()
        {
            lock (lifecycle)
            {
                if (disposed) return;
                disposed = true;
                stopping = true;
                if (worker != null && worker.IsAlive)
                {
                    // A full queue already has work to wake the loop; otherwise wake it explicitly.
                    PostThreadMessageW(threadId, BeginStop, UIntPtr.Zero, IntPtr.Zero);
                    if (!worker.Join(1000))
                    {
                        PostThreadMessageW(threadId, Quit, UIntPtr.Zero, IntPtr.Zero);
                        if (!worker.Join(250)) status = "Input hook shutdown timed out";
                    }
                }
                if (worker == null) status = "Stopped";
            }
        }

        private void Run(ManualResetEvent ready)
        {
            IntPtr keyboard = IntPtr.Zero, mouse = IntPtr.Zero;
            UIntPtr drainTimer = UIntPtr.Zero;
            int drainStart = 0;
            bool signaled = false;
            try
            {
                if (IntPtr.Size != 8 || inputSize != 40)
                    throw new InvalidOperationException("An x64 process is required.");
                NativeMessage message;
                PeekMessageW(out message, IntPtr.Zero, 0, 0, 0); // Create this thread's message queue.
                threadId = GetCurrentThreadId();
                IntPtr module = GetModuleHandleW(null);
                if (module == IntPtr.Zero) throw LastError("GetModuleHandle");
                state = new RemapStateMachine(AsyncModifiers(), IsDown);
                keyboard = SetWindowsHookExW(KeyboardHook, keyboardProc, module, 0);
                if (keyboard == IntPtr.Zero) throw LastError("Keyboard hook");
                mouse = SetWindowsHookExW(MouseHook, mouseProc, module, 0);
                if (mouse == IntPtr.Zero) throw LastError("Mouse hook");

                active = true;
                status = "Running";
                signaled = true;
                ready.Set();
                while (true)
                {
                    if (stopping)
                    {
                        if (!state.HasConsumedPress) break;
                        if (drainTimer == UIntPtr.Zero)
                        {
                            drainStart = Environment.TickCount;
                            drainTimer = SetTimer(IntPtr.Zero, UIntPtr.Zero, DrainMilliseconds, IntPtr.Zero);
                            if (drainTimer == UIntPtr.Zero) break;
                        }
                        if (unchecked(Environment.TickCount - drainStart) >= DrainMilliseconds) break;
                    }
                    int result = GetMessageW(out message, IntPtr.Zero, 0, 0);
                    if (result < 0) throw LastError("Hook message loop");
                    if (result == 0) break;
                    if (message.window == IntPtr.Zero && stopping && message.message == Timer && message.wParam == drainTimer) break;
                    if (message.window == IntPtr.Zero && !stopping && message.message == SendPending) DrainQueue();
                }
                status = "Stopped";
            }
            catch (Exception ex)
            {
                status = "Input hooks unavailable: " + ex.Message;
            }
            finally
            {
                active = false;
                if (drainTimer != UIntPtr.Zero) KillTimer(IntPtr.Zero, drainTimer);
                if (mouse != IntPtr.Zero) UnhookWindowsHookEx(mouse);
                if (keyboard != IntPtr.Zero) UnhookWindowsHookEx(keyboard);
                Array.Clear(queue, 0, queue.Length);
                if (!signaled) ready.Set();
            }
        }

        private IntPtr OnKeyboard(int code, UIntPtr message, IntPtr data)
        {
            if (code != 0) return CallNextHookEx(IntPtr.Zero, code, message, data);
            uint kind = message.ToUInt32();
            bool down = kind == KeyDown || kind == SysKeyDown;
            if (!down && kind != KeyUp && kind != SysKeyUp)
                return CallNextHookEx(IntPtr.Zero, code, message, data);
            // KBDLLHOOKSTRUCT starts with three consecutive DWORDs: vkCode, scanCode, flags.
            uint flags = unchecked((uint)Marshal.ReadInt32(data, 8));
            if (!RemapStateMachine.InjectedKeyboard(flags))
            {
                int vk = Marshal.ReadInt32(data, 0);
                if (RemapStateMachine.IsKeyboardKey(vk))
                {
                    if (HandlePress((PressKey)vk, down)) return new IntPtr(1);
                }
                else
                {
                    Modifiers modifier = GetModifier(vk, data, (flags & ExtendedFlag) != 0);
                    if (modifier != Modifiers.None) state.ObserveModifier(modifier, down);
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private IntPtr OnMouse(int code, UIntPtr message, IntPtr data)
        {
            if (code == 0)
            {
                uint kind = message.ToUInt32();
                if (kind == XDown || kind == XUp)
                {
                    // MSLLHOOKSTRUCT starts with POINT, then DWORD mouseData and DWORD flags.
                    uint flags = unchecked((uint)Marshal.ReadInt32(data, 12));
                    if (!RemapStateMachine.InjectedMouse(flags))
                    {
                        uint button = unchecked((uint)Marshal.ReadInt32(data, 8)) >> 16;
                        if ((button == 1 || button == 2) && HandlePress(button == 1 ? PressKey.X1 : PressKey.X2, kind == XDown))
                            return new IntPtr(1);
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private bool HandlePress(PressKey key, bool down)
        {
            bool queued = false;
            bool keyboard = RemapStateMachine.IsKeyboardKey((int)key);
            if (active && !stopping && !Paused && count < queue.Length && state.IsFirstDown(key, down)
                && (keyboard || SideButton == (key == PressKey.X1 ? 1 : 2)))
            {
                Modifiers logical = AsyncModifiers();
                if (keyboard ? state.CanMapKeyboard(logical) : state.CanMapSide(logical))
                {
                    Target target = policy.ReadAllowed();
                    if (target != null)
                    {
                        if (!wakePosted) wakePosted = PostThreadMessageW(threadId, SendPending, UIntPtr.Zero, IntPtr.Zero);
                        if (wakePosted)
                        {
                            queue[(head + count) % queue.Length] = new Pending
                            {
                                Key = key, Target = target, Version = state.ModifierVersionFor(key)
                            };
                            count++;
                            queued = true;
                        }
                    }
                }
            }
            return state.ObservePress(key, down, queued);
        }

        private void DrainQueue()
        {
            // The notification remains logically posted while draining in case a native call
            // allows another hook callback to append work on this thread.
            while (count != 0 && !stopping)
            {
                Pending pending = queue[head];
                queue[head] = default(Pending);
                head = (head + 1) % queue.Length;
                count--;
                bool keyboard = RemapStateMachine.IsKeyboardKey((int)pending.Key);
                if (Paused || (!keyboard && SideButton != (pending.Key == PressKey.X1 ? 1 : 2))) continue;
                Modifiers logical = AsyncModifiers();
                if (!state.CanDispatch(pending.Key, logical, pending.Version)) continue;
                if (keyboard) SendCtrlShortcut(pending, logical);
                else SendWinTab(pending);
            }
            wakePosted = false;
        }

        private void SendCtrlShortcut(Pending pending, Modifiers logical)
        {
            ushort key = (ushort)pending.Key;
            bool restoreAlt = state.IsHeld(Modifiers.LeftAlt);
            bool liftAlt = restoreAlt || (logical & Modifiers.LeftAlt) != 0;
            int length = 0;
            altBatch[length++] = Stroke(VkLControl, false);
            if (liftAlt) altBatch[length++] = Stroke(VkLAlt, true);
            int letterDown = length;
            altBatch[length++] = Stroke(key, false);
            altBatch[length++] = Stroke(key, true);
            int altDown = length;
            // Restore and mask Alt only if it was still physically held at dispatch.
            if (restoreAlt)
            {
                altBatch[length++] = Stroke(VkLAlt, false);
                altBatch[length++] = Stroke(MenuMask, false);
                altBatch[length++] = Stroke(MenuMask, true);
            }
            altBatch[length++] = Stroke(VkLControl, true);
            if (Paused || stopping || !policy.StillAllowed(pending.Target)) return;
            int sent = (int)SendInput((uint)length, altBatch, inputSize);
            if (sent == length) { status = "Running"; return; }
            ReportSendError();
            if (sent == 0) return;

            // Only unwind changed keys after a partially accepted batch; never retry the chord.
            int n = 0;
            if (sent == letterDown + 1) altBatch[n++] = Stroke(key, true);
            if (restoreAlt && sent == altDown + 2) altBatch[n++] = Stroke(MenuMask, true);
            else if (restoreAlt && sent >= 2 && sent <= altDown + 1 && state.IsHeld(Modifiers.LeftAlt))
            {
                if (sent <= altDown) altBatch[n++] = Stroke(VkLAlt, false);
                altBatch[n++] = Stroke(MenuMask, false);
                altBatch[n++] = Stroke(MenuMask, true);
            }
            if (!state.IsHeld(Modifiers.LeftControl)) altBatch[n++] = Stroke(VkLControl, true);
            if (n != 0) SendInput((uint)n, altBatch, inputSize);
        }

        private void SendWinTab(Pending pending)
        {
            winBatch[0] = Stroke(VkLWin, false);
            winBatch[1] = Stroke(VkTab, false);
            winBatch[2] = Stroke(VkTab, true);
            winBatch[3] = Stroke(VkLWin, true);
            if (Paused || stopping || SideButton != (pending.Key == PressKey.X1 ? 1 : 2)
                || !policy.StillAllowed(pending.Target)) return;
            uint sent = SendInput(4, winBatch, inputSize);
            if (sent == 4) { status = "Running"; return; }
            ReportSendError();
            if (sent == 0) return;

            int n = 0;
            if (sent == 1)
            {
                winBatch[n++] = Stroke(MenuMask, false);
                winBatch[n++] = Stroke(MenuMask, true);
            }
            else if (sent == 2) winBatch[n++] = Stroke(VkTab, true);
            if (!state.IsHeld(Modifiers.LeftWin)) winBatch[n++] = Stroke(VkLWin, true);
            if (n != 0) SendInput((uint)n, winBatch, inputSize);
        }

        private void ReportSendError()
        {
            int error = Marshal.GetLastWin32Error();
            status = error == 0 ? "Windows did not accept the full input batch"
                : "Windows did not accept the full input batch (error " + error + ")";
        }

        private static Win32Exception LastError(string operation)
        {
            int error = Marshal.GetLastWin32Error();
            return new Win32Exception(error, operation + " failed (error " + error + ").");
        }

        private static NativeInput Stroke(ushort key, bool up)
        {
            uint flags = up ? KeyUpFlag : 0;
            if (key == VkRAlt || key == VkLWin) flags |= ExtendedFlag;
            return new NativeInput { type = 1, payload = new InputUnion { keyboard = new KeyInput { vk = key, flags = flags } } };
        }

        private static bool IsDown(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

        private static Modifiers AsyncModifiers()
        {
            Modifiers result = Modifiers.None;
            if (IsDown(VkLAlt)) result |= Modifiers.LeftAlt;
            if (IsDown(VkRAlt)) result |= Modifiers.RightAlt;
            if (IsDown(VkLControl)) result |= Modifiers.LeftControl;
            if (IsDown(VkRControl)) result |= Modifiers.RightControl;
            if (IsDown(VkLShift)) result |= Modifiers.LeftShift;
            if (IsDown(VkRShift)) result |= Modifiers.RightShift;
            if (IsDown(VkLWin)) result |= Modifiers.LeftWin;
            if (IsDown(VkRWin)) result |= Modifiers.RightWin;
            return result;
        }

        private static Modifiers GetModifier(int vk, IntPtr data, bool extended)
        {
            switch (vk)
            {
                case VkLAlt: return Modifiers.LeftAlt;
                case VkRAlt: return Modifiers.RightAlt;
                case VkAlt: return extended ? Modifiers.RightAlt : Modifiers.LeftAlt;
                case VkLControl: return Modifiers.LeftControl;
                case VkRControl: return Modifiers.RightControl;
                case VkControl: return extended ? Modifiers.RightControl : Modifiers.LeftControl;
                case VkLShift: return Modifiers.LeftShift;
                case VkRShift: return Modifiers.RightShift;
                case VkShift: return Marshal.ReadInt32(data, 4) == 0x36 ? Modifiers.RightShift : Modifiers.LeftShift;
                case VkLWin: return Modifiers.LeftWin;
                case VkRWin: return Modifiers.RightWin;
                default: return Modifiers.None;
            }
        }

        private struct Pending
        {
            public PressKey Key;
            public Target Target;
            public ulong Version;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public IntPtr window;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int x, y;
            public uint privateData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyInput
        {
            public ushort vk, scan;
            public uint flags, time;
            public UIntPtr extraInfo;
        }

        [StructLayout(LayoutKind.Explicit, Size = 32)]
        private struct InputUnion
        {
            [FieldOffset(0)] public KeyInput keyboard;
            // The largest native union member, MOUSEINPUT, occupies 32 bytes on x64.
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeInput
        {
            public uint type;
            public InputUnion payload;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr HookProc(int code, UIntPtr message, IntPtr data);

        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string moduleName);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int type, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, UIntPtr message, IntPtr data);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern int GetMessageW(out NativeMessage message, IntPtr window, uint min, uint max);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessageW(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessageW(uint thread, uint message, UIntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern UIntPtr SetTimer(IntPtr window, UIntPtr id, uint interval, IntPtr timerProc);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)] private static extern bool KillTimer(IntPtr window, UIntPtr id);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern uint SendInput(uint count, [In] NativeInput[] input, int size);
    }
}
