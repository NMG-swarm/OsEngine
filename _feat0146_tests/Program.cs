/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
 */

using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace Feat0146Tests
{
    /// <summary>
    /// FEATURE-0146 RED/GREEN console runner. Main stays free of OsEngine types:
    /// the resolving hook must be installed before the engine assembly is first referenced.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string engineBin = Environment.GetEnvironmentVariable("OSENGINE_BIN");

            if (string.IsNullOrEmpty(engineBin) || !Directory.Exists(engineBin))
            {
                Console.WriteLine("VERDICT BLOCKED: set OSENGINE_BIN to the built OsEngine output directory");
                return 99;
            }

            AssemblyLoadContext.Default.Resolving += (AssemblyLoadContext context, AssemblyName name) =>
            {
                string candidate = Path.Combine(engineBin, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };

            return Suite.Run(args);
        }
    }
}
