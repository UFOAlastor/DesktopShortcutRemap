using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    // Explicit interactive test for the Windows runner. The fixture supplies the
    // device edges; the actual output batch and the receiving window use Win32.
    internal sealed class AltOutputSmoke : IMessageFilter
    {
        private readonly List<Keys> received = new List<Keys>();
        private readonly List<IntPtr> windows = new List<IntPtr>();
        private int menuMaskUps;
        private readonly List<string> syntheticAlt = new List<string>();

        public bool PreFilterMessage(ref Message message)
        {
            if (!windows.Contains(message.HWnd)) return false;
            if (message.Msg >= 0x100 && message.Msg <= 0x105 && message.WParam.ToInt32() == 0x12)
                syntheticAlt.Add(message.Msg.ToString("X") + "/" + GetMessageExtraInfo().ToInt64().ToString("X"));
            if ((message.Msg == 0x101 || message.Msg == 0x105) && message.WParam.ToInt32() == 0xE8) menuMaskUps++;
            if (message.Msg != 0x100 && message.Msg != 0x104) return false;
            Keys key = (Keys)message.WParam.ToInt32();
            if (key != Keys.A && key != Keys.X && key != Keys.N) return false;
            received.Add(key | Control.ModifierKeys);
            return true;
        }

        internal static void Run()
        {
            using (var form = new Form { Text = "Shortcut input test" })
            using (var field = new TextBox())
            {
                form.Controls.Add(field);
                form.Show();
                form.Activate();
                field.Focus();
                Application.DoEvents();
                if (GetForegroundWindow() != form.Handle || InputHooks.AsyncModifiers() != Modifiers.None)
                    throw new InvalidOperationException("The input test needs its own focused window with no modifiers held.");
                var probe = new AltOutputSmoke();
                probe.windows.Add(form.Handle);
                probe.windows.Add(field.Handle);
                Application.AddMessageFilter(probe);
                try { probe.CheckSequence(form); }
                finally
                {
                    keybd_event(0xA4, 0x38, 2, UIntPtr.Zero);
                    keybd_event(0xA2, 0x1D, 2, UIntPtr.Zero);
                    Application.RemoveMessageFilter(probe);
                }
            }
        }

        private void CheckSequence(Form form)
        {
            var state = new RemapStateMachine(Modifiers.None, vk => false);
            var rules = new MappingTable(MappingRule.Defaults(2));
            var batch = new InputHooks.ShortcutBatch();
            const Modifiers alt = Modifiers.LeftAlt;
            keybd_event(0xA4, 0x38, 0, UIntPtr.Zero);
            state.ObserveHookModifier(alt, true, 10);
            state.ObserveDeviceAlt(alt, true, 10);
            WaitFor(() => InputHooks.AsyncModifiers() == alt);
            foreach (PressKey key in new[] { PressKey.A, PressKey.X, PressKey.N })
            {
                if (GetForegroundWindow() != form.Handle) throw new InvalidOperationException("Input test lost focus.");
                Modifiers logical = InputHooks.AsyncModifiers();
                if (!state.ConfirmPressModifiers(logical, true)) throw new InvalidOperationException("Alt hold lost on " + key);
                var output = rules.Find(key, state.Physical);
                var held = state.HeldForOutput(logical);
                int length = batch.Build(output.Key, held, held | logical, output.OutputModifiers(held));
                int count = received.Count;
                if (batch.Send(length, 40) != length) throw new InvalidOperationException("Windows rejected the shortcut.");
                WaitFor(() => received.Count == count + 1 && InputHooks.AsyncModifiers() == alt);
            }
            keybd_event(0xA4, 0x38, 2, UIntPtr.Zero);
            state.ObserveHookModifier(alt, false, 20);
            state.ObserveDeviceAlt(alt, false, 20);
            WaitFor(() => InputHooks.AsyncModifiers() == Modifiers.None);
            foreach (PressKey key in new[] { PressKey.X, PressKey.N })
            {
                if (GetForegroundWindow() != form.Handle || rules.Find(key, state.Physical) != null)
                    throw new InvalidOperationException("Plain key did not pass after release.");
                keybd_event((byte)key, 0, 0, UIntPtr.Zero);
                keybd_event((byte)key, 0, 2, UIntPtr.Zero);
            }
            WaitFor(() => received.Count >= 5);
            var expected = new[] { Keys.Control | Keys.A, Keys.Control | Keys.X, Keys.Control | Keys.N, Keys.X, Keys.N };
            if (!received.SequenceEqual(expected))
                throw new InvalidOperationException("Unexpected window input: " + String.Join(", ", received));

            // Reproduce a restore that was prepared before Alt up but only reaches
            // our installed keyboard hook afterwards. Windows must keep Alt up.
            string emptyLibrary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            using (var policy = new ForegroundPolicy(new GameLibrary(() => new string[0], emptyLibrary)))
            using (var hooks = new InputHooks(policy))
            {
                hooks.Start();
                if (hooks.Status != Ui.Get("Running") || GetForegroundWindow() != form.Handle)
                    throw new InvalidOperationException("Cannot exercise the late restore in the test window.");
                int masksBefore = menuMaskUps;
                syntheticAlt.Clear();
                int length = batch.Build((int)PressKey.X, alt, alt, Modifiers.LeftControl);
                if (hooks.SendBatch(batch, length) != length) throw new InvalidOperationException("Late restore batch failed.");
                // The X down reaches the window before Ctrl up and the guarded
                // Alt restore. The final menu-mask up follows both in this batch.
                WaitFor(() => received.Count == 6 && menuMaskUps >= masksBefore + 2);
                if (received[5] != (Keys.Control | Keys.X)) throw new InvalidOperationException("Expected Ctrl+X.");
                try { WaitFor(() => InputHooks.AsyncModifiers() == Modifiers.None); }
                catch (InvalidOperationException)
                {
                    var field = typeof(InputHooks).GetField("state", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    throw new InvalidOperationException("Late restore: final modifiers " + InputHooks.AsyncModifiers()
                        + ", hook state " + ((RemapStateMachine)field.GetValue(hooks)).Physical
                        + ", fixture Alt messages " + String.Join(", ", syntheticAlt)
                        + ", session " + System.Diagnostics.Process.GetCurrentProcess().SessionId);
                }
            }
        }

        private static void WaitFor(Func<bool> ready)
        {
            int start = Environment.TickCount;
            do
            {
                Application.DoEvents();
                if (ready()) return;
                Thread.Sleep(5);
            } while (unchecked(Environment.TickCount - start) < 2000);
            throw new InvalidOperationException("Timed out waiting for the Windows input sequence.");
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetMessageExtraInfo();
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    }
}
