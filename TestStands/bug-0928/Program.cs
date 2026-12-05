// bug-0928 (BUG-0928) unit corpus: OptimizerDataStorage Set-path resolve vs CWD mutation (TZ v2 + ODTS gap U1-U8+S2).
// dll-host net10.0-windows harness against the pinned OsEngine.dll; штатный entry: real
// OptimizerDataStorage("Test", false), SetNewSet, ReloadSecurities(true) (synchronous, no worker).
// Matrix rows U1..U6, U8, S2 print here; U7 runs as a second process from an app dir containing '_' (bug0928_us).
// Facts are normalized: "<BASE>" replaces BaseDirectory, no timestamps, no machine paths -> MATRIX_SHA256 stable.
// Verdicts always assert the post-fix (F1+F2+F3+leaf) expectation: red/haz rows FAIL where the pin lacks the fix.
// Exit: 0 = expected matrix for the active profile, 1 = mismatch, 3 = harness error.
// Never goes to PR. Canon: TestStands/bug-0927 harness shape.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Logging;
using OsEngine.Market.Servers.Optimizer;
using OsEngine.Market.Servers.Tester;

namespace Bug0928SetResolveUnits
{
    internal static class Program
    {
        private const string SetA = "0928A";
        private const string SetB = "0928B";
        private const string SetT = "0928T";
        private const string SetU = "US1";
        private const string Missing = "ZZ_MISSING";

        private static readonly string[] OrderedRows = { "U1", "U2", "U3", "U4", "U5", "U6", "U8", "S2" };

        // profile -> rows expected to FAIL (post-fix assertions vs unfixed / partial pin)
        // U8 is a read/write symmetry characterization: PASS on base and on fix. S2 fails on base from switch 2.
        private static readonly Dictionary<string, string[]> ExpectedFail = new Dictionary<string, string[]>
        {
            { "red", new string[] { "U2", "U3", "U5", "U6", "S2" } },
            { "haz", new string[] { "U3", "U6" } },
            { "green", new string[0] }
        };

        private static readonly List<string> Matrix = new List<string>();
        private static int _failCount;
        private static int _unobserved;
        private static volatile bool _watchdogStop;
        private static string _base;
        private static int _events;

        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "red";
            bool u7Mode = mode.StartsWith("u7", StringComparison.Ordinal);
            string profile = u7Mode ? mode.Substring(2) : mode;
            if (profile != "red" && profile != "haz" && profile != "green")
            {
                Console.WriteLine("USAGE: Bug0928SetResolveUnits.exe [red|haz|green] [result.json] | [u7red|u7haz|u7green] [result.json]");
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
                Seed(u7Mode);

                if (u7Mode)
                {
                    RunU7(profile);
                    exitCode = ResultU7(profile);
                }
                else
                {
                    RunMatrix(profile);
                    exitCode = Result(profile);
                }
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

        private static void Seed(bool u7)
        {
            string data = Path.Combine(_base, "Data");
            if (Directory.Exists(data))
            {
                Directory.Delete(data, true);
            }
            Directory.CreateDirectory(data);

            string engine = Path.Combine(_base, "Engine");
            Directory.CreateDirectory(engine);
            foreach (string stale in Directory.GetFiles(engine, "*OptimizerDataStorage.txt"))
            {
                File.Delete(stale);
            }
            foreach (string stale in Directory.GetFiles(engine, "OptimizerServerSecuritiesTf*.txt"))
            {
                File.Delete(stale);
            }

            if (u7)
            {
                WriteCandles(Path.Combine(data, "Set_" + SetU, "SYM1", "Candle"), "SYM1.csv", 200);
                return;
            }

            WriteCandles(Path.Combine(data, "Set_" + SetA, "SYM1", "Candle"), "SYM1.csv", 100);
            WriteCandles(Path.Combine(data, "Set_" + SetA, "SYM2", "Candle"), "SYM2.csv", 300);
            WriteTicks(Path.Combine(data, "Set_" + SetT, "SYM2T", "Tick"), "SYS_TICK.txt");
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

        private static void WriteTicks(string folder, string fileName)
        {
            Directory.CreateDirectory(folder);
            List<string> lines = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                lines.Add("20150401,10000" + i + ",100.5," + (i + 1) + ",Buy");
            }
            File.WriteAllText(Path.Combine(folder, fileName), string.Join("\r\n", lines.ToArray()) + "\r\n", Encoding.ASCII);
        }

        // ---------- matrix U1..U6 ----------

        private static void RunMatrix(string profile)
        {
            string originCwd = Directory.GetCurrentDirectory();

            // U1 base resolve + BC fingerprint: load from Base with CWD==Base
            List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
            _events = 0;
            OptimizerDataStorage storage = NewStorage(log);
            storage.SetNewSet(SetA);
            storage.ReloadSecurities(true);
            string tmin = storage.TimeMin.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            string tmax = storage.TimeMax.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            string names = JoinNames(storage);
            int u1Err = CountError(log, null);
            bool u1 = CountSecurities(storage) == 2
                && names == "SYM1.csv+SYM2.csv"
                && tmin == "201101110000" && tmax == "201101110149"
                && _events == 1
                && u1Err == 0;
            Row("U1", u1, "count=" + CountSecurities(storage) + " names=" + names + " tmin=" + tmin + " tmax=" + tmax + " ev=" + _events + " err=" + u1Err);

            // U2 core: CWD mutation must not silently drop the load
            log.Clear();
            _events = 0;
            string sandbox2 = MakeSandbox("sandbox_u2");
            Directory.SetCurrentDirectory(sandbox2);
            try
            {
                storage.ReloadSecurities(true);
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            bool u2 = CountSecurities(storage) == 2 && _events == 1 && CountError(log, null) == 0;
            Row("U2", u2, "count=" + CountSecurities(storage) + " ev=" + _events + " err=" + CountError(log, null)
                + " silent=" + ((CountSecurities(storage) == 0 && CountError(log, null) == 0) ? "1" : "0"));

            // U3 observability: missing set must log exactly one Error with localized text and the resolved path
            log.Clear();
            storage.SetNewSet(Missing);
            storage.ReloadSecurities(true);
            string ruText = "\u041e\u043f\u0442\u0438\u043c\u0438\u0437\u0430\u0442\u043e\u0440 - \u043a\u0430\u0442\u0430\u043b\u043e\u0433 \u043d\u0430\u0431\u043e\u0440\u0430 \u0434\u0430\u043d\u043d\u044b\u0445 \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d";
            string locText = OsEngine.Language.OsLocalization.ConvertToLocString("Eng:Optimizer - data set folder not found._Ru:" + ruText + "_");
            int errTotal = CountError(log, null);
            bool locOk = locText.Length > 0 && CountError(log, locText) == 1;
            string resolvedMissing = Path.GetFullPath(Path.Combine(_base, @"Data\Set_" + Missing)).TrimEnd('\\');
            bool pathInError = false;
            foreach (KeyValuePair<string, LogMessageType> line in log)
            {
                if (line.Value == LogMessageType.Error
                    && line.Key.IndexOf(resolvedMissing, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    pathInError = true;
                }
                if (line.Value == LogMessageType.Error)
                {
                    Console.WriteLine("U3_ERROR_LINE: " + line.Key);
                }
            }
            bool u3 = errTotal == 1 && locOk && pathInError;
            Row("U3", u3, "err_total=" + errTotal + " loc=" + (locOk ? "1" : "0") + " path_in_error=" + (pathInError ? "1" : "0"));

            // U4 format stability: stored string, config line, TF file key unchanged
            storage.SetNewSet(SetA);
            storage.ReloadSecurities(true);
            storage.SaveSetSecuritiesTimeFrameSettings();
            string cfgLine = File.ReadAllLines(Path.Combine(_base, @"Engine\TestOptimizerDataStorage.txt"))[0];
            string tfName = "OptimizerServerSecuritiesTf" + "Set" + "Candle" + @"DataSet_0928A" + ".txt";
            string tfPath = Path.Combine(_base, "Engine", tfName);
            string tfBody = File.Exists(tfPath) ? File.ReadAllText(tfPath).Replace("\r\n", "\n") : "";
            bool tfOk = tfBody.Contains("SYM1.csv#Min1") && tfBody.Contains("SYM2.csv#Min1");
            bool apiGate = storage.ActiveSet != null && storage.ActiveSet.StartsWith(@"Data\Set_", StringComparison.Ordinal);
            bool u4 = storage.ActiveSet == @"Data\Set_" + SetA && cfgLine == @"Data\Set_" + SetA && tfOk && apiGate;
            Row("U4", u4, "active=" + storage.ActiveSet + " cfg1=" + cfgLine + " tf_file=" + (File.Exists(tfPath) ? tfName : "none") + " tf_body=" + (tfOk ? "1" : "0") + " gate=" + (apiGate ? "1" : "0"));

            // U5 CheckSet purity: reflection CheckSet under mutated CWD must not create temp\Data and must see Base sets
            log.Clear();
            string sandbox5 = MakeSandbox("sandbox_u5");
            Directory.SetCurrentDirectory(sandbox5);
            try
            {
                InvokePrivate(storage, "CheckSet", null);
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            bool tempPolluted = Directory.Exists(Path.Combine(sandbox5, "Data"));
            string setsJoined = storage.Sets == null ? "" : string.Join("+", storage.Sets.ToArray());
            bool u5 = !tempPolluted && setsJoined == SetA + "+" + SetT;
            Row("U5", u5, "tmp_data=" + (tempPolluted ? "1" : "0") + " sets=[" + setsJoined + "]");

            // U6 Tick routing on relative and absolute resolved dirs (F2 guard)
            log.Clear();
            OptimizerDataStorage tick = NewStorage(log);
            SetPrivateField(tick, "_typeTesterData", TesterDataType.TickAllCandleState);
            tick.SetNewSet(SetT);
            InvokePrivate(tick, "LoadSingleSecurity", new object[] { @"Data\Set_" + SetT + @"\SYM2T" });
            int relDelta = CountSecurities(tick);
            int errBefore = CountError(log, null);
            InvokePrivate(tick, "LoadSingleSecurity", new object[] { Path.Combine(_base, @"Data\Set_" + SetT, "SYM2T") });
            int absDelta = CountSecurities(tick) - relDelta;
            bool tickTyped = false;
            if (tick.SecuritiesTester != null && tick.SecuritiesTester.Count > 0)
            {
                tickTyped = tick.SecuritiesTester[0].DataType == SecurityTesterDataType.Tick;
            }
            bool u6 = relDelta == 1 && absDelta == 1 && tickTyped && CountError(log, null) == errBefore;
            Row("U6", u6, "rel=" + relDelta + " abs=" + absDelta + " tick_type=" + (tickTyped ? "1" : "0") + " err=" + CountError(log, null));

            // U8 dop-settings write/read symmetry under mutated CWD: Save and SetTo must meet in one file
            log.Clear();
            OptimizerDataStorage dop = NewStorage(log);
            SetPrivateField(dop, "_typeTesterData", TesterDataType.Candle);
            dop.SetNewSet(SetA);
            dop.ReloadSecurities(true);
            string sandbox8 = MakeSandbox("sandbox_u8");
            Directory.CreateDirectory(Path.Combine(sandbox8, @"Data\Set_" + SetA));
            Directory.SetCurrentDirectory(sandbox8);
            bool u8;
            string u8fact;
            try
            {
                OsEngine.Entity.Security sec = FindSecurity(dop, "SYM1.csv");
                sec.Lot = 2m;
                sec.MarginBuy = 100m;
                sec.PriceStepCost = 0.5m;
                sec.PriceStep = 0.25m;
                dop.SaveSecurityDopSettings(sec);
                sec.Lot = 1m;
                sec.MarginBuy = 0m;
                sec.PriceStepCost = 0.1m;
                sec.PriceStep = 0.1m;
                InvokePrivate(dop, "SetToSecuritiesDopSettings", new object[] { @"Data\Set_" + SetA + @"\SYM1" });
                bool fileBase = File.Exists(Path.Combine(_base, @"Data\Set_" + SetA, "SecuritiesSettings.txt"));
                bool fileSbox = File.Exists(Path.Combine(sandbox8, @"Data\Set_" + SetA, "SecuritiesSettings.txt"));
                u8 = sec.Lot == 2m && sec.MarginBuy == 100m && sec.PriceStepCost == 0.5m && sec.PriceStep == 0.25m
                    && (fileBase || fileSbox) && CountError(log, null) == 0;
                u8fact = "lot=" + sec.Lot.ToString("0", CultureInfo.InvariantCulture)
                    + " go=" + sec.MarginBuy.ToString("0", CultureInfo.InvariantCulture)
                    + " file_b=" + (fileBase ? 1 : 0) + " file_s=" + (fileSbox ? 1 : 0);
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            Row("U8", u8, u8fact);

            // S2 headless set-switch cycle after CWD mutation: A->B->A x5, sandbox with space and non-ASCII
            log.Clear();
            _events = 0;
            OptimizerDataStorage cyc = NewStorage(log);
            SetPrivateField(cyc, "_typeTesterData", TesterDataType.Candle);
            cyc.SetNewSet(SetA);
            cyc.ReloadSecurities(true);
            WriteCandles(Path.Combine(_base, @"Data\Set_" + SetB, "SYM3", "Candle"), "SYM3.csv", 500);
            _events = 0;
            string sandboxC = MakeSandbox("s2-" + "\u041f\u0435\u0441\u043e\u0447\u043d\u0438\u0446" + "\u0430 \u0422\u0435\u0441\u0442");
            int firstFailSw = 0;
            int ordinal = 0;
            bool cycleOk = true;
            cyc.SetNewSet(SetB);
            cyc.ReloadSecurities(true);
            ordinal++;
            if (JoinNames(cyc) != "SYM3.csv")
            {
                cycleOk = false;
                firstFailSw = ordinal;
            }
            Directory.SetCurrentDirectory(sandboxC);
            try
            {
                for (int i = 0; i < 5 && cycleOk; i++)
                {
                    cyc.SetNewSet(SetA);
                    cyc.ReloadSecurities(true);
                    ordinal++;
                    if (JoinNames(cyc) != "SYM1.csv+SYM2.csv")
                    {
                        cycleOk = false;
                        firstFailSw = ordinal;
                        break;
                    }
                    cyc.SetNewSet(SetB);
                    cyc.ReloadSecurities(true);
                    ordinal++;
                    if (JoinNames(cyc) != "SYM3.csv")
                    {
                        cycleOk = false;
                        firstFailSw = ordinal;
                    }
                }
            }
            finally
            {
                Directory.SetCurrentDirectory(originCwd);
            }
            int loopEv = _events - 1;
            bool typeGate = false;
            if (cycleOk && loopEv == 10)
            {
                cyc.SetNewSet(SetA);
                cyc.ReloadSecurities(true);
                cyc.TypeTesterData = TesterDataType.TickAllCandleState;
                Thread.Sleep(400);
                typeGate = cyc.ActiveSet == @"Data\Set_" + SetA;
                cyc.TypeTesterData = TesterDataType.Candle;
                Thread.Sleep(400);
            }
            bool s2 = cycleOk && firstFailSw == 0 && loopEv == 10 && typeGate;
            Row("S2", s2, "sw=" + ordinal + " first_fail_sw=" + firstFailSw + " ev=" + loopEv
                + " type_gate_no_switch=" + (typeGate ? "1" : "0"));
        }

        private static OsEngine.Entity.Security FindSecurity(OptimizerDataStorage storage, string name)
        {
            foreach (OsEngine.Entity.Security sec in storage.Securities)
            {
                if (sec.Name == name)
                {
                    return sec;
                }
            }
            throw new InvalidOperationException("security not loaded: " + name + " (count=" + (storage.Securities == null ? -1 : storage.Securities.Count)
                + " names=" + JoinNames(storage) + " active=" + storage.ActiveSet + ")");
        }

        private static OptimizerDataStorage NewStorage(List<KeyValuePair<string, LogMessageType>> log)
        {
            OptimizerDataStorage storage = new OptimizerDataStorage("Test", false);
            storage.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                log.Add(new KeyValuePair<string, LogMessageType>(message, type));
            };
            storage.SecuritiesChangeEvent += delegate (List<OsEngine.Entity.Security> securities)
            {
                _events++;
            };
            return storage;
        }

        // ---------- U7 (separate process, app dir contains '_') ----------

        private static void RunU7(string profile)
        {
            if (_base.IndexOf("_", StringComparison.Ordinal) < 0)
            {
                Console.WriteLine("U7_PRECONDITION_FAIL: app dir has no '_' in path: <BASE>");
                Matrix.Add("U7 ERROR fact=precondition");
                return;
            }

            List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
            _events = 0;
            OptimizerDataStorage storage = NewStorage(log);
            storage.SetNewSet(SetU);
            storage.ReloadSecurities(true);
            InvokePrivate(storage, "CheckSet", null);
            int count = CountSecurities(storage);
            string setsJoined = storage.Sets == null ? "" : string.Join("+", storage.Sets.ToArray());
            bool u7 = count == 1 && _events == 1 && setsJoined == SetU && storage.ActiveSet == @"Data\Set_" + SetU;
            Row("U7", u7, "count=" + count + " ev=" + _events + " sets=[" + setsJoined + "] active=" + storage.ActiveSet);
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
            Console.WriteLine("== MATRIX (bug-0928 " + profile + ", U1-U6+U8+S2 in-process) ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }
            bool matches = Matches(profile, OrderedRows);
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + matches);
            Console.WriteLine("FAILS_TOTAL=" + _failCount);
            if (Volatile.Read(ref _unobserved) > 0)
            {
                Console.WriteLine("HARNESS_ERROR: unobserved exceptions present");
                return 3;
            }
            return matches ? 0 : 1;
        }

        private static int ResultU7(string profile)
        {
            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0928 u7" + profile + ", U7 in '_' app dir) ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }
            bool rowPass = Matrix.Count == 1 && Matrix[0].StartsWith("U7 PASS", StringComparison.Ordinal);
            bool expectPass = profile != "haz";
            bool matches = rowPass == expectPass;
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + matches);
            Console.WriteLine("FAILS_TOTAL=" + _failCount);
            if (Volatile.Read(ref _unobserved) > 0)
            {
                Console.WriteLine("HARNESS_ERROR: unobserved exceptions present");
                return 3;
            }
            return matches ? 0 : 1;
        }

        private static bool Matches(string profile, string[] rows)
        {
            if (Matrix.Count != rows.Length)
            {
                return false;
            }
            List<string> expected = new List<string>(ExpectedFail[profile]);
            for (int i = 0; i < rows.Length; i++)
            {
                string verdict = Matrix[i].Split(' ')[1];
                bool isFail = verdict == "FAIL";
                if (isFail != expected.Contains(rows[i]))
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

        private static int CountSecurities(OptimizerDataStorage storage)
        {
            return storage.SecuritiesTester == null ? 0 : storage.SecuritiesTester.Count;
        }

        private static string JoinNames(OptimizerDataStorage storage)
        {
            if (storage.SecuritiesTester == null || storage.SecuritiesTester.Count == 0)
            {
                return "none";
            }
            List<string> names = new List<string>();
            for (int i = 0; i < storage.SecuritiesTester.Count; i++)
            {
                names.Add(storage.SecuritiesTester[i].Security.Name);
            }
            names.Sort(StringComparer.Ordinal);
            return string.Join("+", names.ToArray());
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

        private static void InvokePrivate(object target, string name, object[] args)
        {
            MethodInfo method = typeof(OptimizerDataStorage).GetMethod(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null)
            {
                throw new MissingMethodException(typeof(OptimizerDataStorage).FullName + "." + name);
            }
            method.Invoke(target, args);
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            FieldInfo field = typeof(OptimizerDataStorage).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
            {
                throw new MissingMemberException(typeof(OptimizerDataStorage).FullName + "." + name);
            }
            field.SetValue(target, value);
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

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
