// RED matrix stand: OptimizerDataStorage set-root path-depth oracle.
// OsEngine is referenced as a built pin, never modified here.
// Defect: LoadSingleSecurity takes path segment [3] as the data-type folder name,
// which only holds when the set root is exactly two path segments deep.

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
using OsEngine.Market.Servers.Tester;

namespace Bug0941RedStand
{
    internal static class Program
    {
        private const string TickLine = "20150401,100000,86160.000000000,2";

        private static string _scratch;
        private static readonly List<string> Results = new List<string>();
        private static int _failCount;
        private static volatile bool _watchdogStop;

        private static int Main(string[] args)
        {
            CultureInfo culture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskSchedulerHook();

            bool debug = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--debug")
                {
                    debug = true;
                }
            }
            if (debug)
            {
                int budget = 40;
                AppDomain.CurrentDomain.FirstChanceException += delegate(object sender,
                    System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
                {
                    if (budget-- <= 0)
                    {
                        return;
                    }
                    Console.WriteLine("FIRSTCHANCE " + e.Exception.GetType().Name + ": " + e.Exception.Message);
                    Console.WriteLine("    TARGET " + (e.Exception.TargetSite == null ? "?" : e.Exception.TargetSite.ToString()));
                    string live = Environment.StackTrace;
                    string[] lns = live.Split('\n');
                    for (int j = 0; j < lns.Length && j < 16; j++)
                    {
                        Console.WriteLine("    LIVE " + lns[j].Trim());
                    }
                };
            }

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
                Directory.CreateDirectory(Path.Combine(_scratch, "Engine"));
                Environment.CurrentDirectory = _scratch;
                Directory.SetCurrentDirectory(_scratch);

                SeedTrees();

                RunCase("T1", "canon Data\\Set_test, candle mode (pin=GREEN char.)",
                    delegate() { return RunSetMode("Data\\Set_test", TesterDataType.Candle); },
                    ExpectedCandles());

                RunCase("T2", "one-segment root Set_test, candle mode (pin=RED crash)",
                    delegate() { return RunSetMode("Set_test", TesterDataType.Candle); },
                    ExpectedCandles());

                RunCase("T3", "deep absolute root, tick mode (pin=RED silent loss)",
                    delegate() { return RunSetMode(Path.Combine(_scratch, "deep", "a", "b", "Set_test"),
                        TesterDataType.TickAllCandleState); },
                    ExpectedTick());

                RunReplica();

                RunCase("T5", "trailing slash root (pin=GREEN char.)",
                    delegate() { return RunSetMode("Data\\Set_test\\", TesterDataType.Candle); },
                    ExpectedCandles());

                RunCase("T6", "slash-root Data/Set_test (pin=RED crash)",
                    delegate() { return RunSetMode("Data/Set_test", TesterDataType.Candle); },
                    ExpectedCandles());

                RunCase("T7", "Folder mode regression (pin=GREEN char.)",
                    RunFolderMode, ExpectedFolderCandles());

                RunBcRoundTrip();

                if (debug)
                {
                    Outcome tickProbe = RunSetMode("Data\\Set_tick", TesterDataType.TickAllCandleState);
                    Console.WriteLine("PROBE tick-fixture loaded=" + tickProbe.Loaded.Count +
                        " errors=" + tickProbe.ErrorEvents);
                }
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

            Console.WriteLine("SUMMARY pass=" + (Results.Count - _failCount) + " fail=" + _failCount);
            return _failCount == 0 ? 0 : 1;
        }

        // ---------- cases ----------

        private sealed class Outcome
        {
            public bool Threw;
            public string ThrowText = "";
            public int ErrorEvents;
            public string FirstError = "";
            public readonly Dictionary<string, SecurityTesterDataType> Loaded =
                new Dictionary<string, SecurityTesterDataType>();
        }

        private static Dictionary<string, SecurityTesterDataType> ExpectedCandles()
        {
            Dictionary<string, SecurityTesterDataType> expected = new Dictionary<string, SecurityTesterDataType>();
            expected["candle_a.csv"] = SecurityTesterDataType.Candle;
            expected["candle_t.csv"] = SecurityTesterDataType.Candle;
            expected["candle_m.csv"] = SecurityTesterDataType.Candle;
            return expected;
        }

        private static Dictionary<string, SecurityTesterDataType> ExpectedFolderCandles()
        {
            Dictionary<string, SecurityTesterDataType> expected = new Dictionary<string, SecurityTesterDataType>();
            expected["candle_a.csv"] = SecurityTesterDataType.Candle;
            expected["candle_b.csv"] = SecurityTesterDataType.Candle;
            expected["candle_c.csv"] = SecurityTesterDataType.Candle;
            return expected;
        }

        private static Dictionary<string, SecurityTesterDataType> ExpectedTick()
        {
            Dictionary<string, SecurityTesterDataType> expected = new Dictionary<string, SecurityTesterDataType>();
            expected["tick.csv"] = SecurityTesterDataType.Tick;
            return expected;
        }

        private static Outcome RunSetMode(string activeSet, TesterDataType dataType)
        {
            OptimizerDataStorage storage = NewStorage();
            SetPrivateField(storage, "_activeSet", activeSet);
            SetPrivateField(storage, "_sourceDataType", TesterSourceDataType.Set);
            SetPrivateField(storage, "_typeTesterData", dataType);
            return RunLoadSecurities(storage);
        }

        private static Outcome RunFolderMode()
        {
            OptimizerDataStorage storage = NewStorage();
            SetPrivateField(storage, "_sourceDataType", TesterSourceDataType.Folder);
            SetPrivateField(storage, "_pathToFolder", "folderMode");
            SetPrivateField(storage, "_typeTesterData", TesterDataType.Candle);
            return RunLoadSecurities(storage);
        }

        private static Outcome RunLoadSecurities(OptimizerDataStorage storage)
        {
            Outcome outcome = new Outcome();
            storage.LogMessageEvent += delegate(string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    outcome.ErrorEvents++;
                    if (outcome.FirstError == "")
                    {
                        outcome.FirstError = Flatten(message);
                    }
                }
            };
            try
            {
                InvokePrivate(storage, "LoadSecurities");
            }
            catch (TargetInvocationException error)
            {
                outcome.Threw = true;
                outcome.ThrowText = InnerText(error);
            }

            CollectLoaded(storage, outcome);
            return outcome;
        }

        private static void RunReplica()
        {
            // Live UNC shares are not available on the stand host; this pins the string arithmetic
            // of the old expression against the fix expression for the UNC shape.
            string uncPath = "\\\\srv\\share\\Set_test\\SYM\\MarketDepth";
            string oldName = uncPath.Split('\\')[3];
            string newName = Path.GetFileName(uncPath);
            bool ok = oldName == "share" && newName == "MarketDepth";
            Report("T4", "UNC replica: old [3]=" + oldName + ", GetFileName=" + newName +
                " [replica only, live UNC not stand-covered]", ok,
                ok ? "" : "expected old segment 'share' (bug shape) and new 'MarketDepth'");
        }

        private static void RunBcRoundTrip()
        {
            OptimizerDataStorage storageA = NewStorage();
            SetPrivateField(storageA, "_sourceDataType", TesterSourceDataType.Set);
            try
            {
                MethodInfo setNewSet = typeof(OptimizerDataStorage).GetMethod("SetNewSet",
                    BindingFlags.Instance | BindingFlags.Public);
                setNewSet.Invoke(storageA, new object[] { "bc" });
            }
            catch (TargetInvocationException error)
            {
                Exception inner = error.InnerException != null ? error.InnerException : error;
                Report("T8", "BC round-trip", false,
                    "SetNewSet threw " + inner.GetType().Name + ": " + inner.Message);
                return;
            }

            string activeSet = (string)GetPrivateField(storageA, "_activeSet");
            string settingsFile = Path.Combine(_scratch, "Engine", "TestOptimizerDataStorage.txt");
            string lineOne = "<none>";
            bool fileExists = File.Exists(settingsFile);
            if (fileExists)
            {
                using (StreamReader reader = new StreamReader(settingsFile))
                {
                    lineOne = reader.ReadLine();
                }
            }

            OptimizerDataStorage storageB = NewStorage();
            InvokePrivate(storageB, "Load");
            string roundTrip = (string)GetPrivateField(storageB, "_activeSet");

            bool ok = activeSet == "Data\\Set_bc" && lineOne == "Data\\Set_bc" && roundTrip == "Data\\Set_bc";
            Report("T8", "BC round-trip: literal=" + activeSet + ", file-line1=" + lineOne +
                (fileExists ? "" : " [settings file missing]") + ", after-Load=" + roundTrip, ok,
                ok ? "" : "expected literal/line1/round-trip all equal to 'Data\\Set_bc'");
        }

        // ---------- harness ----------

        private static OptimizerDataStorage NewStorage()
        {
            // Constructor starts log masters and threads; uninitialized object keeps the loader path pure.
            OptimizerDataStorage storage =
                (OptimizerDataStorage)RuntimeHelpers.GetUninitializedObject(typeof(OptimizerDataStorage));
            SetPrivateField(storage, "_name", "Test");
            SetPrivateField(storage, "_lockerLoadCandles", new object());
            return storage;
        }

        private static object GetPrivateField(object target, string name)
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

        private static void InvokePrivate(object target, string name)
        {
            MethodInfo method = target.GetType().GetMethod(name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (method == null)
            {
                throw new InvalidOperationException("method not found: " + name);
            }
            method.Invoke(target, null);
        }

        private static void CollectLoaded(OptimizerDataStorage storage, Outcome outcome)
        {
            List<SecurityTester> testers = storage.SecuritiesTester;
            if (testers == null)
            {
                return;
            }
            for (int i = 0; i < testers.Count; i++)
            {
                SecurityTester tester = testers[i];
                if (tester == null || tester.Security == null)
                {
                    continue;
                }
                outcome.Loaded[tester.Security.Name] = tester.DataType;
            }
        }

        private static void RunCase(string id, string label, Func<Outcome> action,
            Dictionary<string, SecurityTesterDataType> expected)
        {
            Outcome outcome;
            try
            {
                outcome = action();
            }
            catch (Exception error)
            {
                Report(id, label, false, "unexpected harness exception " + error.GetType().Name + ": " + error.Message);
                return;
            }

            if (outcome.Threw)
            {
                Report(id, label, false, "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            string detail = "";
            if (outcome.ErrorEvents > 0)
            {
                detail += "ERROR-SHAPE: " + outcome.ErrorEvents + " Error event(s), first=" +
                    outcome.FirstError;
            }

            if (outcome.Loaded.Count != expected.Count)
            {
                StringBuilder actual = new StringBuilder();
                foreach (KeyValuePair<string, SecurityTesterDataType> pair in outcome.Loaded)
                {
                    if (actual.Length > 0)
                    {
                        actual.Append(", ");
                    }
                    actual.Append(pair.Key + "=" + pair.Value);
                }
                Report(id, label, false, JoinDetail(detail,
                    "COUNT-SHAPE: loaded=[" + actual + "] expected count=" + expected.Count));
                return;
            }

            string mismatch = "";
            foreach (KeyValuePair<string, SecurityTesterDataType> pair in expected)
            {
                SecurityTesterDataType found;
                if (!outcome.Loaded.TryGetValue(pair.Key, out found) || found != pair.Value)
                {
                    mismatch += " " + pair.Key + ":" + pair.Value + "!=(" +
                        (outcome.Loaded.ContainsKey(pair.Key) ? found.ToString() : "missing") + ");";
                }
            }

            Report(id, label, mismatch == "" && detail == "", JoinDetail(detail, mismatch));
        }

        private static string JoinDetail(string first, string second)
        {
            if (first.Length == 0)
            {
                return second;
            }
            if (second.Length == 0)
            {
                return first;
            }
            return first + " | " + second;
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

        // ---------- data ----------

        private static void SeedTrees()
        {
            SeedCandleTree(Path.Combine(_scratch, "Data", "Set_test"));
            SeedCandleTree(Path.Combine(_scratch, "Set_test"));

            string deep = Path.Combine(_scratch, "deep", "a", "b", "Set_test");
            Directory.CreateDirectory(Path.Combine(deep, "SYM", "CN"));
            WriteLines(Path.Combine(deep, "SYM", "CN", "candle_a.csv"), CandleLines());
            Directory.CreateDirectory(Path.Combine(deep, "SYM", "Tick"));
            WriteLines(Path.Combine(deep, "SYM", "Tick", "tick.csv"), TickLines());

            string tickFixture = Path.Combine(_scratch, "Data", "Set_tick", "SYM", "Tick");
            Directory.CreateDirectory(tickFixture);
            WriteLines(Path.Combine(tickFixture, "tick.csv"), TickLines());

            string folderMode = Path.Combine(_scratch, "folderMode");
            Directory.CreateDirectory(folderMode);
            WriteLines(Path.Combine(folderMode, "candle_a.csv"), CandleLines());
            WriteLines(Path.Combine(folderMode, "candle_b.csv"), CandleLines());
            WriteLines(Path.Combine(folderMode, "candle_c.csv"), CandleLines());
        }

        private static void SeedCandleTree(string setRoot)
        {
            Directory.CreateDirectory(Path.Combine(setRoot, "SYM", "CN"));
            WriteLines(Path.Combine(setRoot, "SYM", "CN", "candle_a.csv"), CandleLines());
            Directory.CreateDirectory(Path.Combine(setRoot, "SYM", "Tick"));
            WriteLines(Path.Combine(setRoot, "SYM", "Tick", "candle_t.csv"), CandleLines());
            Directory.CreateDirectory(Path.Combine(setRoot, "SYM", "MarketDepth"));
            WriteLines(Path.Combine(setRoot, "SYM", "MarketDepth", "candle_m.csv"), CandleLines());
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

        private static string[] TickLines()
        {
            return new string[]
            {
                TickLine,
                "20150401,100001,86161.000000000,2",
                "20150401,100002,86162.000000000,2"
            };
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
                    StringBuilder builder = new StringBuilder();
                    for (int i = 0; i < hash.Length; i++)
                    {
                        builder.Append(hash[i].ToString("x2"));
                    }
                    return builder.ToString();
                }
            }
        }

        private static string InnerText(TargetInvocationException error)
        {
            Exception inner = error.InnerException != null ? error.InnerException : error;
            return inner.GetType().Name + ": " + inner.Message;
        }

        private static void TaskSchedulerHook()
        {
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e)
            {
                Console.WriteLine("UNOBSERVED " + e.Exception.ToString());
                e.SetObserved();
            };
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
