using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    internal static class TaskViewSmoke
    {
        internal static void Fixture(string name)
        {
            Application.Run(new Form { Text = "Task View fixture " + name });
        }

        private static Process Start(string name)
        {
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--task-view-window " + name)
                { UseShellExecute = false, CreateNoWindow = true });
        }

        internal static void Run()
        {
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            using (var a = Start("A"))
            using (var b = Start("B"))
            try
            {
                WaitForWindow(a, "A");
                WaitForWindow(b, "B");
                OpenView();
                var host = GetForegroundWindow();
                if (!TaskViewSelection.IsShellHost(host)) throw new Exception("Foreground is not the native Explorer host.");
                var root = TaskViewSelection.Timeline(host);
                if (root == null) throw new Exception("Cannot verify the active native Task View tree.");
                var list = TaskViewSelection.Child(root, "SwitchItemListControl", ControlType.List);
                var desktops = TaskViewSelection.Child(root, "DesktopsListScrollViewer", ControlType.Pane);
                if (list == null || desktops == null) throw new Exception("Missing window or desktop list.");
                var item = FindFixture(list, "A");
                var other = FindFixture(list, "B");
                Point center = Center(item.Current.BoundingRectangle);
                Point otherCenter = Center(other.Current.BoundingRectangle);
                Move(center);
                Thread.Sleep(600);
                if (GetForegroundWindow() != host) throw new Exception("Hover alone activated a window.");
                var close = TaskViewSelection.Child(item, "CloseButton", ControlType.Button);
                Console.WriteLine("Fixture bounds " + item.Current.BoundingRectangle + ", close " + close.Current.BoundingRectangle);
                if (!Same(TaskViewSelection.Hit(root, center), item)) throw new Exception("Fixture A not identified.");
                // The hosted runner is elevated. Restrict the fixture's authorization
                // to this exact Explorer window and keep the installed input hooks real.
                uint shellPid;
                uint thread = GetWindowThreadProcessId(host, out shellPid);
                var target = new Target(host, shellPid, thread, 0);
                using (var hooks = new InputHooks(() => GetForegroundWindow() == host ? target : null,
                    candidate => candidate == target && GetForegroundWindow() == host))
                {
                    hooks.TaskViewSelectionEnabled = true;
                    hooks.Start();
                    if (hooks.Status != Ui.Get("Running")) throw new Exception("Input hooks unavailable.");
                    var rules = new MappingTable(new[] {
                        new MappingRule { From = "F8", To = "Win+Tab" },
                        new MappingRule { From = "Mouse3", To = "RightWin+Tab" },
                        new MappingRule { From = "Ctrl", To = "Win+Tab" } });
                    foreach (var excluded in new[] { Center(close.Current.BoundingRectangle), Center(desktops.Current.BoundingRectangle) })
                    {
                        Move(excluded);
                        if (TaskViewSelection.Hit(root, excluded) != null) throw new Exception("Excluded control classified as a thumbnail.");
                        PressWinTab();
                        Thread.Sleep(600);
                        if (GetForegroundWindow() != host || a.HasExited) throw new Exception("Win+Tab selected an excluded control.");
                    }

                    Move(otherCenter);
                    PressWinTab();
                    WaitForActivation(b, a);
                    Console.WriteLine("Direct Win+Tab selected the second fixture.");
                    foreach (var output in new[] { rules.Find((PressKey)0x77, Modifiers.None),
                        rules.Find(PressKey.Middle, Modifiers.None), rules.FindTap(Modifiers.LeftControl) })
                    {
                        if (InputHooks.AsyncModifiers() != Modifiers.None)
                            throw new Exception("Windows retained a modifier after confirmation: " + InputHooks.AsyncModifiers());
                        // Let Explorer finish closing its overlay after the new foreground
                        // window is published, before exercising a separate open operation.
                        Thread.Sleep(900);
                        OpenView();
                        host = GetForegroundWindow();
                        thread = GetWindowThreadProcessId(host, out shellPid);
                        if (!TaskViewSelection.IsShellHost(host)) throw new Exception("Cannot reopen native Task View.");
                        target = new Target(host, shellPid, thread, 0);
                        root = TaskViewSelection.Timeline(host);
                        list = TaskViewSelection.Child(root, "SwitchItemListControl", ControlType.List);
                        Move(Center(FindFixture(list, "A").Current.BoundingRectangle));
                        var batch = new InputHooks.ShortcutBatch();
                        int length = batch.Build(output.Key, Modifiers.None, Modifiers.None, output.OutputModifiers(Modifiers.None));
                        if (hooks.SendBatch(batch, length) != length) throw new Exception("Mapped Win+Tab output failed.");
                        WaitForActivation(a, b);
                    }
                    Console.WriteLine("Keyboard, mouse and modifier-tap outputs each activated the pointed fixture.");
                }
            }
            finally
            {
                if (!a.HasExited) a.Kill();
                if (!b.HasExited) b.Kill();
            }
        }

        private static void WaitForActivation(Process expected, Process other)
        {
            var elapsed = Stopwatch.StartNew();
            uint pid;
            do
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                if (pid == expected.Id) break;
                Thread.Sleep(20);
            } while (elapsed.ElapsedMilliseconds < 5000);
            Thread.Sleep(250);
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            if (pid != expected.Id || other.HasExited)
                throw new Exception("Win+Tab failed to select and keep the pointed window active.");
        }

        private static void WaitForWindow(Process process, string name)
        {
            string title = "Task View fixture " + name;
            var elapsed = Stopwatch.StartNew();
            while (!process.HasExited && elapsed.ElapsedMilliseconds < 15000)
            {
                IntPtr window = FindWindow(null, title);
                uint pid;
                if (window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 && pid == process.Id) return;
                Thread.Sleep(50);
            }
            throw new Exception("Fixture window did not appear: " + name);
        }

        private static bool Same(AutomationElement found, AutomationElement expected)
        { return found != null && Automation.Compare(found, expected); }

        private static AutomationElement FindFixture(AutomationElement list, string name)
        {
            foreach (AutomationElement item in list.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
                if (item.Current.Name.Contains("Task View fixture " + name)) return item;
            throw new Exception("Fixture thumbnail missing: " + name);
        }

        private static Point Center(Rect r)
        {
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) throw new Exception("Missing control bounds.");
            return new Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
        }

        private static void Move(Point p)
        { if (!SetPhysicalCursorPos((int)p.X, (int)p.Y)) throw new Exception("Cannot move test cursor."); }

        private static void OpenView()
        {
            PressWinTab();
            var elapsed = Stopwatch.StartNew();
            do
            {
                var foreground = GetForegroundWindow();
                if (TaskViewSelection.IsShellHost(foreground) && TaskViewSelection.Timeline(foreground) != null)
                {
                    // UIA can publish the list before the opening animation settles.
                    Thread.Sleep(400);
                    return;
                }
                Thread.Sleep(80);
            } while (elapsed.ElapsedMilliseconds < 6000);
            var window = GetForegroundWindow();
            throw new Exception("Opening Task View did not produce the shell tree. Foreground class: "
                + (window == IntPtr.Zero ? "(none)" : AutomationElement.FromHandle(window).Current.ClassName)
                + ", modifiers: " + InputHooks.AsyncModifiers());
        }

        private static void PressWinTab()
        {
            keybd_event(0x5B, 0x5B, 1, UIntPtr.Zero); keybd_event(9, 15, 0, UIntPtr.Zero);
            keybd_event(9, 15, 2, UIntPtr.Zero); keybd_event(0x5B, 0x5B, 3, UIntPtr.Zero);
        }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    }
}
