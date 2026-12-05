// RED matrix stand: OptimizerDataStorage.LoadCandleFromFolder short-file silent truncation.
// OsEngine is referenced as a built pin, never modified here.
// Defect: on short candle files the step-price loop leaves the reader at EOF (or right after a reopen),
// the "last line" while never fills lastString, SetCandleFromString(null) throws into the silent per-file catch,
// and the paper disappears without any log line. A trailing blank line poisons the same point on long files.
// T5 pins the missing observability: rejection must produce exactly one Error log naming the file.
// T6 pins the same observability and the Add/Remove pairing in a mixed folder: valid neighbours must survive.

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
using OsEngine.Language;
using OsEngine.Logging;
using OsEngine.Market.Servers.Optimizer;

namespace Bug0950RedStand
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
            public readonly List<TesterSnap> Testers = new List<TesterSnap>();
            public int TesterCount = -1;
            public DateTime TimeEnd = DateTime.MinValue;
        }

        private sealed class TesterSnap
        {
            public string Name = "";
            public DateTime TimeEnd;
        }

        private static int Main(string[] args)
        {
            CultureInfo culture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            // Engine\local.txt is resolved from the process CWD; pin it to the stand folder.
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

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

                if (!EngPregate())
                {
                    return 3;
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
                RunT4();
                RunT4b();
                RunT5();
                RunT6();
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

        // T1 RED core: 19-line valid file must load with TimeEnd of line 19; today it is dropped silently.
        private static void RunT1()
        {
            ShortFileCase("T1",
                "19-line valid candle file loads with TimeEnd of line 19 (pin=RED silent-reject)",
                "SYM_t1_l19", "t1_l19.csv",
                CandleTime(18, 10));
        }

        // T2 RED core siblings: L=3, L=4, L=9 all end the step loop exactly at EOF.
        private static void RunT2()
        {
            ShortFileCase("T2a",
                "3-line valid candle file loads with TimeEnd of line 3 (pin=RED silent-reject)",
                "SYM_t2_l3", "t2_l3.csv",
                CandleTime(2, 10));
            ShortFileCase("T2b",
                "4-line valid candle file loads with TimeEnd of line 4 (pin=RED silent-reject)",
                "SYM_t2_l4", "t2_l4.csv",
                CandleTime(3, 10));
            ShortFileCase("T2c",
                "9-line valid candle file loads with TimeEnd of line 9 (pin=RED silent-reject)",
                "SYM_t2_l9", "t2_l9.csv",
                CandleTime(8, 10));
        }

        // T3 characterization: sizes that already load must keep the exact same behaviour and TimeEnd.
        private static void RunT3()
        {
            ShortFileCase("T3a",
                "24-line valid candle file keeps current load and TimeEnd (characterization, both legs)",
                "SYM_t3_l24", "t3_l24.csv",
                CandleTime(23, 10));
            ShortFileCase("T3b",
                "100-line valid candle file keeps current load and TimeEnd (characterization, both legs)",
                "SYM_t3_l100", "t3_l100.csv",
                CandleTime(99, 1));
        }

        // T4 RED: long file whose trailing blank line reaches the last-line point as "".
        // The blank only survives GetTimeSpan (early return at 100 equal spans) and the step loop,
        // so the fixture needs >=124 candle lines; at 30 lines the blank throws inside GetTimeSpan instead.
        private static void RunT4()
        {
            ShortFileCase("T4",
                "130-line file + trailing blank line loads with TimeEnd of line 130 (pin=RED silent-reject)",
                "SYM_t4_trailing", "t4_trailing.csv",
                CandleTime(129, 1));
        }

        // T4b corner: exactly 124 candle lines + trailing blank. The step loop consumes lines 105-124 and stops
        // mid-file with the blank line pending (not EOF), so a conditional rewind never fires; the blank-filtered
        // last-line scan then yields null. The base threw on "" (silent reject); a conditional fix accepts with MinValue.
        private static void RunT4b()
        {
            string folder = Path.Combine(_scratch, "Set_b0950", "SYM_t4b_124", "Candle");
            string fileName = "t4b_124_blank.csv";
            DateTime expectedEnd = CandleTime(123, 1);
            Outcome outcome = RunLoad(folder);

            if (outcome.Threw)
            {
                Report("T4b", "124-line file + trailing blank loads with TimeEnd of line 124 (pin=124 corner)", false,
                    "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            int errors = CountType(outcome, LogMessageType.Error);
            bool greenShape = outcome.SecurityNames.Count == 1
                && outcome.SecurityNames[0] == fileName
                && outcome.TesterCount == 1
                && outcome.TimeEnd == expectedEnd
                && outcome.Lines.Count == 0
                && errors == 0;

            if (greenShape)
            {
                Report("T4b", "124-line file + trailing blank loads with TimeEnd of line 124 (pin=124 corner)", true,
                    "papers=1 timeEnd=" + Fmt(expectedEnd) + " lines=0");
                return;
            }

            if (outcome.SecurityNames.Count == 1
                && outcome.TesterCount == 1
                && outcome.TimeEnd == DateTime.MinValue
                && outcome.Lines.Count == 0
                && errors == 0)
            {
                Report("T4b", "124-line file + trailing blank loads with TimeEnd of line 124 (pin=124 corner)", false,
                    "MINVALUE-ACCEPT corner reproduced: blank-filtered scan yielded null last line, the conditional fix"
                    + " accepted silently with TimeEnd=0001-01-01 00:00:00 and 0 log lines"
                    + " | GREEN expects 1 paper " + fileName + ", timeEnd=" + Fmt(expectedEnd) + ", 0 lines");
                return;
            }

            Report("T4b", "124-line file + trailing blank loads with TimeEnd of line 124 (pin=124 corner)", false,
                "UNEXPECTED-SHAPE: papers=" + outcome.SecurityNames.Count + " testerCount=" + outcome.TesterCount
                + " lines=" + outcome.Lines.Count + " errors=" + errors
                + " timeEnd=" + Fmt(outcome.TimeEnd)
                + (outcome.Lines.Count > 0 ? " first=" + Flatten(outcome.Lines[0].Text) : ""));
        }

        // T5 RED (U2): a rejected file must be visible as exactly one Error line naming the file.
        // Non-Error lines are tolerated: master logs an aggregate notification when the folder loads nothing.
        private static void RunT5()
        {
            string folder = Path.Combine(_scratch, "Set_b0950", "SYM_t5_garbage", "Candle");
            string filePath = Path.Combine(folder, "t5_garbage.csv");
            Outcome outcome = RunLoad(folder);

            if (outcome.Threw)
            {
                Report("T5", "garbage file rejected with exactly one Error line (pin=RED silent-reject)", false,
                    "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            int errors = CountType(outcome, LogMessageType.Error);
            int notes = outcome.Lines.Count - errors;
            bool errorNamesFile = false;
            string errorText = "";
            for (int i = 0; i < outcome.Lines.Count; i++)
            {
                if (outcome.Lines[i].Type != LogMessageType.Error)
                {
                    continue;
                }
                errorNamesFile = outcome.Lines[i].Text.Contains(filePath)
                    && outcome.Lines[i].Text.Contains("The candle file is rejected");
                errorText = outcome.Lines[i].Text;
            }

            bool greenShape = errors == 1 && errorNamesFile && outcome.SecurityNames.Count == 0;

            if (greenShape)
            {
                Report("T5", "garbage file rejected with exactly one Error line (pin=RED silent-reject)", true,
                    "1 Error line, file named, paper dropped, " + notes + " non-Error note lines | " + Flatten(errorText));
                return;
            }

            if (errors == 0 && outcome.SecurityNames.Count == 0)
            {
                Report("T5", "garbage file rejected with exactly one Error line (pin=RED silent-reject)", false,
                    "SILENT-REJECT reproduced: parse failure dropped in the silent per-file catch,"
                    + " 1 rejection with 0 Error lines"
                    + " | GREEN expects exactly 1 Error line naming t5_garbage.csv with the English rejection phrase");
                return;
            }

            Report("T5", "garbage file rejected with exactly one Error line (pin=RED silent-reject)", false,
                "UNEXPECTED-SHAPE: lines=" + outcome.Lines.Count + " errors=" + errors
                + " papers=" + outcome.SecurityNames.Count
                + (outcome.Lines.Count > 0 ? " first=" + Flatten(outcome.Lines[0].Text) : ""));
        }

        // T6 (U2 + Add/Remove pairing): mixed Candle folder, two valid files and three rejected neighbours.
        // Every rejection must log exactly one distinct Error line naming its own path and must remove only
        // its own placeholder; valid neighbours must survive with their TimeEnd.
        private static void RunT6()
        {
            T6Layout("T6a", new string[] { "garbage", "l19", "l100", "zero", "blank" });
            T6Layout("T6b", new string[] { "l19", "garbage", "l100", "zero", "blank" });
            T6Layout("T6c", new string[] { "l19", "l100", "zero", "blank", "garbage" });
        }

        // Processing order is pinned by the alphabetical 1_..5_ file-name prefixes of the layout.
        private static void T6Layout(string id, string[] rolesInOrder)
        {
            string label = "mixed folder keeps 2 valid papers and logs exactly 3 distinct Error lines by path"
                + " (pin=U2+Add/Remove pairing)";
            string folder = Path.Combine(_scratch, "Set_b0950", "SYM_" + id.ToLowerInvariant() + "_mixed", "Candle");
            Directory.CreateDirectory(folder);

            Dictionary<string, string> paths = new Dictionary<string, string>();
            Dictionary<string, DateTime> validEnds = new Dictionary<string, DateTime>();
            List<string> validRoles = new List<string>();
            List<string> rejectedRoles = new List<string>();

            for (int i = 0; i < rolesInOrder.Length; i++)
            {
                string role = rolesInOrder[i];
                string path = Path.Combine(folder, (i + 1) + "_" + role + ".csv");
                paths[role] = path;
                if (role == "l19")
                {
                    WriteLines(path, Lines(19, 10));
                    validEnds[Path.GetFileName(path)] = CandleTime(18, 10);
                    validRoles.Add(role);
                }
                else if (role == "l100")
                {
                    WriteLines(path, Lines(100, 1));
                    validEnds[Path.GetFileName(path)] = CandleTime(99, 1);
                    validRoles.Add(role);
                }
                else if (role == "garbage")
                {
                    WriteLines(path, new string[]
                    {
                        "garbage_header,x,x,x,x,x,x",
                        "20110111,100000,notopen,nothigh,nolow,noclose,2752",
                        "###,###"
                    });
                    rejectedRoles.Add(role);
                }
                else if (role == "zero")
                {
                    File.WriteAllBytes(path, new byte[0]);
                    rejectedRoles.Add(role);
                }
                else
                {
                    WriteLines(path, new string[] { "", "" });
                    rejectedRoles.Add(role);
                }
            }

            Outcome outcome = RunLoad(folder);
            if (outcome.Threw)
            {
                Report(id, label, false, "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            int errors = CountType(outcome, LogMessageType.Error);

            bool papersOk = outcome.Testers.Count == validEnds.Count;
            for (int i = 0; i < outcome.Testers.Count && papersOk; i++)
            {
                DateTime expected;
                if (!validEnds.TryGetValue(outcome.Testers[i].Name, out expected)
                    || outcome.Testers[i].TimeEnd != expected)
                {
                    papersOk = false;
                }
            }

            bool logsOk = outcome.Lines.Count == rejectedRoles.Count && errors == rejectedRoles.Count;
            HashSet<string> distinct = new HashSet<string>();
            for (int i = 0; i < outcome.Lines.Count; i++)
            {
                if (outcome.Lines[i].Type != LogMessageType.Error)
                {
                    logsOk = false;
                }
                else
                {
                    distinct.Add(outcome.Lines[i].Text);
                }
            }
            logsOk = logsOk && distinct.Count == rejectedRoles.Count;

            for (int r = 0; r < rejectedRoles.Count && logsOk; r++)
            {
                int hits = 0;
                for (int j = 0; j < outcome.Lines.Count; j++)
                {
                    if (outcome.Lines[j].Type == LogMessageType.Error
                        && outcome.Lines[j].Text.Contains(paths[rejectedRoles[r]])
                        && outcome.Lines[j].Text.Contains("The candle file is rejected"))
                    {
                        hits++;
                    }
                }
                if (hits != 1)
                {
                    logsOk = false;
                }
            }

            for (int v = 0; v < validRoles.Count && logsOk; v++)
            {
                for (int j = 0; j < outcome.Lines.Count; j++)
                {
                    if (outcome.Lines[j].Text.Contains(paths[validRoles[v]]))
                    {
                        logsOk = false;
                    }
                }
            }

            if (papersOk && logsOk)
            {
                Report(id, label, true,
                    "papers=2 timeEnds as on single-file legs, 3 distinct Error lines, one per rejected path");
                return;
            }

            if (errors == 0 && papersOk == false)
            {
                Report(id, label, false,
                    "SILENT-U2 reproduced: every rejection fell into the silent per-file catch, 0 Error lines,"
                    + " papers=" + outcome.Testers.Count
                    + " (the 19-line valid file also drops via the T1 base defect here)"
                    + " | GREEN expects papers=2 and 3 distinct Error lines naming the rejected paths");
                return;
            }

            Report(id, label, false,
                "UNEXPECTED-SHAPE: papers=" + outcome.Testers.Count + " lines=" + outcome.Lines.Count
                + " errors=" + errors + " distinct=" + distinct.Count + " papersOk=" + papersOk
                + " logsOk=" + logsOk
                + (outcome.Lines.Count > 0 ? " first=" + Flatten(outcome.Lines[0].Text) : ""));
        }

        // Shared predicate: single-file folder, paper committed with the expected TimeEnd and no log noise.
        private static void ShortFileCase(string id, string label, string sym, string fileName, DateTime expectedEnd)
        {
            string folder = Path.Combine(_scratch, "Set_b0950", sym, "Candle");
            Outcome outcome = RunLoad(folder);

            if (outcome.Threw)
            {
                Report(id, label, false, "THROW-SHAPE: " + outcome.ThrowText);
                return;
            }

            int errors = CountType(outcome, LogMessageType.Error);
            bool greenShape = outcome.SecurityNames.Count == 1
                && outcome.SecurityNames[0] == fileName
                && outcome.TesterCount == 1
                && outcome.TimeEnd == expectedEnd
                && outcome.Lines.Count == 0
                && errors == 0;

            if (greenShape)
            {
                Report(id, label, true,
                    "papers=1 timeEnd=" + Fmt(expectedEnd) + " lines=0");
                return;
            }

            if (outcome.SecurityNames.Count == 0 && outcome.Lines.Count == 0 && errors == 0)
            {
                Report(id, label, false,
                    "SILENT-REJECT reproduced: paper dropped by the silent per-file catch, 0 log lines"
                    + " | GREEN expects 1 paper " + fileName + ", timeEnd=" + Fmt(expectedEnd) + ", 0 lines");
                return;
            }

            Report(id, label, false,
                "UNEXPECTED-SHAPE: papers=" + outcome.SecurityNames.Count + " testerCount=" + outcome.TesterCount
                + " lines=" + outcome.Lines.Count + " errors=" + errors
                + " timeEnd=" + Fmt(outcome.TimeEnd)
                + (outcome.Lines.Count > 0 ? " first=" + Flatten(outcome.Lines[0].Text) : ""));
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
                if (list.Count > 0 && list[0] != null)
                {
                    outcome.TimeEnd = list[0].TimeEnd;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] == null)
                    {
                        continue;
                    }
                    TesterSnap snap = new TesterSnap();
                    snap.Name = list[i].Security != null ? list[i].Security.Name : "";
                    snap.TimeEnd = list[i].TimeEnd;
                    outcome.Testers.Add(snap);
                }
            }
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
            // Canonical set layout: Data\Set_<name>\<SYMBOL>\Candle, candle csv: date,time,ohlc,volume.
            string set = Path.Combine(_scratch, "Set_b0950");

            SeedCandleFolder(set, "SYM_t1_l19", "t1_l19.csv", Lines(19, 10), false);
            SeedCandleFolder(set, "SYM_t2_l3", "t2_l3.csv", Lines(3, 10), false);
            SeedCandleFolder(set, "SYM_t2_l4", "t2_l4.csv", Lines(4, 10), false);
            SeedCandleFolder(set, "SYM_t2_l9", "t2_l9.csv", Lines(9, 10), false);
            SeedCandleFolder(set, "SYM_t3_l24", "t3_l24.csv", Lines(24, 10), false);
            SeedCandleFolder(set, "SYM_t3_l100", "t3_l100.csv", Lines(100, 1), false);
            SeedCandleFolder(set, "SYM_t4_trailing", "t4_trailing.csv", Lines(130, 1), true);
            SeedCandleFolder(set, "SYM_t4b_124", "t4b_124_blank.csv", Lines(124, 1), true);

            string garbage = Path.Combine(set, "SYM_t5_garbage", "Candle");
            Directory.CreateDirectory(garbage);
            WriteLines(Path.Combine(garbage, "t5_garbage.csv"), new string[]
            {
                "not_a_candle,x,1,2,3,4,5"
            });
        }

        private static void SeedCandleFolder(string set, string sym, string fileName, string[] lines, bool trailingBlank)
        {
            string folder = Path.Combine(set, sym, "Candle");
            Directory.CreateDirectory(folder);
            if (!trailingBlank)
            {
                WriteLines(Path.Combine(folder, fileName), lines);
                return;
            }
            string[] withBlank = new string[lines.Length + 1];
            for (int i = 0; i < lines.Length; i++)
            {
                withBlank[i] = lines[i];
            }
            withBlank[lines.Length] = "";
            WriteLines(Path.Combine(folder, fileName), withBlank);
        }

        private static string[] Lines(int count, int stepMinutes)
        {
            string[] lines = new string[count];
            for (int i = 0; i < count; i++)
            {
                lines[i] = CandleLine(i, stepMinutes);
            }
            return lines;
        }

        private static string CandleLine(int index, int stepMinutes)
        {
            int minute = 600 + index * stepMinutes;
            int hour = minute / 60;
            int min = minute % 60;
            return "20110111," + hour.ToString("00") + min.ToString("00") + "00," +
                (19577 + index) + ".00000," + (19655 + index) + ".00000," + (19533 + index) + ".00000," +
                (19585 + index) + ".00000,2752";
        }

        private static DateTime CandleTime(int index, int stepMinutes)
        {
            return new DateTime(2011, 1, 11).AddMinutes(600 + index * stepMinutes);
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

        // ---------- localization pre-gate ----------

        // The U2 marker text is localized; the English oracle is only sound when Eng is resolved
        // before the very first localization call, through the CWD-pinned Engine\local.txt rule.
        private static bool EngPregate()
        {
            try
            {
                Directory.CreateDirectory("Engine");
                using (StreamWriter writer = new StreamWriter(Path.Combine("Engine", "local.txt"), false))
                {
                    writer.WriteLine("Eng");
                    writer.WriteLine("H:mm:ss");
                    writer.WriteLine("dd.MM.yyyy");
                }
            }
            catch (Exception error)
            {
                Console.WriteLine("PREGATE-WRITE " + error.GetType().Name + " " + error.Message);
                return false;
            }

            OsLocalization.CurLocalization = OsLocalization.OsLocalType.Eng;

            if (OsLocalization.CurLocalization != OsLocalization.OsLocalType.Eng)
            {
                Console.WriteLine("PREGATE CurLocalization=" + OsLocalization.CurLocalization
                    + " (Eng oracle is not armed)");
                return false;
            }

            string probe = OsLocalization.ConvertToLocString("Eng:PROBEEN_Ru:PROBERU_");
            if (probe != "PROBEEN")
            {
                Console.WriteLine("PREGATE probe returned: " + probe);
                return false;
            }

            Console.WriteLine("PREGATE Eng oracle armed (Engine\\local.txt seeded before first localization call)");
            return true;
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

        private static string Fmt(DateTime time)
        {
            return time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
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
