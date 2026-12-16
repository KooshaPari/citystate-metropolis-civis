using System;
using System.IO;

namespace Civis.Metropolis.EconomyTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            string repoRoot = FindRepoRoot();
            Console.WriteLine("Civis.Metropolis.EconomyTests (net8.0) - RepoRoot: " + repoRoot);

            EconomyInfraTests.RegisterAll(Run, repoRoot);

            Console.WriteLine("SUMMARY: passed=" + _passed + ", failed=" + _failed + ", total=" + (_passed + _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.Error.WriteLine("  [FAIL] " + name + " -> " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static string FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "data", "packs", "modern-default", "infrastructure.json");
                if (File.Exists(candidate))
                {
                    return dir;
                }

                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent != null ? parent.FullName : null;
            }

            string cwd = Directory.GetCurrentDirectory();
            if (File.Exists(Path.Combine(cwd, "data", "packs", "modern-default", "infrastructure.json")))
            {
                return cwd;
            }

            throw new DirectoryNotFoundException("Could not locate repository root containing data/packs/modern-default/infrastructure.json.");
        }
    }
}
