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
                var selection = new TaskViewSelection();
                int fallback = 0;
                Action ordinary = () => Interlocked.Increment(ref fallback);
                foreach (var excluded in new[] { Center(close.Current.BoundingRectangle), Center(desktops.Current.BoundingRectangle) })
                {
                    Move(excluded);
                    if (TaskViewSelection.Hit(root, excluded) != null) throw new Exception("Excluded control classified as a thumbnail.");
                    selection.Confirm(host, excluded, () => true, ordinary);
                    Thread.Sleep(500);
                    if (GetForegroundWindow() != host || a.HasExited) throw new Exception("Side confirmation selected an excluded control.");
                }
                Move(otherCenter);
                selection.Confirm(host, otherCenter, () => true, ordinary);
                var elapsed = Stopwatch.StartNew();
                uint pid;
                do
                {
                    GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                    if (pid == b.Id) break;
                    Thread.Sleep(20);
                } while (elapsed.ElapsedMilliseconds < 5000);
                if (pid != b.Id || fallback != 0 || a.HasExited || TaskViewSelection.IsShellHost(GetForegroundWindow()))
                    throw new Exception("Immediate side confirmation did not select fixture B. Fallback count: " + fallback);
                Console.WriteLine("Hover alone kept Task View open. Confirmation immediately after moving selected fixture B.");
            }
            finally
            {
                if (!a.HasExited) a.Kill();
                if (!b.HasExited) b.Kill();
            }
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
            keybd_event(0x5B, 0x5B, 1, UIntPtr.Zero); keybd_event(9, 15, 0, UIntPtr.Zero);
            keybd_event(9, 15, 2, UIntPtr.Zero); keybd_event(0x5B, 0x5B, 3, UIntPtr.Zero);
            Thread.Sleep(1500);
        }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    }
}
