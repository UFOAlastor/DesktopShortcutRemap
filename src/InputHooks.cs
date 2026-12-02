using System;
using System.ComponentModel;
using System.Collections.Concurrent;
using System.Windows;
using System.Runtime.InteropServices;
using System.Threading;

namespace DesktopShortcutRemap
{
    internal sealed class InputHooks : IDisposable
    {
        private const int KeyboardHook = 13, MouseHook = 14;
        private const uint KeyDown = 0x0100, KeyUp = 0x0101, SysKeyDown = 0x0104, SysKeyUp = 0x0105;
        private const uint XDown = 0x020B, XUp = 0x020C, Quit = 0x0012, Timer = 0x0113;
        private const uint SendPending = 0x8001, BeginStop = 0x8002, ReleaseStaleRestore = 0x8003, ResumeShortcut = 0x8004;
        private const int DrainMilliseconds = 200;
        private const ushort VkShift = 0x10, VkControl = 0x11, VkAlt = 0x12;
        private const ushort VkLWin = 0x5B, VkRWin = 0x5C, VkLShift = 0xA0, VkRShift = 0xA1;
        private const ushort VkLControl = 0xA2, VkRControl = 0xA3, VkLAlt = 0xA4, VkRAlt = 0xA5;
        private const ushort MenuMask = 0xE8; // Unassigned VK; masks a restored Alt press without typing a character.
        private const uint ExtendedFlag = 1, KeyUpFlag = 2, HookAltDown = 0x20;
        private const uint ShortcutTag = 0x44535230, RestoreTag = ShortcutTag + 1, CleanupTag = ShortcutTag + 2, FallbackTag = ShortcutTag + 3;

        internal static bool IsShortcutTag(uint tag) { return tag == ShortcutTag || tag == RestoreTag || tag == CleanupTag || tag == FallbackTag; }

        private readonly Func<Target> readAllowed;
        private readonly Func<Target, bool> stillAllowed;
        private bool tabDown, consumeTab;
        private Modifiers maskWinRelease;
        private Modifiers deliveredModifiers;
        private readonly NativeInput[] maskedRelease = new NativeInput[3];
        private readonly object lifecycle = new object();
        private readonly HookProc keyboardProc;
        private readonly HookProc mouseProc;
        private readonly Pending[] queue = new Pending[32];
        private readonly ShortcutBatch shortcut = new ShortcutBatch();
        private readonly ShortcutBatch tapBatch = new ShortcutBatch();
        private Pending tap;
        private int pauseGeneration, tapGeneration;
        private readonly TaskViewSelection selection = new TaskViewSelection();
        private readonly ConcurrentQueue<Pending> ordinaryShortcuts = new ConcurrentQueue<Pending>();
        private long selectionGeneration;
        private volatile bool selectionEnabled;
        internal bool TaskViewSelectionEnabled
        {
            get { return selectionEnabled; }
            set { selectionEnabled = value; Interlocked.Increment(ref selectionGeneration); }
        }
        private readonly NativeInput[] cleanup = new NativeInput[1];
        private static readonly ushort[] ModifierKeys = { VkLAlt, VkRAlt, VkLControl, VkRControl, VkLShift, VkRShift, VkLWin, VkRWin };
        private readonly int inputSize = Marshal.SizeOf(typeof(NativeInput));
        private Thread worker;
        private uint threadId;
        private volatile bool stopping;
        private bool disposed;
        private static readonly Func<string> Running = () => Ui.Get("Running");
        private volatile Func<string> status = () => Ui.Get("NotStarted");

        // These fields are accessed only on the hook thread.
        private RemapStateMachine state;
        private int head, count;
        private bool wakePosted, active;

        private volatile bool paused;
        public bool Paused
        {
            get { return paused; }
            set { if (paused != value) { Interlocked.Increment(ref pauseGeneration); paused = value; Interlocked.Increment(ref selectionGeneration); } }
        }
        internal volatile MappingTable Mappings = new MappingTable(MappingRule.Defaults(2));
        public string Status { get { return status(); } }

        public InputHooks(ForegroundPolicy policy)
            : this(policy.ReadAllowed, policy.StillAllowed) { }

        internal InputHooks(Func<Target> readAllowed, Func<Target, bool> stillAllowed)
        {
            this.readAllowed = readAllowed;
            this.stillAllowed = stillAllowed;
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
                        if (!worker.Join(250)) status = () => Ui.Get("StopTimeout");
                    }
                }
                if (worker == null) status = () => Ui.Get("Stopped");
            }
        }

        private void Run(ManualResetEvent ready)
        {
            IntPtr keyboard = IntPtr.Zero, mouse = IntPtr.Zero;
            AltDeviceInput deviceInput = null;
            UIntPtr drainTimer = UIntPtr.Zero;
            int drainStart = 0;
            bool signaled = false;
            try
            {
                if (IntPtr.Size != 8 || inputSize != 40)
                    throw new InvalidOperationException(Ui.Get("X64Required"));
                NativeMessage message;
                PeekMessageW(out message, IntPtr.Zero, 0, 0, 0); // Create this thread's message queue.
                threadId = GetCurrentThreadId();
                IntPtr module = GetModuleHandleW(null);
                if (module == IntPtr.Zero) throw LastError("GetModuleHandle");
                deliveredModifiers = AsyncModifiers();
                tabDown = IsDown(9);
                state = new RemapStateMachine(deliveredModifiers, IsDown);
                deviceInput = new AltDeviceInput(state);
                keyboard = SetWindowsHookExW(KeyboardHook, keyboardProc, module, 0);
                if (keyboard == IntPtr.Zero) throw LastError("SetWindowsHookExW (WH_KEYBOARD_LL)");
                mouse = SetWindowsHookExW(MouseHook, mouseProc, module, 0);
                if (mouse == IntPtr.Zero) throw LastError("SetWindowsHookExW (WH_MOUSE_LL)");

                active = true;
                status = Running;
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
                    if (result < 0) throw LastError("GetMessageW");
                    if (result == 0) break;
                    if (message.window == IntPtr.Zero && stopping && message.message == Timer && message.wParam == drainTimer) break;
                    if (message.window == IntPtr.Zero && !stopping && message.message == SendPending) DrainQueue();
                    if (message.window == IntPtr.Zero && !stopping && message.message == ResumeShortcut)
                    {
                        Pending ordinary;
                        while (ordinaryShortcuts.TryDequeue(out ordinary))
                            if (ordinary.SelectionGeneration == Interlocked.Read(ref selectionGeneration)) SendShortcut(ordinary, true);
                    }
                    if (message.window == IntPtr.Zero && message.message == ReleaseStaleRestore)
                    {
                        var side = (Modifiers)message.wParam.ToUInt32();
                        for (int bit = 0; bit < ModifierKeys.Length; bit++)
                        {
                            if ((side & ~state.Physical & (Modifiers)(1 << bit)) == 0) continue;
                            cleanup[0] = MakeInput(ModifierKeys[bit], true, false);
                            cleanup[0].payload.keyboard.extraInfo = new UIntPtr(CleanupTag);
                            if (SendInput(1, cleanup, inputSize) != 1) ReportSendError();
                        }
                    }
                    if (message.window != IntPtr.Zero) DispatchMessageW(ref message);
                }
                status = () => Ui.Get("Stopped");
            }
            catch (Exception ex)
            {
                status = () => Ui.Format("HooksUnavailable", ex.Message);
            }
            finally
            {
                active = false;
                if (drainTimer != UIntPtr.Zero) KillTimer(IntPtr.Zero, drainTimer);
                if (mouse != IntPtr.Zero) UnhookWindowsHookEx(mouse);
                if (keyboard != IntPtr.Zero) UnhookWindowsHookEx(keyboard);
                if (deviceInput != null) deviceInput.Dispose();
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
            int vk = Marshal.ReadInt32(data, 0);
            Modifiers modifier = GetModifier(vk, Marshal.ReadInt32(data, 4), (flags & ExtendedFlag) != 0);
            uint tag = unchecked((uint)Marshal.ReadInt32(data, 16));
            if (!RemapStateMachine.InjectedKeyboard(flags))
            {
                if (modifier != Modifiers.None)
                {
                    if (HandleModifier(modifier, down, Marshal.ReadInt32(data, 12))) return new IntPtr(1);
                }
                else
                {
                    state.TapCandidate = Modifiers.None;
                    if (RemapStateMachine.IsKeyboardKey(vk) && HandlePress((PressKey)vk, down, (flags & HookAltDown) != 0))
                        return new IntPtr(1);
                }
            }
            else
            {
                if (!IsShortcutTag(tag)) state.TapCandidate = Modifiers.None;
                if (tag == RestoreTag || tag == CleanupTag)
                {
                    Modifiers side = modifier;
                    if (down && tag == RestoreTag && (state.Physical & side) == 0 && side != Modifiers.None)
                    {
                        // Cancel delivery and also balance the synthetic make in the
                        // system input stream. The release rechecks a subsequent re-press.
                        PostThreadMessageW(threadId, ReleaseStaleRestore, new UIntPtr((uint)side), IntPtr.Zero);
                        return new IntPtr(1);
                    }
                    if (!down && tag == CleanupTag && (state.Physical & side) != 0) return new IntPtr(1);
                }
            }
            // Observe the effective keyboard stream after ordinary remapping. This
            // includes output from modifier taps, mouse mappings and keyboard drivers.
            if (modifier != Modifiers.None)
            {
                deliveredModifiers = down ? deliveredModifiers | modifier : deliveredModifiers & ~modifier;
                if (!down && (maskWinRelease & modifier) != 0)
                {
                    maskWinRelease &= ~modifier;
                    // Windows saw Win down but not the consumed Tab. Balance the
                    // release with a menu mask so it does not open Start.
                    maskedRelease[0] = MakeInput(MenuMask, false, false);
                    maskedRelease[1] = MakeInput(MenuMask, true, false);
                    maskedRelease[2] = MakeInput(vk, true, false);
                    uint sent = SendInput(3, maskedRelease, inputSize);
                    if (sent == 3) return new IntPtr(1);
                    if (sent == 1)
                    {
                        cleanup[0] = maskedRelease[1];
                        SendInput(1, cleanup, inputSize);
                    }
                }
            }
            else if (vk == 9 && tag != FallbackTag && HandleTaskViewTab(down, !RemapStateMachine.InjectedKeyboard(flags))) return new IntPtr(1);
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private bool HandleTaskViewTab(bool down, bool physical)
        {
            if (!down)
            {
                bool consumed = consumeTab;
                consumeTab = tabDown = false;
                return consumed;
            }
            if (tabDown) return consumeTab;
            tabDown = true;
            if (!active || stopping || Paused || !TaskViewSelectionEnabled
                || !TaskViewSelection.IsWinTab(9, deliveredModifiers)
                || (physical && !TaskViewSelection.IsWinTab(9, AsyncModifiers()))) return false;
            Target target = readAllowed();
            NativePoint point;
            if (target == null || !TaskViewSelection.IsShellHost(target.Window) || !GetPhysicalCursorPos(out point)) return false;

            consumeTab = true;
            maskWinRelease |= deliveredModifiers;
            Modifiers source = deliveredModifiers | state.Physical;
            var pending = new Pending { Target = target, Table = Mappings, Source = source, Key = (PressKey)9,
                Version = state.OtherModifierVersion(source),
                SelectionGeneration = Interlocked.Read(ref selectionGeneration) };
            selection.Confirm(target.Window, new Point(point.X, point.Y),
                () => !stopping && !Paused && TaskViewSelectionEnabled && Mappings == pending.Table
                    && pending.SelectionGeneration == Interlocked.Read(ref selectionGeneration) && stillAllowed(target),
                delegate(Chord output)
                {
                    pending.Output = output;
                    ordinaryShortcuts.Enqueue(pending);
                    PostThreadMessageW(threadId, ResumeShortcut, UIntPtr.Zero, IntPtr.Zero);
                });
            return true;
        }

        private IntPtr OnMouse(int code, UIntPtr message, IntPtr data)
        {
            if (code == 0)
            {
                uint kind = message.ToUInt32();
                if (kind != 0x0200 && !RemapStateMachine.InjectedMouse(unchecked((uint)Marshal.ReadInt32(data, 12))))
                    state.TapCandidate = Modifiers.None;
                PressKey key;
                bool down;
                switch (kind)
                {
                    case 0x0201: case 0x0202: key = PressKey.MouseLeft; down = kind == 0x0201; break;
                    case 0x0204: case 0x0205: key = PressKey.MouseRight; down = kind == 0x0204; break;
                    case 0x0207: case 0x0208: key = PressKey.Middle; down = kind == 0x0207; break;
                    case XDown: case XUp:
                        int button = Marshal.ReadInt32(data, 8) >> 16;
                        if (button != 1 && button != 2) return CallNextHookEx(IntPtr.Zero, code, message, data);
                        key = button == 1 ? PressKey.X1 : PressKey.X2;
                        down = kind == XDown;
                        break;
                    default: return CallNextHookEx(IntPtr.Zero, code, message, data);
                }
                if (!RemapStateMachine.InjectedMouse(unchecked((uint)Marshal.ReadInt32(data, 12))) && HandlePress(key, down))
                    return new IntPtr(1);
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private bool HandleModifier(Modifiers side, bool down, int time)
        {
            Modifiers before = state.Physical;
            bool finish = state.ObserveHookModifier(side, down, time);
            if (!active || stopping || Paused) return false;
            var table = Mappings;
            if (down && before == Modifiers.None)
            {
                var output = table.FindTap(side);
                if (output == null || state.HasConsumedPress || AnotherKeyIsDown(side)) return false;
                Target target = readAllowed();
                if (target != null)
                {
                    tap = new Pending { Target = target, Table = table, Output = output, Source = side };
                    tapGeneration = Volatile.Read(ref pauseGeneration);
                    state.TapCandidate = side;
                }
            }
            if (!finish || tap.Table != table || tapGeneration != Volatile.Read(ref pauseGeneration)
                || !stillAllowed(tap.Target) || (AsyncModifiers() & ~side) != 0
                || IsDown(PhysicalVk(tap.Output.Key))) return false;

            // The original down was delivered so chords work normally. Replace only
            // the solitary up, including an explicit release and menu mask in the batch.
            int length = tapBatch.Build(tap.Output.Key, Modifiers.None, side, tap.Output.OutputModifiers(side));
            int sent = SendBatch(tapBatch, length);
            if (sent == length) return true;
            if (sent > 0)
            {
                length = tapBatch.Recover(sent, side, Modifiers.None, tap.Output.Key);
                if (length > 0) SendBatch(tapBatch, length);
            }
            return false;
        }

        private static bool AnotherKeyIsDown(Modifiers side)
        {
            for (int vk = 1; vk < 255; vk++)
            {
                // Generic modifier VKs alias the sided VKs below.
                if (vk == VkShift || vk == VkControl || vk == VkAlt) continue;
                if (IsDown(vk) && GetModifier(vk, 0, false) != side) return true;
            }
            return false;
        }

        private bool HandlePress(PressKey key, bool down, bool? eventAltDown = null)
        {
            bool queued = false;
            if (active && !stopping && !Paused && count < queue.Length && state.IsFirstDown(key, down))
            {
                var table = Mappings;
                Modifiers source = state.Physical;
                Chord output = table.Find(key, source);
                if (state.ConfirmPressModifiers(AsyncModifiers(), eventAltDown) && output != null)
                {
                    Target target = readAllowed();
                    if (target != null)
                    {
                        if (!wakePosted) wakePosted = PostThreadMessageW(threadId, SendPending, UIntPtr.Zero, IntPtr.Zero);
                        if (wakePosted)
                        {
                            Pending pending = new Pending
                            {
                                Key = key, Target = target, Version = state.OtherModifierVersion(source),
                                Source = source, Table = table, Output = output
                            };
                            queue[(head + count) % queue.Length] = pending;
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
                if (Paused || Mappings != pending.Table) continue;
                SendShortcut(pending);
            }
            wakePosted = false;
        }

        private void SendShortcut(Pending pending, bool fallback = false)
        {
            int key = pending.Output.Key;
            if (key != (int)pending.Key && IsDown(PhysicalVk(key))) return;
            if (Paused || stopping || Mappings != pending.Table || !stillAllowed(pending.Target)) return;
            Modifiers logical = AsyncModifiers();
            if (!state.CanDispatch(pending.Source, logical, pending.Version)) return;
            Modifiers held = state.HeldForOutput(logical);
            Modifiers initial = held | logical;
            int length = shortcut.Build(key, held, initial, pending.Output.OutputModifiers(held));
            if (fallback) shortcut.TagTabFallback(length);
            int sent = SendBatch(shortcut, length);
            if (sent == length) { status = Running; return; }
            if (sent > 0)
            {
                length = shortcut.Recover(sent, initial, held & state.Physical, key);
                if (length > 0) SendBatch(shortcut, length);
            }
        }

        internal int SendBatch(ShortcutBatch batch, int length)
        {
            int sent = batch.Send(length, inputSize);
            if (sent != length) ReportSendError();
            Modifiers restored = batch.AcceptedRestores(sent);
            // SendInput accepting a batch does not establish that our hook saw
            // its restore. Recheck on the hook thread after native submission.
            if (restored != Modifiers.None)
                PostThreadMessageW(threadId, ReleaseStaleRestore, new UIntPtr((uint)restored), IntPtr.Zero);
            return sent;
        }

        internal struct StrokeStep
        {
            internal int Key;
            internal bool Up;
            internal Modifiers Restore;
        }

        internal sealed class ShortcutBatch
        {
            private readonly NativeInput[] batch = new NativeInput[32];
            internal readonly StrokeStep[] Steps = new StrokeStep[32];

            internal int Send(int length, int size)
            {
                return (int)SendInput((uint)length, batch, size);
            }

            internal void TagTabFallback(int length)
            {
                for (int i = 0; i < length; i++)
                    if (Steps[i].Key == 9) batch[i].payload.keyboard.extraInfo = new UIntPtr(FallbackTag);
            }

            internal Modifiers AcceptedRestores(int sent)
            {
                Modifiers restored = Modifiers.None;
                for (int i = 0; i < sent; i++)
                    restored |= Steps[i].Restore;
                return restored;
            }

            private void AddStroke(ref int length, int key, bool up, Modifiers restore = Modifiers.None)
            {
                Steps[length] = new StrokeStep { Key = key, Up = up, Restore = restore };
                batch[length++] = MakeInput(key, up, restore != Modifiers.None);
            }

            private void ChangeModifiers(ref int length, Modifiers mask, bool up, bool restore = false)
            {
                for (int bit = 0; bit < ModifierKeys.Length; bit++)
                {
                    var side = (Modifiers)(1 << bit);
                    if ((mask & side) != 0) AddStroke(ref length, ModifierKeys[bit], up, restore ? side : Modifiers.None);
                }
            }

            private void MaskMenu(ref int length, Modifiers mask)
            {
                if ((mask & (Modifiers.LeftAlt | Modifiers.RightAlt | Modifiers.LeftWin | Modifiers.RightWin)) == 0) return;
                AddStroke(ref length, MenuMask, false);
                AddStroke(ref length, MenuMask, true);
            }

            internal int Build(int key, Modifiers physical, Modifiers initial, Modifiers desired)
            {
                int length = 0;
                // A released physical modifier can still appear in the asynchronous state.
                // Lift it if needed, but only restore modifiers that are actually held.
                Modifiers lift = initial & ~desired;
                Modifiers add = desired & ~initial;
                MaskMenu(ref length, lift);
                ChangeModifiers(ref length, lift, true);
                ChangeModifiers(ref length, add, false);
                AddStroke(ref length, key, false);
                AddStroke(ref length, key, true);
                ChangeModifiers(ref length, desired & ~physical, true);
                Modifiers restore = physical & ~desired;
                ChangeModifiers(ref length, restore, false, true);
                MaskMenu(ref length, restore);
                return length;
            }

            internal int Recover(int sent, Modifiers initial, Modifiers physical, int outputKey)
            {
                Modifiers current = initial;
                bool outputDown = false, maskDown = false;
                for (int i = 0; i < sent; i++)
                {
                    StrokeStep step = Steps[i];
                    if (step.Key == outputKey) outputDown = !step.Up;
                    else if (step.Key == MenuMask) maskDown = !step.Up;
                    else
                    {
                        int bit = Array.IndexOf(ModifierKeys, (ushort)step.Key);
                        if (bit >= 0)
                        {
                            var modifier = (Modifiers)(1 << bit);
                            current = step.Up ? current & ~modifier : current | modifier;
                        }
                    }
                }
                int length = 0;
                if (outputDown) AddStroke(ref length, outputKey, true);
                if (maskDown) AddStroke(ref length, MenuMask, true);
                Modifiers restore = physical & ~current, release = current & ~physical;
                MaskMenu(ref length, release);
                ChangeModifiers(ref length, release, true);
                ChangeModifiers(ref length, restore, false, true);
                MaskMenu(ref length, restore);
                return length;
            }

        }

        private static int PhysicalVk(int key)
        {
            switch ((PressKey)key)
            {
                case PressKey.MouseLeft: return 1;
                case PressKey.MouseRight: return 2;
                case PressKey.Middle: return 4;
                case PressKey.X1: return 5;
                case PressKey.X2: return 6;
                default: return key;
            }
        }

        private void ReportSendError()
        {
            int error = Marshal.GetLastWin32Error();
            status = () => error == 0 ? Ui.Get("SendFailed") : Ui.Format("SendError", error);
        }

        private static Win32Exception LastError(string operation)
        {
            int error = Marshal.GetLastWin32Error();
            return new Win32Exception(error, Ui.Format("NativeError", operation, error));
        }

        private static NativeInput MakeInput(int key, bool up, bool restore)
        {
            if (key >= 256)
            {
                uint flag, data = 0;
                switch ((PressKey)key)
                {
                    case PressKey.MouseLeft: flag = 2; break;
                    case PressKey.MouseRight: flag = 8; break;
                    case PressKey.Middle: flag = 32; break;
                    case PressKey.X1: flag = 128; data = 1; break;
                    case PressKey.X2: flag = 128; data = 2; break;
                    default: throw new ArgumentOutOfRangeException("key");
                }
                return new NativeInput { payload = new InputUnion { mouse = new MouseInput { data = data, flags = up ? flag << 1 : flag } } };
            }
            uint flags = up ? KeyUpFlag : 0;
            if (key == VkRAlt || key == VkRControl || key == VkLWin || key == VkRWin ||
                key == 0x6F || (key >= 0x21 && key <= 0x28) || key == 0x2D || key == 0x2E ||
                (key >= 0xAD && key <= 0xB3)) flags |= ExtendedFlag;
            // Use the actual sided modifier scan code for lift and restore. In
            // particular Windows must see the same left Alt key on both edges.
            ushort scan = 0;
            switch (key)
            {
                case VkLAlt: case VkRAlt: scan = 0x38; break;
                case VkLControl: case VkRControl: scan = 0x1D; break;
                case VkLShift: scan = 0x2A; break;
                case VkRShift: scan = 0x36; break;
                case VkLWin: scan = 0x5B; break;
                case VkRWin: scan = 0x5C; break;
            }
            return new NativeInput { type = 1, payload = new InputUnion { keyboard = new KeyInput {
                vk = scan == 0 ? (ushort)key : (ushort)0, scan = scan, flags = scan == 0 ? flags : flags | 0x08,
                extraInfo = new UIntPtr(restore ? RestoreTag : ShortcutTag) } } };
        }

        private static bool IsDown(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

        internal static Modifiers AsyncModifiers()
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

        internal static Modifiers GetModifier(int vk, int scan, bool extended)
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
                case VkShift: return scan == 0x36 ? Modifiers.RightShift : Modifiers.LeftShift;
                case VkLWin: return Modifiers.LeftWin;
                case VkRWin: return Modifiers.RightWin;
                default: return Modifiers.None;
            }
        }

        private struct Pending
        {
            public long SelectionGeneration;
            public PressKey Key;
            public Target Target;
            public ulong Version;
            public Modifiers Source;
            public MappingTable Table;
            public Chord Output;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { internal int X, Y; }

        [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out NativePoint point);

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

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int x, y;
            public uint data, flags, time;
            public UIntPtr extraInfo;
        }

        [StructLayout(LayoutKind.Explicit, Size = 32)]
        private struct InputUnion
        {
            [FieldOffset(0)] public KeyInput keyboard;
            [FieldOffset(0)] public MouseInput mouse;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct NativeInput
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public InputUnion payload;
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
        private static extern IntPtr DispatchMessageW(ref NativeMessage message);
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
