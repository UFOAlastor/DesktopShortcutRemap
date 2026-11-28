using System;

namespace DesktopGameRemap
{
    internal static class TestRunner
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                InputTests.Run();
                Console.WriteLine("Input tests passed.");
                PolicyTests.Run();
                Console.WriteLine("Policy tests passed.");
                if (Array.IndexOf(args, "--ui") >= 0)
                {
                    GameSettingsSmoke.Run();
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
