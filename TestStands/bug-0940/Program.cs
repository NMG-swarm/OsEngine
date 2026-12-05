// bug-0940 (BUG-0940) unit corpus: OptimizerDataStorage Folder-store restart persistence (TZ v2 U1+U2+U3, matrix T1-T7).
// dll-host net10.0-windows harness; compiled against the pinned OsEngine.dll (RED pins or EngineProject for GREEN).
// Tests assert the post-fix (U1+U2+U3) expectation: on the unfixed base pins T1/T2/T3/T5 must FAIL.
// Every test runs with CWD = a fresh %TEMP%\b0940-<id> dir holding Engine\ and Data\ (config path is CWD-relative in the base).
// Facts are normalized: temp root -> <W>, app dir -> <BASE>; no timestamps in facts -> MATRIX_SHA256 stable across reruns.
// LogMessageEvent is captured only after ctor returns; U1 fires inside ctor-Load, so T2 re-invokes private Load() by reflection
// (Load re-reads the file and re-validates, so exactly one Error per call is the observable U1 oracle).
// Never goes to PR. Canon: bug-0938 harness shape.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Logging;
using OsEngine.Entity;
using OsEngine.Market.Servers.Optimizer;
using OsEngine.Market.Servers.Tester;

namespace Bug0940FolderStoreUnits
{
    internal static class Program
    {
        private const string StorageName = "Prime";

        private const string ConfigName = "PrimeOptimizerDataStorage.txt";

        private static readonly string[] OrderedRows = { "T1", "T2", "T3", "T4", "T5", "T6", "T7" };

        // profile -> rows expected to FAIL (post-fix assertions vs unfixed base pins); T4 is GREEN-only, on base it passes vacuously.
        private static readonly Dictionary<string, string[]> ExpectedFail = new Dictionary<string, string[]>
        {
            { "red", new string[] { "T1", "T2", "T3", "T5" } },
            { "green", new string[0] }
        };

        private static readonly List<string> Matrix = new List<string>();
        private static int _failCount;
        private static int _unobserved;
        private static volatile bool _watchdogStop;
        private static string _base;
        private static string _tempRoot;

        private static int Main(string[] args)
        {
            string profile = (args.Length > 0 ? args[0] : "red").ToLowerInvariant();
            if (profile != "red" && profile != "green")
            {
                Console.WriteLine("USAGE: Bug0940FolderStoreUnits.exe [red|green] [result.json]");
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
                _tempRoot = Path.Combine(Path.GetTempPath(), "b0940-" + profile);
                Directory.SetCurrentDirectory(_base);
                RunMatrix();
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

        // ---------- matrix T1..T7 ----------

        private static void RunMatrix()
        {
            T1_ReopenCycle();
            T2_U1FolderEmptyPath();
            T3_T4_PathPersistsAndGuard();
            T5_U3LiveFolderEmpty();
            T6_BCValidFolderFile();
            T7_LegacyAndGarbage();
        }

        // T1 core RED repro: eager Save persists Folder with empty path, PathToFolder setter does not persist;
        // a reopen on the same CWD (unit equivalent of base-s6b restart without wipe) must restore and load the folder.
        private static void T1_ReopenCycle()
        {
            string wd = MakeWork("T1");
            string x = SeedFolderX(wd);
            try
            {
                OptimizerDataStorage first = new OptimizerDataStorage(StorageName, false);
                first.SourceDataType = TesterSourceDataType.Folder;
                first.PathToFolder = x;

                List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
                OptimizerDataStorage reopened = NewStorage(log);
                InvokePrivate(reopened, "LoadSecurities");

                bool line4IsX = ReadConfigLine(4) == x;
                int count = reopened.Securities == null ? 0 : reopened.Securities.Count;
                int err = CountError(log);
                bool pass = line4IsX && count > 0 && err == 0;
                Row("T1", pass, "line4_is_X=" + B(line4IsX) + " securities=" + count + " err=" + err
                    + " (RED base: line4 empty, 0 papers, 0 err = silent S6b)");
            }
            finally
            {
                RestoreCwd();
            }
        }

        // T2 U1: persisted Folder+empty path is an impossible state -> exactly one Error, in-memory reset to Set, file untouched on disk.
        private static void T2_U1FolderEmptyPath()
        {
            string wd = MakeWork("T2");
            string x = SeedFolderX(wd);
            try
            {
                SeedConfig(new string[] { "", "Candle", "Folder", "", "True", "Off", "True", "False", "5000" });
                string shaBefore = Sha(ReadAllBytesSafe(ConfigPath()));

                List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
                OptimizerDataStorage storage = NewStorage(log);
                bool ctorResetToSet = storage.SourceDataType == TesterSourceDataType.Set;
                InvokePrivate(storage, "Load");

                int err = CountError(log);
                int sys = CountType(log, LogMessageType.System);
                string path = storage.PathToFolder;
                int papers = storage.Securities == null ? 0 : storage.Securities.Count;
                string shaAfter = Sha(ReadAllBytesSafe(ConfigPath()));
                bool fileUntouched = shaBefore == shaAfter;
                bool pass = ctorResetToSet && err == 1 && papers == 0 && fileUntouched
                    && storage.SourceDataType == TesterSourceDataType.Set && string.IsNullOrEmpty(path);
                Row("T2", pass, "ctor_reset=" + B(ctorResetToSet) + " err=" + err + " sys=" + sys
                    + " papers=" + papers + " file_untouched=" + B(fileUntouched)
                    + " source=" + storage.SourceDataType + " (RED base: no reset, 0 err)");
            }
            finally
            {
                RestoreCwd();
            }
        }

        // T3 U2 + T4 equality guard share state: PathToFolder setter must persist (line 4 == X, 9 lines, rest byte-identical),
        // then re-setting the same path must not touch the file again. On the base the setter never writes,
        // so T3 fails with a real RED oracle while T4 only passes vacuously (GREEN-only pin, honest marker).
        private static void T3_T4_PathPersistsAndGuard()
        {
            string wd = MakeWork("T3");
            string x = SeedFolderX(wd);
            try
            {
                OptimizerDataStorage storage = NewStorage(new List<KeyValuePair<string, LogMessageType>>());
                storage.Save();
                string[] before = File.ReadAllLines(ConfigPath());

                storage.PathToFolder = x;
                string[] after = File.ReadAllLines(ConfigPath());
                bool line4 = after.Length == 9 && after[3] == x;
                bool restIntact = after.Length == 9;
                for (int i = 0; i < 9 && restIntact && i < before.Length; i++)
                {
                    if (i != 3 && after[i] != before[i])
                    {
                        restIntact = false;
                    }
                }
                Row("T3", line4 && restIntact, "line4_is_X=" + B(line4) + " lines=" + after.Length
                    + " rest_intact=" + B(restIntact) + " (RED base: setter writes nothing, line4 empty)");

                DateTime mtime1 = File.GetLastWriteTimeUtc(ConfigPath());
                string sha1 = Sha(ReadAllBytesSafe(ConfigPath()));
                storage.PathToFolder = x;
                DateTime mtime2 = File.GetLastWriteTimeUtc(ConfigPath());
                string sha2 = Sha(ReadAllBytesSafe(ConfigPath()));
                bool guard = mtime1 == mtime2 && sha1 == sha2;
                Row("T4", guard, "no_rewrite=" + B(guard) + " green_only(baseline setter never writes: vacuous on RED)");
            }
            finally
            {
                RestoreCwd();
            }
        }

        // T5 U3 live: Folder source with empty path inside a session must fail loudly, not silently skip.
        private static void T5_U3LiveFolderEmpty()
        {
            string wd = MakeWork("T5");
            try
            {
                List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
                OptimizerDataStorage storage = NewStorage(log);
                SetPrivateField(storage, "_sourceDataType", TesterSourceDataType.Folder);
                SetPrivateField(storage, "_pathToFolder", string.Empty);
                int eventsFired = 0;
                storage.SecuritiesChangeEvent += delegate (List<Security> list) { eventsFired++; };

                bool threw = false;
                try
                {
                    InvokePrivate(storage, "LoadSecurities");
                }
                catch (Exception)
                {
                    threw = true;
                }

                int err = CountError(log);
                bool emptyList = storage.Securities != null && storage.Securities.Count == 0;
                bool pass = !threw && err == 1 && emptyList && eventsFired == 1;
                Row("T5", pass, "threw=" + B(threw) + " err=" + err + " empty_list=" + B(emptyList)
                    + " events=" + eventsFired + " (RED base: silent skip, 0 err)");
            }
            finally
            {
                RestoreCwd();
            }
        }

        // T6 BC of a valid Folder file: loading must stay identical to base (names, count, time bounds) with zero new Errors.
        // A/B across pins is done by the driver from the fact line; inside one run only self-consistency is asserted.
        private static void T6_BCValidFolderFile()
        {
            string wd = MakeWork("T6");
            string x = SeedFolderX(wd);
            try
            {
                SeedConfig(new string[] { "", "Candle", "Folder", x, "True", "Off", "True", "False", "5000" });
                List<KeyValuePair<string, LogMessageType>> log = new List<KeyValuePair<string, LogMessageType>>();
                OptimizerDataStorage storage = NewStorage(log);
                InvokePrivate(storage, "Load");
                InvokePrivate(storage, "LoadSecurities");

                int err = CountError(log);
                int count = storage.Securities == null ? 0 : storage.Securities.Count;
                List<string> names = new List<string>();
                if (storage.Securities != null)
                {
                    for (int i = 0; i < storage.Securities.Count; i++)
                    {
                        names.Add(storage.Securities[i].Name);
                    }
                }
                names.Sort(StringComparer.Ordinal);
                string joined = string.Join("+", names.ToArray());
                bool bounds = storage.TimeMin < storage.TimeMax;
                bool pass = err == 0 && count == 2 && joined == "SYM1.csv+SYM2.csv" && bounds;
                Row("T6", pass, "T6AB names=" + joined + " count=" + count
                    + " min=" + storage.TimeMin.Ticks + " max=" + storage.TimeMax.Ticks + " err=" + err);
            }
            finally
            {
                RestoreCwd();
            }
        }

        // T7 BC legacy/garbage: blind Load is fail-safe on old 4-line files and on a garbage source-type line.
        private static void T7_LegacyAndGarbage()
        {
            string wd = MakeWork("T7");
            try
            {
                // 7a: legacy 4-line file with a valid Folder path must load unchanged, no Errors.
                string x = SeedFolderX(Path.Combine(wd, "a"));
                Directory.SetCurrentDirectory(Path.Combine(wd, "a"));
                SeedConfig(new string[] { "", "Candle", "Folder", x });
                List<KeyValuePair<string, LogMessageType>> logA = new List<KeyValuePair<string, LogMessageType>>();
                OptimizerDataStorage legacy = NewStorage(logA);
                InvokePrivate(legacy, "Load");
                InvokePrivate(legacy, "LoadSecurities");
                int errA = CountError(logA);
                int countA = legacy.Securities == null ? 0 : legacy.Securities.Count;
                bool passA = errA == 0 && countA == 2;

                // 7b: garbage in the source-type line -> default (Set) without a throw, no Errors.
                string wdB = MakeWork("T7b");
                Directory.SetCurrentDirectory(wdB);
                SeedConfig(new string[] { "", "Candle", "NotAType", "", "True", "Off", "True", "False", "5000" });
                List<KeyValuePair<string, LogMessageType>> logB = new List<KeyValuePair<string, LogMessageType>>();
                bool threw = false;
                OptimizerDataStorage garbage = null;
                try
                {
                    garbage = NewStorage(logB);
                    InvokePrivate(garbage, "Load");
                }
                catch (Exception)
                {
                    threw = true;
                }
                int errB = CountError(logB);
                bool defaulted = garbage != null && garbage.SourceDataType == TesterSourceDataType.Set;
                bool passB = !threw && errB == 0 && defaulted;

                Row("T7", passA && passB, "legacy err=" + errA + " papers=" + countA
                    + " garbage threw=" + B(threw) + " err=" + errB + " defaulted_to_Set=" + B(defaulted));
            }
            finally
            {
                RestoreCwd();
            }
        }

        // ---------- seeding (deterministic synthetic, self-contained) ----------

        private static string SeedFolderX(string root)
        {
            string x = Path.Combine(root, "X");
            WriteCandles(Path.Combine(x, "SYM1.csv"), 200m);
            WriteCandles(Path.Combine(x, "SYM2.csv"), 300m);
            return x;
        }

        private static void WriteCandles(string fileName, decimal price)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fileName));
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
            File.WriteAllText(fileName, string.Join("\r\n", lines.ToArray()) + "\r\n", Encoding.ASCII);
        }

        private static void SeedConfig(string[] lines)
        {
            string cfg = ConfigPath();
            if (Directory.Exists(cfg))
            {
                Directory.Delete(cfg);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(cfg));
            // Byte-exact copy of what Save() emits: UTF-8 no BOM, CRLF per line.
            File.WriteAllBytes(cfg, new UTF8Encoding(false).GetBytes(string.Join("\r\n", lines) + "\r\n"));
        }

        private static string ConfigPath()
        {
            // The base reads/writes Engine\<name>OptimizerDataStorage.txt relative to CWD.
            return Path.Combine(Directory.GetCurrentDirectory(), "Engine", ConfigName);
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

        // ---------- reflection helpers ----------

        private static OptimizerDataStorage NewStorage(List<KeyValuePair<string, LogMessageType>> log)
        {
            OptimizerDataStorage storage = new OptimizerDataStorage(StorageName, false);
            storage.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                log.Add(new KeyValuePair<string, LogMessageType>(message, type));
            };
            return storage;
        }

        private static void InvokePrivate(OptimizerDataStorage storage, string methodName)
        {
            MethodInfo method = typeof(OptimizerDataStorage).GetMethod(methodName,
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (method == null)
            {
                throw new MissingMethodException("OptimizerDataStorage." + methodName);
            }
            method.Invoke(storage, null);
        }

        private static void SetPrivateField(OptimizerDataStorage storage, string fieldName, object value)
        {
            FieldInfo field = typeof(OptimizerDataStorage).GetField(fieldName,
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException("OptimizerDataStorage." + fieldName);
            }
            field.SetValue(storage, value);
        }

        // ---------- matrix output and gates ----------

        private static void Row(string id, bool pass, string fact)
        {
            fact = fact.Replace(_tempRoot, "<W>").Replace(_base, "<BASE>");
            Matrix.Add(id + " " + (pass ? "PASS" : "FAIL") + " fact=" + fact);
            if (!pass)
            {
                _failCount++;
            }
        }

        private static int Result(string profile)
        {
            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0940 " + profile + ", T1-T7 in-process) ==");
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

        private static string MakeWork(string id)
        {
            string dir = Path.Combine(_tempRoot, id);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.Combine(dir, "Engine"));
            Directory.CreateDirectory(Path.Combine(dir, "Data"));
            Directory.SetCurrentDirectory(dir);
            return dir;
        }

        private static void RestoreCwd()
        {
            Directory.SetCurrentDirectory(_base);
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

        private static string B(bool value)
        {
            return value ? "1" : "0";
        }

        private static int CountError(List<KeyValuePair<string, LogMessageType>> log)
        {
            return CountType(log, LogMessageType.Error);
        }

        private static int CountType(List<KeyValuePair<string, LogMessageType>> log, LogMessageType type)
        {
            int count = 0;
            foreach (KeyValuePair<string, LogMessageType> line in log)
            {
                if (line.Value == type)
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
