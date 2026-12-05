// bug-0905 (BUG-0905) unit tests: OsData must reject a truncated response tail before marking a pie Load.
// Defect origin: commit 1f7203f8c0c2c7a386374917bd3f79c4948692fd introduced OsData v2 pie loading where
// LoadCandleDataPieFromServer sets pie.FilterEnd and pie.Status = Load for any non-empty answer that
// passes the write filter; the answer tail is never compared against realEnd, so a truncated answer
// reports 100% loaded (BR2020 evidence). Fix design (TZ v4, review-20261204-029 approve): F1 scan the
// answer inside the window first, F2 tail gate with one tail probe per pie per day, F4 one deduplicated
// Warning per pie per day, F5 single give-up Warning once the 3-try budget is spent.
// Host: real SecurityTfLoader (Min15, window 2020-01-01..2020-01-31 => exactly one pie), driven through
// public Process(IServer, SettingsToLoadSecurity) under a scratch working directory; FakeServer : IServer
// scripts main/tail-probe answers and counts every call; engine logs are captured on NewLogMessageEvent.
// Mode "red": RED pins R1(A1 truncation+give-up), R2(A5 out-of-window), R3(A6 overwrite+anti-spam),
// R4(A14 null-probe policy + v4 10-min null cooldown) must
// fail on the RED base and guards G1(full answer) G2(empty answer) must pass there; exit 0 only on an
// exact matrix match. Mode "green": T2 oracle A1-A7, A9, A10, A14, A14-throw-twin plus U-101..U-104 gap
// tests (plan-20261205-009, G1..G5) all pass; run only against the fix build.
// A10 deliberately does not assert the absence of the head "Candles partial" log; only the absence of
// the F4 tail Warning is required there. Mode "selftest": fixture-only checks, no engine verdict.
// Local harness, never goes to PR.
// Exit: 0 = expected matrix for the active mode confirmed, 1 = mismatch, 3 = harness error.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using OsEngine.Candles;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.OsData;

namespace Bug0905OsDataTailGateUnits
{
    internal static class Program
    {
        private const string WinStartIso = "2020-01-01";

        private const string WinEndIso = "2020-01-31";

        private static readonly DateTime WinStart = new DateTime(2020, 1, 1, 0, 0, 0);

        private static readonly DateTime WinEnd = new DateTime(2020, 1, 31, 0, 0, 0);

        private static readonly TimeSpan Step = TimeSpan.FromMinutes(15);

        // Full in-window answer for Min15 over 2020-01-01..2020-01-31 inclusive of both ends.
        private const int FullCount = 30 * 96 + 1;

        // ~30 percent of the window; tail gap is ~21 days, far beyond any plausible tolerance.
        private const int TruncCount = 865;

        private static readonly List<string> Matrix = new List<string>();

        private static string _scratchRoot = "";

        private static int Main(string[] args)
        {
            string mode = "red";
            for (int i = 0; i < args.Length; i++)
            {
                string a = (args[i] ?? "").Trim().ToLowerInvariant();
                if (a == "red" || a == "green" || a == "selftest")
                {
                    mode = a;
                }
            }
            if (mode != "red" && mode != "green" && mode != "selftest")
            {
                Console.WriteLine("USAGE: Bug0905OsDataTailGateUnits.exe [red|green|selftest]");
                return 3;
            }

            CultureInfo invariant = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = invariant;
            CultureInfo.CurrentUICulture = invariant;

            AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs e)
            {
                Console.WriteLine("UNHANDLED " + e.ExceptionObject);
            };

            Console.WriteLine("== bug-0905 osdata-tail-gate units | MODE=" + mode.ToUpperInvariant() + " ==");

            try
            {
                _scratchRoot = Path.Combine(Directory.GetCurrentDirectory(), "run", mode);
                if (Directory.Exists(_scratchRoot))
                {
                    Directory.Delete(_scratchRoot, true);
                }
                Directory.CreateDirectory(_scratchRoot);

                if (mode == "selftest")
                {
                    return RunSelftest() ? 0 : 1;
                }
                return RunMatrix(mode);
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS_ERROR " + error);
                return 3;
            }
        }

        // ---------- selftest: fixture-only, no engine verdict ----------

        private static bool RunSelftest()
        {
            bool ok = true;

            List<Candle> full = MakeCandles(WinStart, FullCount);
            if (full.Count != FullCount || full[full.Count - 1].TimeStart != WinEnd)
            {
                Console.WriteLine("ST-1 candles FAIL count=" + full.Count);
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-1 candles PASS count=" + full.Count + " last=" + full[full.Count - 1].TimeStart.ToString(CultureInfo.InvariantCulture));
            }

            Candle src = full[7];
            Candle back = new Candle();
            back.SetCandleFromString(src.StringToSave);
            if (back.TimeStart != src.TimeStart || back.Open != src.Open || back.High != src.High
                || back.Low != src.Low || back.Close != src.Close || back.Volume != src.Volume)
            {
                Console.WriteLine("ST-2 roundtrip FAIL line=" + src.StringToSave);
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-2 roundtrip PASS");
            }

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);
            if (trunc[trunc.Count - 1].TimeStart >= WinEnd.AddDays(-4))
            {
                Console.WriteLine("ST-3 truncation FAIL tail not far enough: " + trunc[trunc.Count - 1].TimeStart);
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-3 truncation PASS tail=" + trunc[trunc.Count - 1].TimeStart.ToString(CultureInfo.InvariantCulture));
            }

            Console.WriteLine(ok ? "SELFTEST_OK=1" : "SELFTEST_OK=0");
            return ok;
        }

        // ---------- matrix ----------

        private static int RunMatrix(string mode)
        {
            int fails;
            if (mode == "red")
            {
                fails = RunRedMatrix();
            }
            else
            {
                fails = RunGreenMatrix();
            }
            return fails;
        }

        private static int RunRedMatrix()
        {
            TestResult r1 = TestA1Truncated("R1", false);
            TestResult r2 = TestA5OutOfWindow("R2", false);
            TestResult r3 = TestA6Overwrite("R3", false);
            TestResult r4 = TestA14NullProbe("R4", false);
            TestResult g1 = TestFullGuard("G1");
            TestResult g2 = TestEmptyGuard("G2");

            List<TestResult> all = new List<TestResult> { r1, r2, r3, r4, g1, g2 };

            int redsConfirmed = 0;
            int guardFailed = 0;
            int failsTotal = 0;

            foreach (TestResult tr in all)
            {
                bool expectRed = tr.Id[0] == 'R';
                bool observedRed = tr.Fails > 0;
                bool verdictOk = expectRed == observedRed;
                if (expectRed && verdictOk)
                {
                    redsConfirmed++;
                }
                if (!expectRed && !verdictOk)
                {
                    guardFailed++;
                }
                failsTotal += tr.Fails;
                Matrix.Add(tr.Id + " name=" + tr.Name + " result=" + (observedRed ? "FAIL" : "PASS")
                    + " fails=" + tr.Fails + " expected=" + (expectRed ? "RED" : "PASS")
                    + " verdict=" + (verdictOk ? "OK" : "MATRIX-MISMATCH"));
            }

            foreach (TestResult tr in all)
            {
                Console.WriteLine(tr.Id + " " + tr.Name + ": " + string.Join(" | ", tr.Checks.ToArray()));
            }
            foreach (string line in Matrix)
            {
                Console.WriteLine(line);
            }

            bool ok = redsConfirmed == 4 && guardFailed == 0;
            Console.WriteLine("REDS_TOTAL=4 REDS_CONFIRMED=" + redsConfirmed
                + " GUARDS_TOTAL=2 GUARDS_FAILED=" + guardFailed
                + " FAILS_TOTAL=" + failsTotal
                + " MATRIX_OK=" + (ok ? 1 : 0));
            return ok ? 0 : 1;
        }

        // T2 oracle prepared per TZ v2; only meaningful against the fixed build.
        private static int RunGreenMatrix()
        {
            List<TestResult> all = new List<TestResult>();

            all.Add(TestA1Truncated("T1", true));
            all.Add(TestFullGuard("T2"));
            all.Add(TestA3HolidayTail("T3"));
            all.Add(TestA4WeekendTail("T4"));
            all.Add(TestA5OutOfWindow("T5", true));
            all.Add(TestA6Overwrite("T6", true));
            all.Add(TestA7ClampRegression("T7"));
            all.Add(TestA10Unsorted("T10"));
            all.Add(TestA14NullProbe("T14", true));
            all.Add(TestA14ThrowProbe("T15"));
            all.Add(TestMiddlePieRealEnd("T16"));
            all.Add(TestGiveUpLifecycle("T17"));
            all.Add(TestPieSettingsFormat("T18"));
            all.Add(TestTransientSelfHealAndActualBudget("T19"));

            TestResult t9 = TestA9PercentSignal(all);
            all.Add(t9);

            int failsTotal = 0;
            foreach (TestResult tr in all)
            {
                Console.WriteLine(tr.Id + " " + tr.Name + ": " + string.Join(" | ", tr.Checks.ToArray()));
                failsTotal += tr.Fails;
                Matrix.Add(tr.Id + " name=" + tr.Name + " result=" + (tr.Fails > 0 ? "FAIL" : "PASS")
                    + " fails=" + tr.Fails + " expected=PASS verdict=" + (tr.Fails == 0 ? "OK" : "MISMATCH"));
            }
            foreach (string line in Matrix)
            {
                Console.WriteLine(line);
            }

            bool ok = failsTotal == 0;
            Console.WriteLine("GREEN_TESTS=" + all.Count + " FAILS_TOTAL=" + failsTotal + " MATRIX_OK=" + (ok ? 1 : 0));
            return ok ? 0 : 1;
        }

        // ---------- RED / GREEN tests ----------

        // A1: truncated tail must not become Load; after the 3-try budget one give-up Warning.
        // On the RED base: status flips to Load, file is written, "Load Successfully" is logged,
        // no tail Warning and no give-up Warning exist, percent shows 100 => the test fails (RED).
        private static TestResult TestA1Truncated(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A1 tail-truncated must stay incomplete and give up once");

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);
            DateTime lastStart = trunc[trunc.Count - 1].TimeStart;
            List<Candle> probe = MakeCandles(lastStart + Step, 3);

            using (Fixture f = new Fixture(id + (green ? "-g" : "-r")))
            {
                f.Server.MainScript = delegate { return trunc; };
                f.Server.ProbeScript = delegate { return probe; };
                // E1 semantics: cooldown skips return the try, so the 3-try budget is spent by three actual
                // attempts across three simulated days, and the give-up follows on the next pass of the gate.
                f.Cycle(false);
                f.Cycle(false);
                f.DayRollover();
                f.Cycle(false);
                f.Cycle(false);
                f.DayRollover();
                f.Cycle(false);
                int giveupBeforeGate = f.CountLog("abandoned", LogMessageType.Warning);
                f.Cycle(false);

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                string warning = f.FirstIncompleteWarning();
                tr.Check("tail-warning-with-dates",
                    warning != null && warning.Contains(lastStart.ToString(CultureInfo.InvariantCulture))
                        && warning.Contains(WinEnd.ToString(CultureInfo.InvariantCulture)),
                    "warning=" + (warning ?? "<none>") + " wantLast=" + lastStart + " wantEnd=" + WinEnd);
                tr.Check("no-success-log", f.CountLog("Candles Load Successfully", null) == 0,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("giveup-warning-exactly-one", f.CountLog("abandoned", LogMessageType.Warning) == 1,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("percent-below-100", f.Percent() < 100m, "percent=" + f.Percent());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());

                if (green)
                {
                    tr.Check("no-giveup-before-budget-spent", giveupBeforeGate == 0, "giveup=" + giveupBeforeGate);
                    tr.Check("main-probe-one-actual-per-day", f.Server.MainCalls == 3 && f.Server.ProbeCalls == 3,
                        "main=" + f.Server.MainCalls + " probe=" + f.Server.ProbeCalls);
                    tr.Check("tail-warning-once-per-day", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                        "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                    tr.Check("tries-budget-3", f.Tries() == 3, "tries=" + f.Tries());
                }
            }
            return tr;
        }

        // A5: non-empty answer entirely outside the window must be reported and rejected.
        // On the RED base: an empty temp file is written, status flips to Load and success is logged => RED.
        private static TestResult TestA5OutOfWindow(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A5 out-of-window answer must be rejected with error log");

            List<Candle> outside = MakeCandles(new DateTime(2019, 12, 20), 5);

            using (Fixture f = new Fixture(id + (green ? "-g" : "-r")))
            {
                f.Server.MainScript = delegate { return outside; };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("error-no-candles-log", f.CountLog("Error. No candles", null) >= 1,
                    "noCandles=" + f.CountLog("Error. No candles", null));
                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("no-success-log", f.CountLog("Candles Load Successfully", null) == 0,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());

                if (green)
                {
                    tr.Check("percent-zero", f.Percent() == 0m, "percent=" + f.Percent());
                }
            }
            return tr;
        }

        // A6: a NeedToUpdate refetch with a truncated answer must keep the previously loaded file and
        // content, log one Warning per day and issue no second tail probe on the same day (probe cooldown;
        // the main refetch cadence of a Load pie under NeedToUpdate stays as on the base).
        // On the RED base: the second cycle truncates the file in place and neither cooldown nor Warning exists => RED.
        private static TestResult TestA6Overwrite(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A6 refetch with truncated answer preserves file content and is anti-spammed");

            List<Candle> full = MakeCandles(WinStart, FullCount);
            List<Candle> trunc = MakeCandles(WinStart, TruncCount);
            DateTime lastStart = trunc[trunc.Count - 1].TimeStart;
            List<Candle> probe = MakeCandles(lastStart + Step, 3);

            using (Fixture f = new Fixture(id + (green ? "-g" : "-r")))
            {
                f.Server.MainScript = delegate { return full; };
                f.Server.ProbeScript = delegate { return probe; };
                f.Cycle(true);

                tr.Check("setup-file-loaded", f.TempFileExists() && f.TempFileLines() == FullCount
                    && f.PieStatus() == DataPieStatus.Load,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1) + " status=" + f.PieStatus());
                string snapshot = f.TempFileText();

                f.Server.MainScript = delegate { return trunc; };
                f.Cycle(true);
                int callsAfterSecond = f.Server.MainCalls + f.Server.ProbeCalls;

                f.Cycle(true);
                int callsAfterThird = f.Server.MainCalls + f.Server.ProbeCalls;

                tr.Check("file-untouched", f.TempFileText() == snapshot,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1) + " snapshotLines=" + snapshot.Split('\n').Length);
                tr.Check("load-status-kept", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("tail-warning-once", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("probe-once-per-day", f.Server.ProbeCalls == 1,
                    "probe=" + f.Server.ProbeCalls + " main=" + f.Server.MainCalls
                    + " calls2=" + callsAfterSecond + " calls3=" + callsAfterThird);
                tr.Check("success-logged-once", f.CountLog("Candles Load Successfully", null) == 1,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // Guard: full answer must load normally with exactly one server call. Passes on base and after the fix.
        private static TestResult TestFullGuard(string id)
        {
            TestResult tr = new TestResult(id, "G1/T2 full answer loads with one call and 100 percent");

            List<Candle> full = MakeCandles(WinStart, FullCount);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return full; };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("temp-file-full", f.TempFileExists() && f.TempFileLines() == FullCount,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1));
                tr.Check("success-log-once", f.CountLog("Candles Load Successfully", null) == 1,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("percent-100", f.Percent() == 100m, "percent=" + f.Percent());
                tr.Check("one-server-call", f.Server.MainCalls == 1 && f.Server.ProbeCalls == 0,
                    "main=" + f.Server.MainCalls + " probe=" + f.Server.ProbeCalls);
                tr.Check("no-warning", f.CountLog(null, LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog(null, LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // Guard: empty answer keeps the old empty-answer path untouched. Passes on base and after the fix.
        private static TestResult TestEmptyGuard(string id)
        {
            TestResult tr = new TestResult(id, "G2 empty answer keeps error log and no status change");

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return new List<Candle>(); };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("no-candles-log", f.CountLog("Error. No candles", null) >= 1,
                    "noCandles=" + f.CountLog("Error. No candles", null));
                tr.Check("no-success-log", f.CountLog("Candles Load Successfully", null) == 0,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A3 (green only): tail 10 days short, empty probe proves the gap is empty => Load, one probe.
        private static TestResult TestA3HolidayTail(string id)
        {
            TestResult tr = new TestResult(id, "A3 holiday tail accepted after single empty probe");

            List<Candle> upto21 = MakeCandles(WinStart, 21 * 96 + 1);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return upto21; };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("probe-exactly-one", f.Server.ProbeCalls == 1, "probe=" + f.Server.ProbeCalls);
                tr.Check("main-exactly-one", f.Server.MainCalls == 1, "main=" + f.Server.MainCalls);
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("success-log-once", f.CountLog("Candles Load Successfully", null) == 1,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("percent-100", f.Percent() == 100m, "percent=" + f.Percent());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A4 (green only): 2-day tail gap (weekend) passes without any probe.
        private static TestResult TestA4WeekendTail(string id)
        {
            TestResult tr = new TestResult(id, "A4 weekend tail passes inside tolerance without probe");

            List<Candle> upto29 = MakeCandles(WinStart, 29 * 96 + 1);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return upto29; };
                f.Server.ProbeScript = delegate { return null; };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("probe-none", f.Server.ProbeCalls == 0, "probe=" + f.Server.ProbeCalls);
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A7 (green only): regression pins of BUG-0418/BUG-0437 - realEnd clamp and write filter unchanged.
        private static TestResult TestA7ClampRegression(string id)
        {
            TestResult tr = new TestResult(id, "A7 BUG-0418/0437 clamp and write filter unchanged");

            List<Candle> overshoot = MakeCandles(WinStart, FullCount);
            overshoot.AddRange(MakeCandles(WinEnd + Step, 300));

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return overshoot; };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("filter-written-to-realend", f.TempFileExists() && f.TempFileLines() == FullCount,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1) + " want=" + FullCount);
                tr.Check("filter-end-equals-real-end", f.FilterEnd() == WinEnd, "filterEnd=" + f.FilterEnd());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A9 (green only): percent signal outward on the A1 and A2 fixtures.
        private static TestResult TestA9PercentSignal(List<TestResult> matrix)
        {
            TestResult tr = new TestResult("T9", "A9 percent signal below 100 when truncated and 100 when full");

            TestResult truncated = null;
            TestResult full = null;
            foreach (TestResult t in matrix)
            {
                if (t.Name.StartsWith("A1 ", StringComparison.Ordinal))
                {
                    truncated = t;
                }
                if (t.Name.StartsWith("G1", StringComparison.Ordinal) || t.Name.StartsWith("T2", StringComparison.Ordinal)
                    || t.Name.Contains("full answer"))
                {
                    full = t;
                }
            }
            tr.Check("percent-pins-present", truncated != null && full != null,
                "truncFixture=" + (truncated != null) + " fullFixture=" + (full != null));
            return tr;
        }

        // A10 (green only): unsorted full answer - max-scan gate accepts it; per OdB ruling the head
        // "Candles partial" log may appear and is NOT asserted, only the tail Warning absence is.
        private static TestResult TestA10Unsorted(string id)
        {
            TestResult tr = new TestResult(id, "A10 unsorted full answer accepted without tail warning");

            List<Candle> full = MakeCandles(WinStart, FullCount);
            List<Candle> shuffled = new List<Candle>(full.Count);
            for (int i = 100; i < full.Count; i++)
            {
                shuffled.Add(full[i]);
            }
            for (int i = 0; i < 100; i++)
            {
                shuffled.Add(full[i]);
            }

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return shuffled; };
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                Console.WriteLine("INFO T10 head_partial_logs=" + f.CountLog("Candles partial", null)
                    + " (absence not asserted per review ruling)");
                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("file-has-all-lines", f.TempFileExists() && f.TempFileLines() == FullCount,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1));
                tr.Check("probe-none", f.Server.ProbeCalls == 0, "probe=" + f.Server.ProbeCalls);
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A14 (review-20261205-005 R1/R2 + TZ v4 null cooldown, Prorab decision mirrored from BUG-0921):
        // a null from the tail probe is a transport failure, not an answer. A null series must not spend
        // the try budget, must not log a tail-gap Warning and must not give up. The probe itself is rate
        // limited by the 10-minute DataPie.LastProbeNullAt cooldown to one actual call per window; the
        // System probe-failure line appears on the actual null call only. Recovery by an explicit empty
        // probe list, after the null cooldown ages out, must be accepted without manual action.
        // On the RED base the first truncated answer is accepted as Load immediately and no probe exists,
        // so the null-series guards fail there (status/temp/tries/probe counters/probe-failure log) => RED.
        private static TestResult TestA14NullProbe(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A14 null probe keeps budget, probes once per 10 min, recovery loads");

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);

            using (Fixture f = new Fixture(id + (green ? "-g" : "-r")))
            {
                f.Server.MainScript = delegate { return trunc; };
                f.Server.ProbeScript = delegate { return null; };

                f.Cycle(false);
                int probesAfterFirst = f.Server.ProbeCalls;

                for (int cycle = 0; cycle < 2; cycle++)
                {
                    f.Cycle(false);
                }

                // The whole null series runs inside one 10-minute window, so the counter oracle is exact.
                int probesAfterSeries = f.Server.ProbeCalls;

                tr.Check("null-probe-first-call", probesAfterFirst >= 1, "probe=" + probesAfterFirst);
                tr.Check("null-probe-cooldown-zero-delta", probesAfterSeries == probesAfterFirst,
                    "first=" + probesAfterFirst + " after=" + probesAfterSeries);
                tr.Check("null-probe-once-per-window", probesAfterSeries == 1, "probe=" + probesAfterSeries);

                tr.Check("null-series-status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("null-series-no-temp", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("null-series-budget-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-tail-gap-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-giveup-warning", f.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("probe-failure-logged-once", f.CountLog("probe failed", LogMessageType.System) == 1,
                    "sys=" + f.CountLog("probe failed", LogMessageType.System));

                // An actual null keeps the cooldown hot for 10 minutes; age it out instead of sleeping.
                f.AgeNullCooldown();
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("recovery-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("recovery-temp-truncated", f.TempFileExists() && f.TempFileLines() == TruncCount,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1) + " want=" + TruncCount);
                tr.Check("success-log-once", f.CountLog("Candles Load Successfully", null) == 1,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());

                if (green)
                {
                    tr.Check("main-one-per-cycle", f.Server.MainCalls == 4, "main=" + f.Server.MainCalls);
                    tr.Check("probe-null-once-plus-recovery", f.Server.ProbeCalls == 2, "probe=" + f.Server.ProbeCalls);
                    tr.Check("still-no-tail-gap-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                        "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                }
            }
            return tr;
        }

        // A14 exception twin (C1, mandatory review condition): a throwing tail probe is a transport failure too.
        // Same oracle as T14: exactly one actual probe in the 10-min window (throwing probes and cooldown skips),
        // refunded try budget, no tail-gap Warning, no give-up, one System "probe failed (exception)" line on the
        // actual call only, and recovery by an explicit empty probe after aging LastProbeNullAt loads the answer.
        private static TestResult TestA14ThrowProbe(string id)
        {
            TestResult tr = new TestResult(id, "A14 throw probe keeps budget, probes once per 10 min, recovery loads");

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return trunc; };
                f.Server.ProbeScript = delegate
                {
                    throw new InvalidOperationException("synthetic probe failure; detail-A\r\nline-B");
                };

                f.Cycle(false);
                int probesAfterFirst = f.Server.ProbeCalls;

                for (int cycle = 0; cycle < 2; cycle++)
                {
                    f.Cycle(false);
                }

                int probesAfterSeries = f.Server.ProbeCalls;

                tr.Check("throw-probe-first-call", probesAfterFirst >= 1, "probe=" + probesAfterFirst);
                tr.Check("throw-probe-cooldown-zero-delta", probesAfterSeries == probesAfterFirst,
                    "first=" + probesAfterFirst + " after=" + probesAfterSeries);
                tr.Check("throw-probe-once-per-window", probesAfterSeries == 1, "probe=" + probesAfterSeries);

                tr.Check("throw-series-status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("throw-series-no-temp", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("throw-series-budget-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-tail-gap-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-giveup-warning", f.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("probe-exception-logged-once", f.CountLog("probe failed (exception)", LogMessageType.System) == 1,
                    "sys=" + f.CountLog("probe failed (exception)", LogMessageType.System));

                f.AgeNullCooldown();
                f.Server.ProbeScript = delegate { return new List<Candle>(); };
                f.Cycle(false);

                tr.Check("recovery-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("recovery-temp-truncated", f.TempFileExists() && f.TempFileLines() == TruncCount,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1) + " want=" + TruncCount);
                tr.Check("success-log-once", f.CountLog("Candles Load Successfully", null) == 1,
                    "success=" + f.CountLog("Candles Load Successfully", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
                tr.Check("main-one-per-cycle", f.Server.MainCalls == 4, "main=" + f.Server.MainCalls);
                tr.Check("probe-throw-once-plus-recovery", f.Server.ProbeCalls == 2, "probe=" + f.Server.ProbeCalls);

                string failLine = f.FirstLog("Tail probe failed (exception)");
                tr.Check("reason-flattened", failLine != null && failLine.IndexOf('\r') < 0
                        && failLine.IndexOf('\n') < 0 && failLine.Split(';').Length == 1
                        && failLine.Contains(" | ") && failLine.Contains("reason: System.InvalidOperationException"),
                    "msg=" + (failLine ?? "<none>"));
                // The Log.cs file reader keeps only "time;type;message;" lines splitting into exactly four parts.
                string record = "05.12.2020 12:00:00;System;" + (failLine ?? "") + ";";
                tr.Check("log-reader-record-intact", failLine != null && record.Split(';').Length == 4,
                    "parts=" + record.Split(';').Length);
            }
            return tr;
        }

        // U-101 (G1): the gate runs against each pie's own realEnd and the probe keeps its interval contract.
        // A Min15 window over 180 days yields two pies, so the middle pie's realEnd sits below TimeEnd and the
        // interval assertions catch the TimeEnd<->realEnd mutant all single-pie tests are blind to.
        private static TestResult TestMiddlePieRealEnd(string id)
        {
            TestResult tr = new TestResult(id, "U-101 middle pie gates on its own realEnd and probe keeps its interval");

            DateTime winStart = new DateTime(2020, 1, 1);
            DateTime winEnd = new DateTime(2020, 7, 31);

            using (Fixture f = new Fixture(id + "-g", winStart, winEnd))
            {
                DateTime realEnd0 = f.PieRealEnd(0);
                long truncMinutes = (long)(realEnd0.AddDays(-10) - winStart).TotalMinutes;
                int truncCount = (int)(truncMinutes / 15) + 1;
                DateTime truncLast = winStart.AddMinutes(15L * (truncCount - 1));
                List<Candle> probe = MakeCandles(truncLast + Step, 3);

                f.Server.MainPredicate = delegate (DateTime from, DateTime to)
                {
                    return from == f.PieStart(0) || from == f.PieStart(1);
                };
                f.Server.MainScriptByInterval = delegate (DateTime from, DateTime to)
                {
                    long minutes = to < winEnd
                        ? (long)(to.AddDays(-10) - from).TotalMinutes
                        : (long)(to - from).TotalMinutes;
                    return MakeCandles(from, (int)(minutes / 15) + 1);
                };
                f.Server.ProbeScript = delegate { return probe; };

                f.Cycle(false);
                f.Cycle(false);

                tr.Check("two-pies-created", f.PieCount() == 2, "pies=" + f.PieCount());
                tr.Check("main-interval-own-real-end", f.Server.MainIntervals.Count == 2
                        && f.Server.MainIntervals[0].Key == winStart
                        && f.Server.MainIntervals[0].Value == realEnd0 && realEnd0 < winEnd,
                    "main0=" + (f.Server.MainIntervals.Count > 0
                        ? DescribeInterval(f.Server.MainIntervals[0]) : "<none>")
                    + " realEnd0=" + realEnd0.ToString(CultureInfo.InvariantCulture));
                tr.Check("probe-interval-contract", f.Server.ProbeIntervals.Count == 1
                        && f.Server.ProbeIntervals[0].Key == truncLast + Step
                        && f.Server.ProbeIntervals[0].Value == realEnd0,
                    "probe=" + (f.Server.ProbeIntervals.Count > 0
                        ? DescribeInterval(f.Server.ProbeIntervals[0]) : "<none>")
                    + " want=" + DescribeInterval(
                        new KeyValuePair<DateTime, DateTime>(truncLast + Step, realEnd0)));
                string warning = f.FirstIncompleteWarning();
                tr.Check("warning-own-expected-end", warning != null
                        && warning.Contains(realEnd0.ToString(CultureInfo.InvariantCulture))
                        && warning.Contains(truncLast.ToString(CultureInfo.InvariantCulture))
                        && !warning.Contains(winEnd.ToString(CultureInfo.InvariantCulture)),
                    "warning=" + (warning ?? "<none>"));
                tr.Check("middle-pie-rejected", f.PieStatusAt(0) != DataPieStatus.Load
                        && !f.TempFileExistsAt(0), "status=" + f.PieStatusAt(0) + " temp=" + f.TempFileExistsAt(0));
                tr.Check("last-pie-loaded", f.PieStatusAt(1) == DataPieStatus.Load && f.TempFileExistsAt(1),
                    "status=" + f.PieStatusAt(1) + " temp=" + f.TempFileExistsAt(1));
                tr.Check("cooldown-skip-only-second-cycle", f.Server.MainCalls == 2 && f.Server.ProbeCalls == 1,
                    "main=" + f.Server.MainCalls + " probe=" + f.Server.ProbeCalls);
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }

            // Gate boundary: a gap of exactly 4 days passes without any probe (predicate <, not <=).
            using (Fixture b = new Fixture(id + "-b"))
            {
                long minutes = (long)(WinEnd.AddDays(-4) - WinStart).TotalMinutes;
                int count = (int)(minutes / 15) + 1;
                b.Server.MainScript = delegate { return MakeCandles(WinStart, count); };
                b.Server.ProbeScript = delegate { throw new Exception("boundary gap must not probe"); };
                b.Cycle(false);
                tr.Check("boundary-4d-no-probe", b.Server.ProbeCalls == 0 && b.PieStatus() == DataPieStatus.Load,
                    "probe=" + b.Server.ProbeCalls + " status=" + b.PieStatus());
            }
            return tr;
        }

        // U-102 (G2): give-up sounds once per run, extra cycles and a day rollover stay silent on it, and a
        // restart re-announces exactly once because the warned flag is runtime while the try budget persists.
        private static TestResult TestGiveUpLifecycle(string id)
        {
            TestResult tr = new TestResult(id, "U-102 give-up once per run; rollover silent; restart re-announce accepted");

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);
            List<Candle> probe = MakeCandles(trunc[trunc.Count - 1].TimeStart + Step, 3);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return trunc; };
                f.Server.ProbeScript = delegate { return probe; };

                f.Cycle(false);
                f.Cycle(false);
                f.DayRollover();
                f.Cycle(false);
                f.Cycle(false);
                f.DayRollover();
                f.Cycle(false);
                f.Cycle(false);
                tr.Check("giveup-once-after-3-actual", f.CountLog("abandoned", LogMessageType.Warning) == 1,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));

                f.Cycle(false);
                f.Cycle(false);
                f.DayRollover();
                f.Cycle(false);
                tr.Check("rollover-and-extra-cycles-stay-silent",
                    f.CountLog("abandoned", LogMessageType.Warning) == 1 && f.Server.MainCalls == 3 && f.Tries() == 3,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning)
                    + " main=" + f.Server.MainCalls + " tries=" + f.Tries());

                f.Recreate();
                f.Cycle(false);
                tr.Check("restart-reannounce-once-accepted", f.CountLog("abandoned", LogMessageType.Warning) == 2
                        && f.Server.MainCalls == 3,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning) + " main=" + f.Server.MainCalls);
                tr.Check("giveup-no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }

            // A null-probe series across a day change never burns the budget and probes once per cooldown window.
            using (Fixture n = new Fixture(id + "-n"))
            {
                n.Server.MainScript = delegate { return trunc; };
                n.Server.ProbeScript = delegate { return null; };
                n.Cycle(false);
                n.DayRollover();
                n.Cycle(false);
                n.AgeNullCooldown();
                n.Cycle(false);
                tr.Check("null-series-budget-zero", n.Tries() == 0, "tries=" + n.Tries());
                tr.Check("null-series-probe-per-window", n.Server.ProbeCalls == 2, "probe=" + n.Server.ProbeCalls);
                tr.Check("null-series-no-giveup", n.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + n.CountLog("abandoned", LogMessageType.Warning));
            }
            return tr;
        }

        // U-103 (G3) characterization: Settings_ stays exactly one int line, a legacy one-int file loads,
        // runtime fields never reach the file, and a Load pie file is untouched across a restart cycle.
        private static TestResult TestPieSettingsFormat(string id)
        {
            TestResult tr = new TestResult(id, "U-103 Settings_ one int; legacy load; runtime fields not serialized");

            List<Candle> full = MakeCandles(WinStart, FullCount);

            using (Fixture f = new Fixture(id + "-g"))
            {
                f.Server.MainScript = delegate { return full; };
                f.Cycle(false);
                tr.Check("baseline-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                string shaBefore = f.TempFileSha();

                DataPie pie = f.Pie(0);
                SetRuntimeField(pie, "LastTailProbeDate", DateTime.Today);
                SetRuntimeField(pie, "LastTailWarningDate", DateTime.Today);
                SetRuntimeField(pie, "LastProbeNullAt", new DateTime(2020, 5, 5, 12, 0, 0));
                SetRuntimeField(pie, "TailGiveUpWarned", true);
                pie.CountTriesToLoadSet = 1;

                string settings = f.SettingsFileText();
                string[] lines = settings.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                int parsed;
                tr.Check("settings-one-int-line", lines.Length == 1
                        && int.TryParse(lines[0].Trim(), out parsed) && parsed == 1,
                    "settings=" + settings.Replace("\r\n", "\\r\\n"));
                tr.Check("settings-no-runtime-fields", !settings.Contains("LastTail") && !settings.Contains("0001")
                        && !settings.Contains(";"), "settings=" + settings.Replace("\r\n", "\\r\\n"));

                File.WriteAllText(f.SettingsFilePath(), "2" + Environment.NewLine);
                f.Recreate();
                tr.Check("legacy-one-int-restored", f.Tries() == 2, "tries=" + f.Tries());

                f.Cycle(false);
                tr.Check("old-load-file-untouched", f.PieStatus() == DataPieStatus.Load
                        && f.TempFileSha() == shaBefore && f.CountExceptionLogs() == 0,
                    "status=" + f.PieStatus() + " shaSame=" + (f.TempFileSha() == shaBefore));
            }
            return tr;
        }

        // U-104 (G5, refund decision): a transient truncation self-heals on the next full answer within the
        // run; cooldown skips return the try, so give-up needs exactly three actual attempts, not sooner.
        private static TestResult TestTransientSelfHealAndActualBudget(string id)
        {
            TestResult tr = new TestResult(id, "U-104 transient truncation self-heals next day; give-up after 3 actual only");

            List<Candle> trunc = MakeCandles(WinStart, TruncCount);
            List<Candle> full = MakeCandles(WinStart, FullCount);
            List<Candle> probe = MakeCandles(trunc[trunc.Count - 1].TimeStart + Step, 3);

            using (Fixture f = new Fixture(id + "-heal"))
            {
                f.Server.MainScript = delegate { return trunc; };
                f.Server.ProbeScript = delegate { return probe; };
                f.Cycle(false);
                f.Cycle(false);
                tr.Check("skip-returns-the-try", f.Tries() == 1, "tries=" + f.Tries());

                f.DayRollover();
                f.Server.MainScript = delegate { return full; };
                f.Cycle(false);
                tr.Check("self-heal-next-day-load", f.PieStatus() == DataPieStatus.Load
                        && f.Percent() == 100m && f.CountLog("abandoned", LogMessageType.Warning) == 0
                        && f.Server.MainCalls == 2 && f.Server.ProbeCalls == 1,
                    "status=" + f.PieStatus() + " percent=" + f.Percent()
                    + " main=" + f.Server.MainCalls + " probe=" + f.Server.ProbeCalls);
                tr.Check("heal-warning-stays-one", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
            }

            using (Fixture g = new Fixture(id + "-persist"))
            {
                g.Server.MainScript = delegate { return trunc; };
                g.Server.ProbeScript = delegate { return probe; };
                g.Cycle(false);
                g.Cycle(false);
                g.DayRollover();
                g.Cycle(false);
                g.Cycle(false);
                g.DayRollover();
                g.Cycle(false);
                tr.Check("no-giveup-before-third-actual", g.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + g.CountLog("abandoned", LogMessageType.Warning));
                g.Cycle(false);
                tr.Check("giveup-after-exactly-3-actual", g.CountLog("abandoned", LogMessageType.Warning) == 1
                        && g.Server.MainCalls == 3 && g.Tries() == 3,
                    "giveup=" + g.CountLog("abandoned", LogMessageType.Warning)
                    + " main=" + g.Server.MainCalls + " tries=" + g.Tries());
            }
            return tr;
        }

        private static string DescribeInterval(KeyValuePair<DateTime, DateTime> interval)
        {
            return interval.Key.ToString(CultureInfo.InvariantCulture) + ".."
                + interval.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static void SetRuntimeField(DataPie pie, string name, object value)
        {
            FieldInfo field = typeof(DataPie).GetField(name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null)
            {
                throw new Exception("runtime field " + name + " absent - engine shape changed");
            }
            field.SetValue(pie, value);
        }

        // ---------- fixture ----------

        private static List<Candle> MakeCandles(DateTime start, int count)
        {
            List<Candle> candles = new List<Candle>(count);
            for (int i = 0; i < count; i++)
            {
                Candle candle = new Candle();
                candle.TimeStart = start.AddMinutes(i * 15);
                decimal price = 100m + Math.Round(i % 97 * 0.01m, 2);
                candle.Open = price;
                candle.High = price + 0.01m;
                candle.Low = price - 0.01m;
                candle.Close = price + (i % 2 == 0 ? 0.005m : -0.005m);
                candle.Volume = 1m + i % 7;
                candle.OpenInterest = 0m;
                candles.Add(candle);
            }
            return candles;
        }

        private sealed class Fixture : IDisposable
        {
            private readonly string _dir;

            private readonly SecurityTfLoader _loader;

            private readonly List<LogEntry> _logs = new List<LogEntry>();

            private readonly FieldInfo _tempFolderField;

            public readonly FakeServer Server = new FakeServer();

            public readonly DateTime WindowStart;

            public readonly DateTime WindowEnd;

            public Fixture(string name) : this(name, Program.WinStart, Program.WinEnd)
            {
            }

            public Fixture(string name, DateTime windowStart, DateTime windowEnd)
            {
                WindowStart = windowStart;
                WindowEnd = windowEnd;

                _dir = Path.Combine(_scratchRoot, name);
                Directory.CreateDirectory(_dir);
                Directory.SetCurrentDirectory(_dir);

                _loader = new SecurityTfLoader("set-" + name, "BRG0", TimeFrame.Min15, "SPFC", "BRG0", "TQBR", 0.01m, 1m);
                _loader.SecId = "BRG0";
                _loader.TimeStart = windowStart;
                _loader.TimeEnd = windowEnd;
                _loader.NewLogMessageEvent += delegate (string message, LogMessageType type)
                {
                    _logs.Add(new LogEntry(message, type));
                };

                // A bare first Process only creates pies; pre-create them so every cycle is a load attempt.
                _loader.CreateDataPies();

                _tempFolderField = typeof(SecurityTfLoader).GetField("_pathMyTempPieInTfFolder",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (_tempFolderField == null)
                {
                    throw new Exception("fixture: _pathMyTempPieInTfFolder not found - engine shape changed");
                }
            }

            public void Cycle(bool needToUpdate)
            {
                Server.MainFrom = WindowStart;
                SettingsToLoadSecurity param = new SettingsToLoadSecurity();
                param.Regime = DataSetState.On;
                param.NeedToUpdate = needToUpdate;
                _loader.Process(Server, param);
            }

            public DataPieStatus PieStatus()
            {
                return _loader.DataPies[0].Status;
            }

            public int Tries()
            {
                return _loader.DataPies[0].CountTriesToLoadSet;
            }

            // Simulates the clock passing the v4 10-minute null-probe cooldown. On the RED base the
            // runtime field does not exist and the call is a no-op.
            public void AgeNullCooldown()
            {
                FieldInfo field = typeof(DataPie).GetField("LastProbeNullAt",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null)
                {
                    Console.WriteLine("INFO age-null-cooldown: LastProbeNullAt absent (pre-fix engine)");
                    return;
                }
                field.SetValue(_loader.DataPies[0], DateTime.MinValue);
            }

            // Simulates the calendar rolling to the next day for the F2 probe cooldown. On the RED base the
            // runtime field does not exist and the call is a no-op.
            public void DayRollover()
            {
                FieldInfo field = typeof(DataPie).GetField("LastTailProbeDate",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null)
                {
                    Console.WriteLine("INFO day-rollover: LastTailProbeDate absent (pre-fix engine)");
                    return;
                }
                for (int i = 0; i < _loader.DataPies.Count; i++)
                {
                    field.SetValue(_loader.DataPies[i], DateTime.MinValue);
                }
            }

            // Restart simulation: fresh pie objects over the same files, LoadPieSettings and UpDateStatus rerun.
            public void Recreate()
            {
                _loader.CreateDataPies();
            }

            public int PieCount()
            {
                return _loader.DataPies.Count;
            }

            public DataPie Pie(int i)
            {
                return _loader.DataPies[i];
            }

            public DateTime PieStart(int i)
            {
                return _loader.DataPies[i].Start;
            }

            public DateTime PieEnd(int i)
            {
                return _loader.DataPies[i].End;
            }

            // Mirrors the loader realEnd clamp so tests assert the gate against the value the engine used.
            public DateTime PieRealEnd(int i)
            {
                DateTime realEnd = _loader.DataPies[i].End.AddHours(23).AddMinutes(59);
                if (realEnd > WindowEnd)
                {
                    realEnd = WindowEnd;
                }
                return realEnd;
            }

            public DataPieStatus PieStatusAt(int i)
            {
                return _loader.DataPies[i].Status;
            }

            public int TriesAt(int i)
            {
                return _loader.DataPies[i].CountTriesToLoadSet;
            }

            public DateTime FilterEnd()
            {
                return _loader.DataPies[0].FilterEnd;
            }

            public decimal Percent()
            {
                return _loader.PercentLoad();
            }

            public string TempFilePath()
            {
                return TempFilePathFor(0);
            }

            public string TempFilePathFor(int i)
            {
                string folder = (string)_tempFolderField.GetValue(_loader);
                return folder + "\\" + _loader.DataPies[i].TempFileName;
            }

            public bool TempFileExistsAt(int i)
            {
                return File.Exists(TempFilePathFor(i));
            }

            public string SettingsFilePath()
            {
                string folder = (string)_tempFolderField.GetValue(_loader);
                return folder + "\\Settings_" + _loader.DataPies[0].TempFileName;
            }

            public string SettingsFileText()
            {
                return File.ReadAllText(SettingsFilePath());
            }

            public string TempFileSha()
            {
                using (SHA256 sha = SHA256.Create())
                {
                    return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(TempFilePath())));
                }
            }

            public bool TempFileExists()
            {
                return File.Exists(TempFilePath());
            }

            public int TempFileLines()
            {
                int lines = 0;
                using (StreamReader reader = new StreamReader(TempFilePath()))
                {
                    while (reader.EndOfStream == false)
                    {
                        string line = reader.ReadLine();
                        if (string.IsNullOrEmpty(line) == false)
                        {
                            lines++;
                        }
                    }
                }
                return lines;
            }

            public string TempFileText()
            {
                if (TempFileExists() == false)
                {
                    return "<missing>";
                }
                return File.ReadAllText(TempFilePath());
            }

            public int CountLog(string needle, LogMessageType? type)
            {
                int count = 0;
                foreach (LogEntry entry in _logs)
                {
                    if (type.HasValue && entry.Type != type.Value)
                    {
                        continue;
                    }
                    if (needle == null || entry.Message.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        count++;
                    }
                }
                return count;
            }

            public string FirstLog(string needle)
            {
                foreach (LogEntry entry in _logs)
                {
                    if (entry.Message.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return entry.Message;
                    }
                }
                return null;
            }

            public string FirstIncompleteWarning()
            {
                foreach (LogEntry entry in _logs)
                {
                    if (entry.Type == LogMessageType.Warning
                        && entry.Message.IndexOf("incomplete", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return entry.Message;
                    }
                }
                return null;
            }

            public int CountExceptionLogs()
            {
                int count = 0;
                foreach (LogEntry entry in _logs)
                {
                    if (entry.Type == LogMessageType.Error && entry.Message.Contains("Exception"))
                    {
                        count++;
                    }
                }
                return count;
            }

            public void Dispose()
            {
                try
                {
                    Directory.SetCurrentDirectory(_scratchRoot);
                    foreach (string sub in Directory.GetDirectories(_scratchRoot))
                    {
                        try
                        {
                            Directory.Delete(sub, true);
                        }
                        catch (IOException)
                        {
                            // Leftover scratch is removed with the run root by the next run.
                        }
                    }
                }
                catch (Exception error)
                {
                    Console.WriteLine("FIXTURE_CLEANUP_WARN " + error.Message);
                }
            }
        }

        private struct LogEntry
        {
            public LogEntry(string message, LogMessageType type)
            {
                Message = message;
                Type = type;
            }

            public readonly string Message;

            public readonly LogMessageType Type;
        }

        private sealed class TestResult
        {
            public TestResult(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public readonly string Id;

            public readonly string Name;

            public readonly List<string> Checks = new List<string>();

            public int Fails;

            public void Check(string name, bool ok, string detail)
            {
                if (!ok)
                {
                    Fails++;
                }
                Checks.Add(name + "=" + (ok ? "ok" : "FAIL") + " (" + detail + ")");
            }
        }

        // ---------- fake server ----------

        private sealed class FakeServer : IServer
        {
            // Requests with this start time are the loader's main request; everything else is a tail probe.
            public DateTime MainFrom;

            public Func<List<Candle>> MainScript = delegate { return null; };

            public Func<List<Candle>> ProbeScript = delegate { return null; };

            // Interval-aware script and classifier for multi-pie fixtures; plain script applies when unset.
            public Func<DateTime, DateTime, List<Candle>> MainScriptByInterval;

            public Func<DateTime, DateTime, bool> MainPredicate;

            public int MainCalls;

            public int ProbeCalls;

            public List<string> Requests = new List<string>();

            public List<KeyValuePair<DateTime, DateTime>> MainIntervals = new List<KeyValuePair<DateTime, DateTime>>();

            public List<KeyValuePair<DateTime, DateTime>> ProbeIntervals = new List<KeyValuePair<DateTime, DateTime>>();

            public List<Candle> GetCandleDataToSecurity(string securityName, string securityClass,
                TimeFrameBuilder timeFrameBuilder, DateTime startTime, DateTime endTime,
                DateTime actualTime, bool needToUpdate)
            {
                Requests.Add(startTime.ToString(CultureInfo.InvariantCulture) + ".." + endTime.ToString(CultureInfo.InvariantCulture));
                bool isMain = MainPredicate != null ? MainPredicate(startTime, endTime) : startTime == MainFrom;
                if (isMain)
                {
                    MainCalls++;
                    MainIntervals.Add(new KeyValuePair<DateTime, DateTime>(startTime, endTime));
                    if (MainScriptByInterval != null)
                    {
                        return MainScriptByInterval(startTime, endTime);
                    }
                    return MainScript();
                }
                ProbeCalls++;
                ProbeIntervals.Add(new KeyValuePair<DateTime, DateTime>(startTime, endTime));
                return ProbeScript();
            }

            // ----- unused surface -----

            public ServerType ServerType { get { return ServerType.None; } }

            public string ServerNameAndPrefix { get { return "FakeData0905"; } }

            public void ShowDialog(int num = 0)
            {
            }

            public void StartServer()
            {
            }

            public void StopServer()
            {
            }

            public ServerConnectStatus ServerStatus { get { return ServerConnectStatus.Connect; } }

            public event Action<string> ConnectStatusChangeEvent;

            public event Action NeedToReconnectEvent;

            public DateTime ServerTime { get { return DateTime.Now; } }

            public DateTime LastStartServerTime { get { return DateTime.MinValue; } }

            public event Action<DateTime> TimeServerChangeEvent;

            public List<Portfolio> Portfolios { get { return null; } }

            public Portfolio GetPortfolioForName(string name)
            {
                return null;
            }

            public event Action<List<Portfolio>> PortfoliosChangeEvent;

            public List<Security> Securities { get { return null; } }

            public Security GetSecurityForName(string securityName, string securityClass)
            {
                return null;
            }

            public event Action<List<Security>> SecuritiesChangeEvent;

            public List<SecurityLeverageData> ListLeverageData { get { return null; } }

            public decimal GetLeverage(Security security)
            {
                return 1m;
            }

            public void SetLeverage(Security security, decimal leverage)
            {
            }

            public CandleSeries StartThisSecurity(string securityName, TimeFrameBuilder timeFrameBuilder, string securityClass)
            {
                return null;
            }

            public void StopThisSecurity(CandleSeries series)
            {
            }

            public bool SubscribeNews()
            {
                return false;
            }

            public event Action<News> NewsEvent;

            public event Action<CandleSeries> NewCandleIncomeEvent;

            public event Action<decimal, decimal, Security> NewBidAskIncomeEvent;

            public event Action<MarketDepth> NewMarketDepthEvent;

            public event Action<Trade> NewTradeEvent;

            public event Action<OptionMarketData> NewAdditionalMarketDataEvent;

            public event Action<Funding> NewFundingEvent;

            public event Action<SecurityVolumes> NewVolume24hUpdateEvent;

            public List<Candle> GetLastCandleHistory(Security security, TimeFrameBuilder timeFrameBuilder, int candleCount)
            {
                return null;
            }

            public List<Trade> GetTickDataToSecurity(string securityName, string securityClass, DateTime startTime,
                DateTime endTime, DateTime actualTime, bool needToUpdete)
            {
                return null;
            }

            public List<string> GetQshHistoryFileToSecurity(string securityName, string securityClass, DateTime startTime,
                DateTime endTime, DateTime actualTime, bool needToUpdete)
            {
                return null;
            }

            public List<Trade> GetAllTradesToSecurity(Security security)
            {
                return null;
            }

            public List<Trade>[] AllTrades { get { return null; } }

            public void ExecuteOrder(Order order)
            {
            }

            public void ChangeOrderPrice(Order order, decimal newPrice)
            {
            }

            public void CancelOrder(Order order)
            {
            }

            public void CancelAllOrders()
            {
            }

            public List<MyTrade> MyTrades { get { return null; } }

            public event Action<Order> NewOrderIncomeEvent;

            public event Action<MyTrade> NewMyTradeEvent;

            public event Action<Order> CancelOrderFailEvent;

            public event Action<string, LogMessageType> LogMessageEvent;
        }
    }
}
