// RED matrix stand: OptimizerDataStorage.LoadCandleFromFolder summary-line gate.
// OsEngine is referenced as a built pin, never modified here.
// Defect: when every file in the folder fails to parse, the gate at
// :1016-1020 returns without any log line; the folder contributes no papers silently.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Logging;
using OsEngine.Market.Servers.Optimizer;

namespace Bug0942RedStand
{
    internal static class Program
    {
        private static string _scratch;
        private static readonly List<string> Results = new List<string>();
        private static int _failCount;
        private static volatile bool _watchdogStop;

        private sealed class LogLine
        {
            public string Text;
            public LogMessageType Type;
        }

        private sealed class Outcome
        {
            public bool Threw;
            public string ThrowText = "";
            public readonly List<LogLine> Lines = new List<LogLine>();
            public readonly List<string> SecurityNames = new List<string>();
            public int TesterCount = -1;
            public int TesterCandleCount = -1;
            public DateTime TimeMin = DateTime.MaxValue;
            public DateTime TimeMax = DateTime.MaxValue;
        }

        private static int Main(string[] args)
        {
            CultureInfo culture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e)
            {
                Console.WriteLine("UNOBSERVED " + e.Exception.ToString());
                e.SetObserved();
            };

            Thread watchdog = new Thread(WatchdogLoop);
            watchdog.IsBackground = true;
            watchdog.Start();

            try
            {
                int gateResult = ShaGate(args);
                if (gateResult != 0)
                {
                    return gateResult;
                }

                _scratch = Path.Combine(AppContext.BaseDirectory, "scratch", "run");
                if (Directory.Exists(_scratch))
                {
                    Directory.Delete(_scratch, true);
                }
                Directory.CreateDirectory(_scratch);

                SeedFixtures();

                RunT1();
                RunT2();
                RunT3();
            }
            catch (Exception error)
            {
                Console.WriteLine("FATAL " + error.ToString());
                return 2;
            }
            finally
            {
                _watchdogStop = true;
            }

            Console.WriteLine("MATRIX_SHA " + Sha256Text(string.Join("\n", Results.ToArray())));
            Console.WriteLine("SUMMARY pass=" + (Results.Count - _failCount) + " fail=" + _failCount);
            return _failCount == 0 ? 0 : 1;
        }

        // ---------- cases ----------

        // RED core: all files rejected -> exactly one System summary line, registries untouched.
        private static void RunT1()
        {
            string folder = Path.Combine(_scratch, "t1_all_junk");
            Outcome outcome = RunLoad(folder);

            List<LogLine> summary = SummaryLines(outcome, folder);
            int errors = CountType(outcome, LogMessageType.Error);

            if (outcome.Threw)
            {
                Report("T1", "3 parse-failed files, silent gate (pin=RED)", false,
                    "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            bool registriesClean = outcome.SecurityNames.Count == 0 && outcome.TesterCount == -1;
            bool greenShape = summary.Count == 1
                && summary[0].Type == LogMessageType.System
                && summary[0].Text.Contains(folder)
                && summary[0].Text.Contains("Files 3")
                && summary[0].Text.Contains("loaded 0")
                && errors == 0
                && registriesClean;

            if (greenShape)
            {
                Report("T1", "3 parse-failed files, silent gate (pin=RED)", true,
                    "summary=" + Flatten(summary[0].Text));
                return;
            }

            string reason;
            if (summary.Count == 0 && outcome.Lines.Count == 0 && errors == 0 && registriesClean)
            {
                reason = "SILENT-GATE reproduced: 0 log lines at all, Securities/SecuritiesTester not committed"
                    + " | GREEN expects exactly 1 System line with folder path, 'Files 3', 'loaded 0'";
            }
            else
            {
                StringBuilder detail = new StringBuilder();
                detail.Append("summary=" + summary.Count + " total=" + outcome.Lines.Count
                    + " errors=" + errors + " testerCount=" + outcome.TesterCount);
                if (summary.Count > 0)
                {
                    detail.Append(" first=" + Flatten(summary[0].Text));
                }
                if (outcome.Lines.Count > 0 && summary.Count == 0)
                {
                    detail.Append(" firstLine=" + Flatten(outcome.Lines[0].Text));
                }
                reason = "UNEXPECTED-SHAPE: " + detail;
            }
            Report("T1", "3 parse-failed files, silent gate (pin=RED)", false, reason);
        }

        // Characterization: empty folder early return, loader must emit nothing on both legs.
        private static void RunT2()
        {
            string folder = Path.Combine(_scratch, "t2_empty");
            Outcome outcome = RunLoad(folder);

            List<LogLine> summary = SummaryLines(outcome, folder);

            if (outcome.Threw)
            {
                Report("T2", "empty folder, early return :767 (identical on both legs)", false,
                    "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            bool ok = summary.Count == 0 && outcome.Lines.Count == 0;
            Report("T2", "empty folder, early return :767 (identical on both legs)", ok,
                ok ? "0 loader summary lines"
                    : "UNEXPECTED-SHAPE: summary=" + summary.Count + " total=" + outcome.Lines.Count
                        + " first=" + (outcome.Lines.Count > 0 ? Flatten(outcome.Lines[0].Text) : "-")
                        + " | oracle: 0 summary lines; caller Error :688 is outside this method and untouched");
        }

        // Guard: valid candle set -> no summary line, both papers committed with exact period.
        private static void RunT3()
        {
            string folder = Path.Combine(_scratch, "t3_valid");
            Outcome outcome = RunLoad(folder);

            List<LogLine> summary = SummaryLines(outcome, folder);

            if (outcome.Threw)
            {
                Report("T3", "2 valid candle files (identical on both legs)", false,
                    "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            outcome.SecurityNames.Sort(StringComparer.Ordinal);
            bool papersOk = outcome.SecurityNames.Count == 2
                && outcome.SecurityNames[0] == "t3_a.csv"
                && outcome.SecurityNames[1] == "t3_b.csv"
                && outcome.TesterCount == 2
                && outcome.TesterCandleCount == 2;
            bool periodOk = outcome.TimeMin == new DateTime(2011, 1, 11, 10, 0, 0)
                && outcome.TimeMax == new DateTime(2011, 1, 11, 14, 50, 0);

            bool ok = summary.Count == 0 && outcome.Lines.Count == 0 && papersOk && periodOk;
            string detail = "summary=" + summary.Count + " total=" + outcome.Lines.Count
                + " papers=[" + string.Join(",", outcome.SecurityNames.ToArray()) + "]"
                + " testerCount=" + outcome.TesterCount + " candleCount=" + outcome.TesterCandleCount
                + " timeMin=" + outcome.TimeMin.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " timeMax=" + outcome.TimeMax.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Report("T3", "2 valid candle files (identical on both legs)", ok, ok ? detail : "UNEXPECTED-SHAPE: " + detail);
        }

        // ---------- harness ----------

        private static Outcome RunLoad(string folder)
        {
            OptimizerDataStorage storage = NewStorage();
            Outcome outcome = new Outcome();
            storage.LogMessageEvent += delegate(string message, LogMessageType type)
            {
                LogLine line = new LogLine();
                line.Text = message == null ? "" : message;
                line.Type = type;
                outcome.Lines.Add(line);
            };

            try
            {
                MethodInfo method = typeof(OptimizerDataStorage).GetMethod("LoadCandleFromFolder",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                method.Invoke(storage, new object[] { folder });
            }
            catch (TargetInvocationException error)
            {
                outcome.Threw = true;
                Exception inner = error.InnerException != null ? error.InnerException : error;
                outcome.ThrowText = inner.GetType().Name + ": " + inner.Message;
            }

            CollectRegistries(storage, outcome);
            return outcome;
        }

        private static OptimizerDataStorage NewStorage()
        {
            // Constructor starts log masters and threads; uninitialized object keeps the loader path pure.
            OptimizerDataStorage storage =
                (OptimizerDataStorage)RuntimeHelpers.GetUninitializedObject(typeof(OptimizerDataStorage));
            // Field initializers do not run under UO; lock(null) would throw before the body.
            SetPrivateField(storage, "_lockerLoadCandles", new object());
            return storage;
        }

        private static void CollectRegistries(OptimizerDataStorage storage, Outcome outcome)
        {
            object securities = GetPrivateOrPublicField(storage, "Securities");
            if (securities != null)
            {
                List<OsEngine.Entity.Security> list = (List<OsEngine.Entity.Security>)securities;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null)
                    {
                        outcome.SecurityNames.Add(list[i].Name);
                    }
                }
            }

            object testers = GetPrivateOrPublicField(storage, "SecuritiesTester");
            if (testers != null)
            {
                List<OsEngine.Market.Servers.Tester.SecurityTester> list =
                    (List<OsEngine.Market.Servers.Tester.SecurityTester>)testers;
                outcome.TesterCount = list.Count;
                outcome.TesterCandleCount = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null &&
                        list[i].DataType == OsEngine.Market.Servers.Tester.SecurityTesterDataType.Candle)
                    {
                        outcome.TesterCandleCount++;
                    }
                }
            }

            object timeMin = GetPrivateOrPublicField(storage, "TimeMin");
            object timeMax = GetPrivateOrPublicField(storage, "TimeMax");
            if (timeMin != null)
            {
                outcome.TimeMin = (DateTime)timeMin;
            }
            if (timeMax != null)
            {
                outcome.TimeMax = (DateTime)timeMax;
            }
        }

        private static List<LogLine> SummaryLines(Outcome outcome, string folder)
        {
            List<LogLine> found = new List<LogLine>();
            for (int i = 0; i < outcome.Lines.Count; i++)
            {
                if (outcome.Lines[i].Text.Contains(folder) && outcome.Lines[i].Text.Contains("loaded 0"))
                {
                    found.Add(outcome.Lines[i]);
                }
            }
            return found;
        }

        private static int CountType(Outcome outcome, LogMessageType type)
        {
            int count = 0;
            for (int i = 0; i < outcome.Lines.Count; i++)
            {
                if (outcome.Lines[i].Type == type)
                {
                    count++;
                }
            }
            return count;
        }

        private static object GetPrivateOrPublicField(object target, string name)
        {
            Type type = target.GetType();
            while (type != null)
            {
                FieldInfo field = type.GetField(name,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                {
                    return field.GetValue(target);
                }
                type = type.BaseType;
            }
            throw new InvalidOperationException("field not found: " + name);
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            Type type = target.GetType();
            while (type != null)
            {
                FieldInfo field = type.GetField(name,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                {
                    field.SetValue(target, value);
                    return;
                }
                type = type.BaseType;
            }
            throw new InvalidOperationException("field not found: " + name);
        }

        // ---------- data ----------

        private static void SeedFixtures()
        {
            string junk = Path.Combine(_scratch, "t1_all_junk");
            Directory.CreateDirectory(junk);
            // Content-parse failures only: the StreamReader (:794) sits outside the try,
            // so unreadable files would escape to the caller catch (:716-718) and miss the gate.
            WriteLines(Path.Combine(junk, "junk_a_header.csv"), new string[]
            {
                "Date,Time,Open,High,Low,Close,Vol"
            });
            WriteLines(Path.Combine(junk, "junk_b_one_field.csv"), new string[]
            {
                "Date"
            });
            WriteLines(Path.Combine(junk, "junk_c_blank_first.csv"), new string[]
            {
                "",
                "20110111,060000,19577.00000,19655.00000,19533.00000,19585.00000,2752",
                "20110111,061000,19578.00000,19656.00000,19534.00000,19586.00000,2752"
            });

            Directory.CreateDirectory(Path.Combine(_scratch, "t2_empty"));

            string valid = Path.Combine(_scratch, "t3_valid");
            Directory.CreateDirectory(valid);
            WriteLines(Path.Combine(valid, "t3_a.csv"), CandleLines());
            WriteLines(Path.Combine(valid, "t3_b.csv"), CandleLines());
        }

        private static string[] CandleLines()
        {
            // Small candle files hit an unrelated pre-existing loader fragility (null last line at
            // the end of LoadCandleFromFolder); real set files are long, so the fixture is long too.
            string[] lines = new string[30];
            for (int i = 0; i < lines.Length; i++)
            {
                int minute = 600 + i * 10;
                int hour = minute / 60;
                int min = minute % 60;
                lines[i] = "20110111," + hour.ToString("00") + min.ToString("00") + "00," +
                    (19577 + i) + ".00000," + (19655 + i) + ".00000," + (19533 + i) + ".00000," +
                    (19585 + i) + ".00000,2752";
            }
            return lines;
        }

        private static void WriteLines(string path, string[] lines)
        {
            using (StreamWriter writer = new StreamWriter(path, false))
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    writer.WriteLine(lines[i]);
                }
            }
        }

        // ---------- runtime guards ----------

        private static int ShaGate(string[] args)
        {
            string expected = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--expect-sha")
                {
                    expected = args[i + 1].Trim().ToLowerInvariant();
                }
            }

            string dllPath = Path.Combine(AppContext.BaseDirectory, "OsEngine.dll");
            if (!File.Exists(dllPath))
            {
                Console.WriteLine("FATAL OsEngine.dll is not next to the stand");
                return 3;
            }

            string actual = Sha256File(dllPath);
            Console.WriteLine("PIN OsEngine.dll sha256=" + actual);
            if (expected == null)
            {
                Console.WriteLine("WARN sha gate disabled (--expect-sha absent)");
                return 0;
            }
            if (actual != expected)
            {
                Console.WriteLine("FATAL sha gate: expected " + expected + ", actual " + actual);
                return 3;
            }
            return 0;
        }

        private static string Sha256File(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(stream);
                    return ToHex(hash);
                }
            }
        }

        private static string Sha256Text(string text)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                return ToHex(hash);
            }
        }

        private static string ToHex(byte[] hash)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < hash.Length; i++)
            {
                builder.Append(hash[i].ToString("x2"));
            }
            return builder.ToString();
        }

        private static string Flatten(string message)
        {
            string flat = message.Replace("\r", " ").Replace("\n", " ");
            if (flat.Length > 180)
            {
                flat = flat.Substring(0, 180);
            }
            return flat;
        }

        private static void Report(string id, string label, bool pass, string reason)
        {
            if (!pass)
            {
                _failCount++;
            }
            string line = "RESULT " + id + " " + (pass ? "PASS" : "FAIL") + " | " + label +
                (reason.Length == 0 ? "" : " | " + reason);
            Results.Add(line);
            Console.WriteLine(line);
        }

        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Console.WriteLine("UNHANDLED " + (e.ExceptionObject == null ? "null" : e.ExceptionObject.ToString()));
            Environment.Exit(2);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern IntPtr PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static void WatchdogLoop()
        {
            while (!_watchdogStop)
            {
                try
                {
                    IntPtr hwnd = FindWindowW("#32770", null);
                    if (hwnd != IntPtr.Zero)
                    {
                        PostMessageW(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    }
                }
                catch (Exception error)
                {
                    Console.WriteLine("WATCHDOG " + error.Message);
                }
                Thread.Sleep(1000);
            }
        }
    }
}
