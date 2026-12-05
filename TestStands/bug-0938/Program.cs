// bug-0938 (BUG-0938) unit corpus: OptimizerDataStorage non-Set config paths vs CWD mutation (TZ F1+F3, V1-V5).
// dll-host net10.0-windows harness against the pinned OsEngine.dll; entry: real OptimizerDataStorage("Test", false).
// CWD mutation via Directory.SetCurrentDirectory (common-dialog stand-in, precedent U2 of the sibling set-path corpus).
// Facts are normalized: "<BASE>" replaces BaseDirectory, no timestamps, no machine paths -> MATRIX_SHA256 stable.
// Verdicts always assert the post-fix (F1+F3) expectation: red rows FAIL where the pin lacks the fix.
// Exit: 0 = expected matrix for the active profile confirmed, 1 = mismatch, 3 = harness error.
// Never goes to PR. Canon: TestStands/bug-0928 harness shape.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Logging;
using OsEngine.Entity;
using OsEngine.Market.Servers.Optimizer;
using OsEngine.Market.Servers.Tester;

namespace Bug0938PathResolveUnits
{
    internal static class Program
    {
        private const string SetA = "0938A";

        private const string ConfigName = "TestOptimizerDataStorage.txt";

        private const string TfName = "OptimizerServerSecuritiesTfSetCandleDataSet_" + SetA + ".txt";

        private static readonly string[] OrderedRows = { "V1", "V2", "V3", "V4", "V5" };

        // profile -> rows expected to FAIL (post-fix assertions vs unfixed pin)
        private static readonly Dictionary<string, string[]> ExpectedFail = new Dictionary<string, string[]>
        {
            { "red", new string[] { "V2", "V3", "V4", "V5" } },
            { "green", new string[0] }
        };

        private static readonly List<string> Matrix = new List<string>();
        private static int _failCount;
        private static int _unobserved;
        private static volatile bool _watchdogStop;
        private static string _base;

        private static int Main(string[] args)
        {
            string profile = (args.Length > 0 ? args[0] : "red").ToLowerInvariant();
            if (profile != "red" && profile != "green")
            {
                Console.WriteLine("USAGE: Bug0938PathResolveUnits.exe [red|green] [result.json]");
                return 3;
            }

            AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs e)
            {
                Interlocked.Increment(ref _unobserved);
                Console.WriteLine("UNHANDLED: " + (e.ExceptionObject as Exception));
            };
            TaskScheduler.UnobservedTaskException += delegate (object sender, UnobservedTaskExceptionEventArgs e)
            {
                Interlocked.Increment(ref _unobserved);
                Console.WriteLine("UNOBSERVED: " + e.Exception);
            };

            Thread watchdog = new Thread(ModalWatchdogLoop);
            watchdog.IsBackground = true;
            watchdog.Start();

            int exitCode;
            try
            {
                _base = AppDomain.CurrentDomain.BaseDirectory;
                Directory.SetCurrentDirectory(_base);
                SeedData();
                SeedEngineDir();
                RunMatrix(profile);
                exitCode = Result(profile);
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS_ERROR: " + error);
                exitCode = 3;
            }
            finally
            {
                _watchdogStop = true;
                Thread.Sleep(200);
            }

            Finish(profile, args, exitCode);
            return exitCode;
        }

        // ---------- seeding (deterministic synthetic, self-contained) ----------

        private static void SeedData()
        {
            string data = Path.Combine(_base, "Data");
            if (Directory.Exists(data))
            {
                Directory.Delete(data, true);
            }
            Directory.CreateDirectory(data);
            WriteCandles(Path.Combine(data, "Set_" + SetA, "SYM1", "Candle"), "SYM1.csv", 200);
            WriteCandles(Path.Combine(data, "Set_" + SetA, "SYM2", "Candle"), "SYM2.csv", 300);
        }

        private static void SeedEngineDir()
        {
            string engine = EngineDir();
            if (Directory.Exists(engine))
            {
                Directory.Delete(engine, true);
            }
            Directory.CreateDirectory(engine);
        }

        private static string EngineDir()
        {
            return Path.Combine(_base, "Engine");
        }

        private static string ConfigPath()
        {
            return Path.Combine(EngineDir(), ConfigName);
        }

        private static void SeedConfig(string typeLine)
        {
            string cfg = ConfigPath();
            if (Directory.Exists(cfg))
            {
                Directory.Delete(cfg);
            }
            string[] lines = new string[]
            {
                @"Data\Set_" + SetA,
                typeLine,
                "Set",
                "SyntheticFolder0938",
                "True",
                "Off",
                "True",
                "False",
                "5000"
            };
            // Byte-exact copy of what Save() emits: UTF-8 no BOM, CRLF per line
            File.WriteAllBytes(cfg, new UTF8Encoding(false).GetBytes(string.Join("\r\n", lines) + "\r\n"));
        }

        private static void WriteCandles(string folder, string fileName, decimal price)
        {
            Directory.CreateDirectory(folder);
            List<string> lines = new List<string>();
            DateTime start = new DateTime(2011, 1, 11, 0, 0, 0);
            for (int i = 0; i < 110; i++)
            {
                DateTime t = start.AddMinutes(i);
                lines.Add(t.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ","
                    + t.ToString("HHmmss", CultureInfo.InvariantCulture) + ","
                    + price.ToString(CultureInfo.InvariantCulture) + ","
                    + (price + 5).ToString(CultureInfo.InvariantCulture) + ","
                    + (price - 5).ToString(CultureInfo.InvariantCulture) + ","
                    + (price + 5).ToString(CultureInfo.InvariantCulture) + ",1000");
            }
            File.WriteAllText(Path.Combine(folder, fileName), string.Join("\r\n", lines.ToArray()) + "\r\n", Encoding.ASCII);
        }

        // ---------- matrix V1..V5 ----------

        private static void RunMatrix(string profile)
        {
            string originCwd = Directory.GetCurrentDirectory();

            // V1 BC reference: config seeded in Base, CWD==Base, ctor loads seed and direct Save() is byte-identical
            SeedConfig("TickAllCandleState");
            List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
            OptimizerDataStorage storage = NewStorage(log);
            bool vals = storage.ActiveSet == @"Data\Set_" + SetA
                && storage.TypeTesterData == TesterDataType.TickAllCandleState
                && storage.SourceDataType == TesterSourceDataType.Set
                && storage.PathToFolder == "SyntheticFolder0938"
                && storage.DividendsIsOn == true
                && storage.MarginRegime == "Off"
                && storage.TaxesIsOn == true
                && storage.RemoveTradesFromMemory == false
                && storage.TradesInMemoryCount == 5000;
            string fpBefore = Sha(ReadAllBytesSafe(ConfigPath()));
            storage.Save();
            string fpAfter = Sha(ReadAllBytesSafe(ConfigPath()));
            int v1Err = CountError(log, null);
            bool v1 = vals && fpBefore == fpAfter && v1Err == 0;
            Row("V1", v1, "vals=" + B(vals) + " fp=" + (fpBefore == fpAfter ? "ident" : "broken") + " err=" + v1Err);

            // V2 core: Save() under mutated CWD must still write into Base
            log.Clear();
            string sandbox2 = MakeSandbox("sandbox_u2");
            Directory.SetCurrentDirectory(sandbox2);
            try
            {
                storage.MarginRegime = "Fixed";
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            bool v2Base = ReadConfigLine(6) == "Fixed";
            bool v2Temp = Directory.Exists(Path.Combine(sandbox2, "Engine"));
            bool v2 = v2Base && !v2Temp && CountError(log, null) == 0;
            Row("V2", v2, "base_line6=" + ReadConfigLine(6) + " temp_engine=" + B(v2Temp)
                + " silent=" + B(!v2Base && !v2Temp) + " err=" + CountError(log, null));

            // V3 trigger: setter TypeTesterData (:92 Save + :93 ReloadSecurities(false) -> :602 Save) must persist to Base
            log.Clear();
            string sandbox3 = MakeSandbox("sandbox_u3");
            Directory.SetCurrentDirectory(sandbox3);
            try
            {
                storage.TypeTesterData = TesterDataType.Candle;
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            bool v3Base = ReadConfigLine(2) == "Candle";
            bool v3Temp = Directory.Exists(Path.Combine(sandbox3, "Engine"));
            bool v3 = v3Base && !v3Temp && CountError(log, null) == 0;
            Row("V3", v3, "base_line2=" + ReadConfigLine(2) + " savesites=2 temp_engine=" + B(v3Temp)
                + " silent=" + B(!v3Base && !v3Temp) + " err=" + CountError(log, null));

            // V4 TF: save under mutated CWD must land in Base with the unchanged key, load must return frames back
            SeedConfig("Candle");
            log.Clear();
            OptimizerDataStorage tf = NewStorage(log);
            tf.ReloadSecurities(true);
            int loaded = tf.SecuritiesTester == null ? 0 : tf.SecuritiesTester.Count;
            SetFrames(tf, TimeFrame.Min5);
            string sandbox4 = MakeSandbox("sandbox_u4");
            Directory.SetCurrentDirectory(sandbox4);
            try
            {
                tf.SaveSetSecuritiesTimeFrameSettings();
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            string tfPath = Path.Combine(EngineDir(), TfName);
            string tfBody = File.Exists(tfPath) ? File.ReadAllText(tfPath).Replace("\r\n", "\n") : "";
            bool bodyOk = tfBody.Contains("SYM1.csv#Min5") && tfBody.Contains("SYM2.csv#Min5");
            bool v4Temp = Directory.Exists(Path.Combine(sandbox4, "Engine"));
            SetFrames(tf, TimeFrame.Min1);
            tf.ReloadSecurities(true);
            string framesAfter = Frames(tf);
            bool applied = framesAfter == "SYM1.csv=Min5+SYM2.csv=Min5";
            bool v4 = loaded == 2 && File.Exists(tfPath) && !v4Temp && bodyOk && applied;
            Row("V4", v4, "loaded=" + loaded + " base_tf=" + B(File.Exists(tfPath)) + " body=" + B(bodyOk)
                + " temp_engine=" + B(v4Temp) + " tf=" + framesAfter);

            // V5 observability: directory at the config path forces IO failure; direct Save() must log exactly one Error with the absolute path
            if (File.Exists(ConfigPath()))
            {
                File.Delete(ConfigPath());
            }
            Directory.CreateDirectory(ConfigPath());
            log.Clear();
            OptimizerDataStorage io = NewStorage(log);
            io.Save();
            int errTotal = CountError(log, null);
            bool pathInError = false;
            foreach (KeyValuePair<string, LogMessageType> line in log)
            {
                if (line.Value == LogMessageType.Error
                    && line.Key.IndexOf(ConfigPath(), StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    pathInError = true;
                }
            }
            bool v5 = errTotal == 1 && pathInError;
            Row("V5", v5, "err_total=" + errTotal + " path_in_error=" + B(pathInError)
                + " note=setter_would_log_2_lines(92_plus_602)");
        }

        private static OptimizerDataStorage NewStorage(List<KeyValuePair<string, LogMessageType>> log)
        {
            OptimizerDataStorage storage = new OptimizerDataStorage("Test", false);
            storage.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                log.Add(new KeyValuePair<string, LogMessageType>(message, type));
            };
            return storage;
        }

        private static void SetFrames(OptimizerDataStorage storage, TimeFrame frame)
        {
            if (storage.SecuritiesTester == null)
            {
                return;
            }
            for (int i = 0; i < storage.SecuritiesTester.Count; i++)
            {
                storage.SecuritiesTester[i].TimeFrame = frame;
            }
        }

        private static string Frames(OptimizerDataStorage storage)
        {
            if (storage.SecuritiesTester == null || storage.SecuritiesTester.Count == 0)
            {
                return "none";
            }
            List<string> names = new List<string>();
            for (int i = 0; i < storage.SecuritiesTester.Count; i++)
            {
                names.Add(storage.SecuritiesTester[i].Security.Name + "=" + storage.SecuritiesTester[i].TimeFrame);
            }
            names.Sort(StringComparer.Ordinal);
            return string.Join("+", names.ToArray());
        }

        private static string ReadConfigLine(int oneBased)
        {
            try
            {
                string[] lines = File.ReadAllLines(ConfigPath());
                return oneBased <= lines.Length ? lines[oneBased - 1] : "eof";
            }
            catch (Exception)
            {
                return "unreadable";
            }
        }

        private static byte[] ReadAllBytesSafe(string path)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception)
            {
                return new byte[0];
            }
        }

        private static string Sha(byte[] bytes)
        {
            return BitConverter.ToString(SHA256.Create().ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        // ---------- matrix output and gates ----------

        private static void Row(string id, bool pass, string fact)
        {
            Matrix.Add(id + " " + (pass ? "PASS" : "FAIL") + " fact=" + fact.Replace(_base, "<BASE>"));
            if (!pass)
            {
                _failCount++;
            }
        }

        private static int Result(string profile)
        {
            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0938 " + profile + ", V1-V5 in-process) ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }
            bool matches = Matches(profile);
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + matches);
            Console.WriteLine("FAILS_TOTAL=" + _failCount);
            if (Volatile.Read(ref _unobserved) > 0)
            {
                Console.WriteLine("HARNESS_ERROR: unobserved exceptions present");
                return 3;
            }
            return matches ? 0 : 1;
        }

        private static bool Matches(string profile)
        {
            if (Matrix.Count != OrderedRows.Length)
            {
                return false;
            }
            List<string> expected = new List<string>(ExpectedFail[profile]);
            for (int i = 0; i < OrderedRows.Length; i++)
            {
                string verdict = Matrix[i].Split(' ')[1];
                bool isFail = verdict == "FAIL";
                if (isFail != expected.Contains(OrderedRows[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static void Finish(string profile, string[] args, int exitCode)
        {
            string resultPath = args.Length > 1 ? args[1] : "result.json";
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"mode\":\"").Append(profile).Append("\",\"exit\":").Append(exitCode)
                  .Append(",\"fails_total\":").Append(_failCount)
                  .Append(",\"rows\":[");
                for (int i = 0; i < Matrix.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(",");
                    }
                    sb.Append("\"").Append(Matrix[i].Replace("\"", "'")).Append("\"");
                }
                sb.Append("]}");
                File.WriteAllText(resultPath, sb.ToString());
            }
            catch (Exception error)
            {
                Console.WriteLine("RESULT_JSON_FAIL: " + error.Message);
            }
        }

        // ---------- helpers ----------

        private static string B(bool value)
        {
            return value ? "1" : "0";
        }

        private static string MakeSandbox(string name)
        {
            string dir = Path.Combine(_base, name);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static int CountError(List<KeyValuePair<string, LogMessageType>> log, string substring)
        {
            int count = 0;
            foreach (KeyValuePair<string, LogMessageType> line in log)
            {
                if (line.Value != LogMessageType.Error)
                {
                    continue;
                }
                if (substring == null || line.Key.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    count++;
                }
            }
            return count;
        }

        // ---------- modal watchdog ----------

        private static void ModalWatchdogLoop()
        {
            int self = Process.GetCurrentProcess().Id;
            while (!_watchdogStop)
            {
                try
                {
                    EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
                    {
                        int pid;
                        GetWindowThreadProcessId(hWnd, out pid);
                        if (pid != self)
                        {
                            return true;
                        }
                        StringBuilder className = new StringBuilder(64);
                        GetClassName(hWnd, className, className.Capacity);
                        if (className.ToString() == "#32770")
                        {
                            Console.WriteLine("WATCHDOG: closing modal dialog");
                            PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                catch (Exception error)
                {
                    Console.WriteLine("WATCHDOG_FAIL: " + error.Message);
                }
                Thread.Sleep(500);
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
