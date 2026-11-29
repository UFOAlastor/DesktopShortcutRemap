using System;

namespace DesktopShortcutRemap
{
    internal static class TestRunner
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Ui.Apply(Ui.English);
                if (Array.IndexOf(args, "--alt-output") >= 0)
                {
                    AltOutputSmoke.Run();
                    Console.WriteLine("Window received Ctrl+A, Ctrl+X, Ctrl+N, plain X, plain N.");
                    return 0;
                }
                if (args.Length == 2 && args[0] == "--task-view-window") { TaskViewSmoke.Fixture(args[1]); return 0; }
                if (args.Length == 1 && args[0] == "--task-view") { TaskViewSmoke.Run(); return 0; }
                InputTests.Run();
                Console.WriteLine("Input tests passed.");
                if (Array.IndexOf(args, "--input") >= 0) return 0;
                PolicyTests.Run();
                Console.WriteLine("Policy tests passed.");
                if (Array.IndexOf(args, "--ui") >= 0)
                {
                    int index = Array.IndexOf(args, "--screenshots");
                    GameSettingsSmoke.Run(index >= 0 ? args[index + 1] : null);
                    Console.WriteLine("Game settings UI smoke test passed.");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}
