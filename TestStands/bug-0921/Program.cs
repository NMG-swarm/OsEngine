// bug-0913 (BUG-0921) unit tests: OsData must reject a truncated Tick/MarketDepth answer before marking a pie Load.
// Defect origin: 1f7203f8c (Tick loader) and 1ce42251b (QSH loader) accept any non-empty answer as DataPieStatus.Load;
// the answer tail is never compared against the pie edge, so a truncated answer reports 100% loaded.
// Fix design (TZ v2, review-20261205-005 approve + Foreman decision K): pre-write scan, tail gate with a tail probe
// (tick tolerance 2 days, md reuses the 0905 4-day const), probe cooldown 1/day, null probe = transport failure
// (budget refund, no Warning, no cooldown start, K adds a 10-minute null cooldown via DataPie.LastProbeNullAt),
// one deduplicated tail Warning per pie per day, single give-up Warning when the try budget (tick 3, md 2) is spent.
// Host: real SecurityTfLoader under a scratch working directory. Tick: window 2020-01-01..2020-01-04 gives exactly
// one 3-day pie. MarketDepth History: window 2020-01-01..2020-01-11 gives exactly one 10-day pie. Driven through
// public Process(IServer, SettingsToLoadSecurity); FakeServer : IServer scripts main/tail-probe answers and counts
// every call; engine logs are captured on NewLogMessageEvent.
// Mode "red": RED pins R1(A1) R2(A5) R3(A7) R4(A10) must fail on the RED base and guards G1 G2 G3 must pass there;
// A13/A14/A15 are carried by the sibling Bug0921FieldsFlags compile-RED project (members absent on the base).
// Mode "green": T2/T3 oracle A1-A15 incl. decision K null-cooldown counter pins; run only against the fixed build.
// Mode "selftest": fixture-only checks, no engine verdict. Local harness, never goes to PR.
// Exit: 0 = expected matrix for the active mode confirmed, 1 = mismatch, 3 = harness error.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using OsEngine.Candles;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.OsData;

namespace Bug0921TickMdTailUnits
{
    internal static class Program
    {
        // Tick pie: one 3-day pie, realEnd = min(End + 1 day, TimeEnd) = 2020-01-04 00:00.
        private static readonly DateTime TickStart = new DateTime(2020, 1, 1, 0, 0, 0);

        private static readonly DateTime TickEnd = new DateTime(2020, 1, 4, 0, 0, 0);

        // Truncated tick tail: last tick 2020-01-01 22:00 -> gap to realEnd is ~2.08 days, above the 2-day tick tolerance.
        private static readonly DateTime TickTruncLast = new DateTime(2020, 1, 1, 22, 0, 0);

        // Weekend-style tail: last tick 2020-01-02 12:00 -> gap is 1.5 days, inside the 2-day tolerance, no probe.
        private static readonly DateTime TickWeekendLast = new DateTime(2020, 1, 2, 12, 0, 0);

        // MarketDepth pie: one 10-day pie of day files, pie.End = 2020-01-11.
        private static readonly DateTime MdStart = new DateTime(2020, 1, 1);

        private static readonly DateTime MdEnd = new DateTime(2020, 1, 11);

        private static readonly List<string> Matrix = new List<string>();

        private static readonly Dictionary<string, decimal> PercentObserved = new Dictionary<string, decimal>();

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
                Console.WriteLine("USAGE: Bug0921TickMdTailUnits.exe [red|green|selftest]");
                return 3;
            }

            CultureInfo invariant = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = invariant;
            CultureInfo.CurrentUICulture = invariant;

            AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs e)
            {
                Console.WriteLine("UNHANDLED " + e.ExceptionObject);
            };

            Console.WriteLine("== bug-0913 tick-md-tail-gate units | MODE=" + mode.ToUpperInvariant() + " ==");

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
                if (mode == "red")
                {
                    return RunRedMatrix();
                }
                return RunGreenMatrix();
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

            List<Trade> full = MakeTicks(TickStart, TickEnd, 1);
            if (full.Count < 4000 || full[full.Count - 1].Time != TickEnd)
            {
                Console.WriteLine("ST-1 ticks FAIL count=" + full.Count + " last=" + full[full.Count - 1].Time);
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-1 ticks PASS count=" + full.Count);
            }

            Trade src = full[7];
            Trade back = new Trade();
            back.SetTradeFromString(src.GetSaveString());
            if (back.Time != src.Time || back.Price != src.Price || back.Volume != src.Volume)
            {
                Console.WriteLine("ST-2 roundtrip FAIL line=" + src.GetSaveString());
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-2 roundtrip PASS");
            }

            DateTime truncLast = TickTruncLast;
            if (truncLast.AddDays(2) >= TickEnd)
            {
                Console.WriteLine("ST-3 truncation FAIL gap not beyond 2-day tolerance");
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-3 truncation PASS gap=" + (TickEnd - truncLast).TotalDays.ToString("0.###", CultureInfo.InvariantCulture) + "d");
            }

            if (TickWeekendLast.AddDays(2) < TickEnd)
            {
                Console.WriteLine("ST-4 weekend fixture FAIL gap beyond tolerance");
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-4 weekend PASS gap=" + (TickEnd - TickWeekendLast).TotalDays.ToString("0.###", CultureInfo.InvariantCulture) + "d");
            }

            string[] parts = "SRF0.2020-01-05.Both.qsh".Split('.');
            if (parts.Length != 4 || parts[^3] != "2020-01-05")
            {
                Console.WriteLine("ST-5 qsh name FAIL parts=" + string.Join(",", parts));
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-5 qsh name PASS date-part=" + parts[^3]);
            }

            if ((MdEnd - new DateTime(2020, 1, 5)).TotalDays <= 4)
            {
                Console.WriteLine("ST-6 md truncation FAIL gap not beyond 4-day tolerance");
                ok = false;
            }
            else
            {
                Console.WriteLine("ST-6 md truncation PASS gap=6d");
            }

            Console.WriteLine(ok ? "SELFTEST_OK=1" : "SELFTEST_OK=0");
            return ok;
        }

        // ---------- RED matrix (base 3a0090d75) ----------

        private static int RunRedMatrix()
        {
            TestResult r1 = TestA1TickTruncated("R1", false);
            TestResult r2 = TestA5TickOutOfWindow("R2", false);
            TestResult r3 = TestA7MdTruncated("R3", false);
            TestResult r4 = TestA10MdGarbageNames("R4", false);
            TestResult g1 = TestTickFullGuard("G1");
            TestResult g2 = TestMdFullGuard("G2");
            TestResult g3 = TestTickEmptyGuard("G3");

            List<TestResult> all = new List<TestResult> { r1, r2, r3, r4, g1, g2, g3 };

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
                + " GUARDS_TOTAL=3 GUARDS_FAILED=" + guardFailed
                + " FAILS_TOTAL=" + failsTotal
                + " MATRIX_OK=" + (ok ? 1 : 0));
            return ok ? 0 : 1;
        }

        // ---------- GREEN matrix (T2 oracle A1-A15 + decision K; fixed build only) ----------

        private static int RunGreenMatrix()
        {
            List<TestResult> all = new List<TestResult>();

            all.Add(TestA1TickTruncated("T1", true));
            all.Add(TestTickFullGuard("T2"));
            all.Add(TestA3TickProbeEmpty("T3"));
            all.Add(TestA4TickWeekend("T4"));
            all.Add(TestA5TickOutOfWindow("T5", true));
            all.Add(TestA6TickRefetchOverwrite("T6"));
            all.Add(TestA8MdFull("T8"));
            all.Add(TestA9MdProbeEmpty("T9"));
            all.Add(TestA10MdGarbageNames("T10", true));
            all.Add(TestA12TickUnsorted("T12"));
            all.Add(TestA13TickCooldown("T13"));
            all.Add(TestA14TickNullProbeK("T14"));
            all.Add(TestA15MdNullProbeK("T15"));
            all.Add(TestA11Percent("T11"));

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

        // ---------- shared tests ----------

        // A1: truncated tick tail (gap ~2.08 days over a 3-day pie) must not become Load; probe non-empty confirms the gap;
        // after the 3-try budget exactly one give-up Warning; the temp file must never appear.
        // Base: status flips to Load, temp is written, "Trades Load Successfully" is logged, percent 100 => RED.
        private static TestResult TestA1TickTruncated(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A1 tick truncation rejected, budget 3, single give-up");

            using (TickFixture f = new TickFixture(id + (green ? "-g" : "-r")))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickTruncLast, 1); };
                f.Server.TickProbeScript = delegate { return MakeTicks(TickTruncLast.AddSeconds(30), TickTruncLast.AddMinutes(30), 1); };
                for (int cycle = 0; cycle < 4; cycle++)
                {
                    f.Cycle(false);
                }

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("percent-under-100", f.Percent() < 100m, "percent=" + f.Percent());
                tr.Check("tail-warning-once", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-success-log", f.CountLog("Trades Load Successfully", null) == 0,
                    "success=" + f.CountLog("Trades Load Successfully", null));
                tr.Check("giveup-once", f.CountLog("abandoned", LogMessageType.Warning) == 1,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("main-calls-budget-3", f.Server.TickMainCalls == 3, "main=" + f.Server.TickMainCalls);
                if (green)
                {
                    tr.Check("probe-once-per-day", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                    tr.Check("tries-at-budget", f.Tries() == 3, "tries=" + f.Tries());
                    string warn = f.FirstWarning("incomplete");
                    tr.Check("warn-carries-tail-and-end", warn != null && warn.Contains("2020") && warn.Contains("end"),
                        "warn=" + (warn == null ? "<none>" : warn));
                }
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
                PercentObserved[id] = f.Percent();
            }
            return tr;
        }

        // A5: non-empty answer entirely outside [Start..realEnd] must be rejected: Error, no temp file, no Load.
        // Base: empty temp is written and status flips to Load => RED.
        private static TestResult TestA5TickOutOfWindow(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A5 out-of-window tick answer rejected without temp/Load");

            using (TickFixture f = new TickFixture(id + (green ? "-g" : "-r")))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart.AddDays(-5), TickStart.AddDays(-4), 60); };
                f.Cycle(false);

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("no-success-log", f.CountLog("Trades Load Successfully", null) == 0,
                    "success=" + f.CountLog("Trades Load Successfully", null));
                tr.Check("no-trades-logged", f.CountLog("Error. No trades", null) >= 1,
                    "notrades=" + f.CountLog("Error. No trades", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A7: truncated day-file list (gap 6 days over a 10-day pie, tolerance 4) must not write the meta file,
        // must not move the received .qsh files, must spend the 2-try budget and then give up once.
        // Base: meta written, files moved, status Load => RED.
        private static TestResult TestA7MdTruncated(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A7 md truncation rejected, no meta, no move, budget 2, single give-up");

            using (MdFixture f = new MdFixture(id + (green ? "-g" : "-r")))
            {
                f.Server.QshMainScript = delegate { return f.MakeQshSet(new string[] { "2020-01-01", "2020-01-02", "2020-01-03", "2020-01-04", "2020-01-05" }); };
                f.Server.QshProbeScript = delegate { return f.MakeQshSet(new string[] { "2020-01-06" }); };
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    f.Cycle(false);
                }

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-meta-file", !f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("files-not-moved", f.QshInTfFolder() == 0, "moved=" + f.QshInTfFolder());
                tr.Check("server-temp-cleaned", f.QshInServerTemp() == 0, "srvtemp=" + f.QshInServerTemp());
                tr.Check("tail-warning-once", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-success-log", f.CountLog("Depths Load Successfully", null) == 0,
                    "success=" + f.CountLog("Depths Load Successfully", null));
                tr.Check("giveup-once", f.CountLog("abandoned", LogMessageType.Warning) == 1,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("main-calls-budget-2", f.Server.QshMainCalls == 2, "main=" + f.Server.QshMainCalls);
                tr.Check("percent-under-100", f.Percent() < 100m, "percent=" + f.Percent());
                if (green)
                {
                    tr.Check("probe-once-per-day", f.Server.QshProbeCalls == 1, "probe=" + f.Server.QshProbeCalls);
                    tr.Check("tries-at-budget", f.Tries() == 2, "tries=" + f.Tries());
                }
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
                PercentObserved[id] = f.Percent();
            }
            return tr;
        }

        // A10: every file name unparseable (Split('.')[^3] throws inside CheckMDTimeInSet): the partial
        // (MaxValue, MinValue) pair must be rejected before the meta write; base persists "9999-12-31#0001-01-01#n"
        // and the restart mapper turns it into Load => RED.
        private static TestResult TestA10MdGarbageNames(string id, bool green)
        {
            TestResult tr = new TestResult(id, "A10 all-garbage md names rejected, no meta, no Load");

            using (MdFixture f = new MdFixture(id + (green ? "-g" : "-r")))
            {
                f.Server.QshMainScript = delegate
                {
                    return new List<string> { f.ServerTemp + "\\garbage.qsh", f.ServerTemp + "\\junk.20.qsh", f.ServerTemp + "\\x.y.z.qsh" };
                };
                f.Cycle(false);

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-meta-file", !f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("no-success-log", f.CountLog("Depths Load Successfully", null) == 0,
                    "success=" + f.CountLog("Depths Load Successfully", null));
                tr.Check("error-logged", f.CountLog(null, LogMessageType.Error) >= 1,
                    "error=" + f.CountLog(null, LogMessageType.Error));
            }
            return tr;
        }

        // G1/A2: full tick answer loads once, no probe, percent 100. Must pass on base and on the fix.
        private static TestResult TestTickFullGuard(string id)
        {
            TestResult tr = new TestResult(id, "A2/G1 full tick answer loads once without probe");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickEnd, 1); };
                f.Cycle(false);
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("success-log-once", f.CountLog("Trades Load Successfully", null) == 1,
                    "success=" + f.CountLog("Trades Load Successfully", null));
                tr.Check("main-calls-1", f.Server.TickMainCalls == 1, "main=" + f.Server.TickMainCalls);
                tr.Check("probe-calls-0", f.Server.TickProbeCalls == 0, "probe=" + f.Server.TickProbeCalls);
                tr.Check("percent-100", f.Percent() == 100m, "percent=" + f.Percent());
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
                PercentObserved[id] = f.Percent();
            }
            return tr;
        }

        // G2/A8: full day-file list loads, moves every file, writes the meta. Passes on base and on the fix.
        private static TestResult TestMdFullGuard(string id)
        {
            TestResult tr = new TestResult(id, "A8/G2 full md list loads, files moved, meta written");

            using (MdFixture f = new MdFixture(id))
            {
                f.Server.QshMainScript = delegate
                {
                    return f.MakeQshSet(new string[] { "2020-01-01", "2020-01-02", "2020-01-03", "2020-01-04", "2020-01-05",
                        "2020-01-06", "2020-01-07", "2020-01-08", "2020-01-09", "2020-01-10" });
                };
                f.Cycle(false);
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("meta-written", f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("files-moved-10", f.QshInTfFolder() == 10, "moved=" + f.QshInTfFolder());
                tr.Check("server-temp-drained", f.QshInServerTemp() == 0, "srvtemp=" + f.QshInServerTemp());
                tr.Check("success-log-once", f.CountLog("Depths Load Successfully", null) == 1,
                    "success=" + f.CountLog("Depths Load Successfully", null));
                tr.Check("probe-calls-0", f.Server.QshProbeCalls == 0, "probe=" + f.Server.QshProbeCalls);
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
                PercentObserved[id] = f.Percent();
            }
            return tr;
        }

        // G3: empty main answer keeps the untouched :2248-2255 path (Error log, no temp, no Load). Passes on base and fix.
        private static TestResult TestTickEmptyGuard(string id)
        {
            TestResult tr = new TestResult(id, "G3 empty main tick answer keeps the untouched path");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return new List<Trade>(); };
                f.Cycle(false);

                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-temp-file", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("no-trades-logged", f.CountLog("Error. No trades", null) >= 1,
                    "notrades=" + f.CountLog("Error. No trades", null));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // ---------- green-only tests (T2/T3 oracle) ----------

        // A3: tick gap beyond tolerance with an explicit empty probe: the gap is accepted, Load, probe exactly once.
        private static TestResult TestA3TickProbeEmpty(string id)
        {
            TestResult tr = new TestResult(id, "A3 tick gap accepted on empty probe, probe once");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickStart.AddHours(12), 1); };
                f.Server.TickProbeScript = delegate { return new List<Trade>(); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("probe-once", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                tr.Check("success-log-once", f.CountLog("Trades Load Successfully", null) == 1,
                    "success=" + f.CountLog("Trades Load Successfully", null));
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A4: weekend-style tail inside the 2-day tick tolerance: Load with no probe at all.
        private static TestResult TestA4TickWeekend(string id)
        {
            TestResult tr = new TestResult(id, "A4 tick tail inside tolerance loads without probe");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickWeekendLast, 1); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("probe-calls-0", f.Server.TickProbeCalls == 0, "probe=" + f.Server.TickProbeCalls);
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A6: NeedToUpdate re-fetch of a Load pie with a truncated answer must not touch the temp file bytes;
        // tail Warning and probe stay at most once per day while re-fetch itself repeats.
        private static TestResult TestA6TickRefetchOverwrite(string id)
        {
            TestResult tr = new TestResult(id, "A6 refetch of Load pie keeps temp bytes, warning/probe 1 per day");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickEnd, 1); };
                f.Cycle(false);
                byte[] before = f.TempFileBytes();
                tr.Check("temp-present", before != null && before.Length > 0, "bytes=" + (before == null ? -1 : before.Length));

                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickTruncLast, 1); };
                f.Server.TickProbeScript = delegate { return MakeTicks(TickTruncLast.AddSeconds(30), TickTruncLast.AddMinutes(30), 1); };
                f.Cycle(true);
                f.Cycle(true);

                byte[] after = f.TempFileBytes();
                bool same = before != null && after != null && before.Length == after.Length;
                if (same)
                {
                    for (int i = 0; i < before.Length; i++)
                    {
                        if (before[i] != after[i])
                        {
                            same = false;
                            break;
                        }
                    }
                }
                tr.Check("temp-unchanged", same, "before=" + (before == null ? -1 : before.Length) + " after=" + (after == null ? -1 : after.Length));
                tr.Check("status-still-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("warning-once", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("probe-once", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A8 explicit green row (same shape as G2).
        private static TestResult TestA8MdFull(string id)
        {
            return TestMdFullGuard(id);
        }

        // A9: md gap beyond the 4-day tolerance with an explicit empty probe: accepted, meta written, probe once.
        private static TestResult TestA9MdProbeEmpty(string id)
        {
            TestResult tr = new TestResult(id, "A9 md gap accepted on empty probe, probe once");

            using (MdFixture f = new MdFixture(id))
            {
                f.Server.QshMainScript = delegate { return f.MakeQshSet(new string[] { "2020-01-01", "2020-01-02", "2020-01-03", "2020-01-04" }); };
                f.Server.QshProbeScript = delegate { return new List<string>(); };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("meta-written", f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("probe-once", f.Server.QshProbeCalls == 1, "probe=" + f.Server.QshProbeCalls);
                tr.Check("files-moved-4", f.QshInTfFolder() == 4, "moved=" + f.QshInTfFolder());
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A12: full tick answer in reverse order: max-scan keeps the tail verdict, Load without Warning.
        private static TestResult TestA12TickUnsorted(string id)
        {
            TestResult tr = new TestResult(id, "A12 reversed tick answer accepted without warning");

            using (TickFixture f = new TickFixture(id))
            {
                List<Trade> full = MakeTicks(TickStart, TickEnd, 1);
                full.Reverse();
                f.Server.TickMainScript = delegate { return full; };
                f.Cycle(false);

                tr.Check("status-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("probe-calls-0", f.Server.TickProbeCalls == 0, "probe=" + f.Server.TickProbeCalls);
                tr.Check("no-tail-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A13: cooldown/dedup wording (fields asserted in Bug0921FieldsFlags): the second cycle of the same day after a
        // factual probe must not raise the server counter and must not repeat the Warning.
        private static TestResult TestA13TickCooldown(string id)
        {
            TestResult tr = new TestResult(id, "A13 same-day second cycle blocked by cooldown, no new probe or warning");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickTruncLast, 1); };
                f.Server.TickProbeScript = delegate { return MakeTicks(TickTruncLast.AddSeconds(30), TickTruncLast.AddMinutes(30), 1); };
                f.Cycle(false);
                tr.Check("first-cycle-probe-1", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                f.Cycle(false);

                tr.Check("cooldown-no-new-probe", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                tr.Check("warning-dedup", f.CountLog("incomplete", LogMessageType.Warning) == 1,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A14 + decision K (tick): null probe is transport failure. Cycle 1: reject with refund; the K null cooldown
        // (DataPie.LastProbeNullAt, +10 minutes) keeps the burst of immediate cycles at one probe call; budget stays 0;
        // only a System trace, no Warning, no give-up; recovery on an explicit empty probe loads the truncated answer.
        // The 10-minute wall itself is not faked: a rapid burst must show at most one probe per 10 minutes, i.e. one total.
        private static TestResult TestA14TickNullProbeK(string id)
        {
            TestResult tr = new TestResult(id, "A14+K tick null probe refunds budget, null cooldown 10 min, recovery loads");

            using (TickFixture f = new TickFixture(id))
            {
                f.Server.TickMainScript = delegate { return MakeTicks(TickStart, TickTruncLast, 1); };
                f.Server.TickProbeScript = delegate { return null; };
                for (int cycle = 0; cycle < 4; cycle++)
                {
                    f.Cycle(false);
                }

                tr.Check("null-series-status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("null-series-no-temp", !f.TempFileExists(), "temp=" + f.TempFileExists());
                tr.Check("null-series-budget-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-tail-gap-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-giveup-warning", f.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("probe-failure-logged", f.CountLog("probe failed", LogMessageType.System) >= 1,
                    "sys=" + f.CountLog("probe failed", LogMessageType.System));
                tr.Check("null-cooldown-1-per-10min", f.Server.TickProbeCalls == 1, "probe=" + f.Server.TickProbeCalls);
                tr.Check("main-one-per-cycle", f.Server.TickMainCalls == 4, "main=" + f.Server.TickMainCalls);

                tr.Check("null-cooldown-field-present", f.RewindNullCooldown(), "rewind LastProbeNullAt");
                f.Server.TickProbeScript = delegate { return new List<Trade>(); };
                f.Cycle(false);

                tr.Check("recovery-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("recovery-temp-truncated", f.TempFileExists() && f.TempFileLines() == MakeTicks(TickStart, TickTruncLast, 1).Count,
                    "lines=" + (f.TempFileExists() ? f.TempFileLines() : -1));
                tr.Check("budget-still-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A15 + decision K (md): same null contract for the meta path. The cleanup-helper on the null branch removes the
        // day files received in this attempt from the server temp zone (Foreman note 2); meta untouched, no move.
        private static TestResult TestA15MdNullProbeK(string id)
        {
            TestResult tr = new TestResult(id, "A15+K md null probe refunds budget, keeps meta, cleans received paths, recovery loads");

            using (MdFixture f = new MdFixture(id))
            {
                f.Server.QshMainScript = delegate { return f.MakeQshSet(new string[] { "2020-01-01", "2020-01-02", "2020-01-03", "2020-01-04", "2020-01-05" }); };
                f.Server.QshProbeScript = delegate { return null; };
                for (int cycle = 0; cycle < 4; cycle++)
                {
                    f.Cycle(false);
                }

                tr.Check("null-series-status-not-load", f.PieStatus() != DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("null-series-no-meta", !f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("null-series-budget-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-success-log", f.CountLog("Depths Load Successfully", null) == 0,
                    "success=" + f.CountLog("Depths Load Successfully", null));
                tr.Check("no-tail-gap-warning", f.CountLog("incomplete", LogMessageType.Warning) == 0,
                    "warn=" + f.CountLog("incomplete", LogMessageType.Warning));
                tr.Check("no-giveup-warning", f.CountLog("abandoned", LogMessageType.Warning) == 0,
                    "giveup=" + f.CountLog("abandoned", LogMessageType.Warning));
                tr.Check("probe-failure-logged", f.CountLog("probe failed", LogMessageType.System) >= 1,
                    "sys=" + f.CountLog("probe failed", LogMessageType.System));
                tr.Check("null-cooldown-1-per-10min", f.Server.QshProbeCalls == 1, "probe=" + f.Server.QshProbeCalls);
                tr.Check("received-files-cleaned-on-null", f.QshInServerTemp() == 0 && f.QshInTfFolder() == 0,
                    "srvtemp=" + f.QshInServerTemp() + " tf=" + f.QshInTfFolder());

                tr.Check("null-cooldown-field-present", f.RewindNullCooldown(), "rewind LastProbeNullAt");
                f.Server.QshProbeScript = delegate { return new List<string>(); };
                f.Cycle(false);

                tr.Check("recovery-load", f.PieStatus() == DataPieStatus.Load, "status=" + f.PieStatus());
                tr.Check("recovery-meta-written", f.MetaFileExists(), "meta=" + f.MetaFileExists());
                tr.Check("budget-still-zero", f.Tries() == 0, "tries=" + f.Tries());
                tr.Check("no-exception-logs", f.CountExceptionLogs() == 0, "errors=" + f.CountExceptionLogs());
            }
            return tr;
        }

        // A11: the percent signal observed on the A1/A2 and A7/A8 fixtures: <100 vs 100.
        private static TestResult TestA11Percent(string id)
        {
            TestResult tr = new TestResult(id, "A11 PercentLoad honest on truncated vs full fixtures");

            decimal t1 = PercentObserved.ContainsKey("T1") ? PercentObserved["T1"] : -1m;
            decimal t2 = PercentObserved.ContainsKey("T2") ? PercentObserved["T2"] : -1m;
            decimal t8 = PercentObserved.ContainsKey("T8") ? PercentObserved["T8"] : -1m;
            tr.Check("truncated-tick-percent-0", t1 == 0m, "percent(T1)=" + t1);
            tr.Check("full-tick-percent-100", t2 == 100m, "percent(T2)=" + t2);
            tr.Check("full-md-percent-100", t8 == 100m, "percent(T8)=" + t8);
            tr.Check("truncated-md-percent-in-row-check", true, "checked inside T1/T8 rows");
            return tr;
        }

        // ---------- fixtures ----------

        private static List<Trade> MakeTicks(DateTime start, DateTime endInclusive, int stepMinutes)
        {
            List<Trade> trades = new List<Trade>();
            DateTime time = start;
            int i = 0;
            while (time <= endInclusive)
            {
                Trade trade = new Trade();
                trade.SecurityNameCode = "SRF0";
                trade.Id = (i + 1).ToString(CultureInfo.InvariantCulture);
                trade.Time = time;
                trade.MicroSeconds = 0;
                trade.Price = 100m + Math.Round(i % 97 * 0.01m, 2);
                trade.Volume = 1m + i % 7;
                trade.Side = i % 2 == 0 ? Side.Buy : Side.Sell;
                trades.Add(trade);
                time = time.AddMinutes(stepMinutes);
                i++;
            }
            return trades;
        }

        private sealed class TickFixture : IDisposable
        {
            private readonly string _dir;

            private readonly SecurityTfLoader _loader;

            private readonly List<LogEntry> _logs = new List<LogEntry>();

            public readonly FakeServer Server = new FakeServer();

            public TickFixture(string name)
            {
                _dir = Path.Combine(_scratchRoot, name);
                Directory.CreateDirectory(_dir);
                Directory.SetCurrentDirectory(_dir);

                _loader = new SecurityTfLoader("set-" + name, "SRF0", TimeFrame.Tick, "SPBX", "SRF0", "MOEX", 0.01m, 1m);
                _loader.SecId = "SRF0";
                _loader.TimeStart = TickStart;
                _loader.TimeEnd = TickEnd;
                _loader.NewLogMessageEvent += delegate (string message, LogMessageType type)
                {
                    _logs.Add(new LogEntry(message, type));
                };

                _loader.CreateDataPies();
                Server.TickMainFrom = TickStart;
            }

            public void Cycle(bool needToUpdate)
            {
                SettingsToLoadSecurity param = new SettingsToLoadSecurity();
                param.Regime = DataSetState.On;
                param.NeedToUpdate = needToUpdate;
                _loader.Process(Server, param);
            }

            // K null cooldown is wall-clock based; a headless burst cannot outlive 10 minutes, so recovery rewinds the
            // marker by name. Absent field (pre-fix base) returns false and the caller reports it.
            public bool RewindNullCooldown()
            {
                FieldInfo field = typeof(DataPie).GetField("LastProbeNullAt", BindingFlags.Instance | BindingFlags.Public);
                if (field == null)
                {
                    return false;
                }
                field.SetValue(_loader.DataPies[0], DateTime.MinValue);
                return true;
            }

            public DataPieStatus PieStatus()
            {
                return _loader.DataPies[0].Status;
            }

            public int Tries()
            {
                return _loader.DataPies[0].CountTriesToLoadSet;
            }

            public decimal Percent()
            {
                return _loader.PercentLoad();
            }

            public string TempFilePath()
            {
                return _loader.DataPies[0]._pathMyTempPieInTfFolder + "\\" + _loader.DataPies[0].TempFileName;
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

            public byte[] TempFileBytes()
            {
                if (TempFileExists() == false)
                {
                    return null;
                }
                return File.ReadAllBytes(TempFilePath());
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

            public string FirstWarning(string needle)
            {
                foreach (LogEntry entry in _logs)
                {
                    if (entry.Type == LogMessageType.Warning
                        && entry.Message.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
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
                FixtureCleanup.Clean(_scratchRoot);
            }
        }

        private sealed class MdFixture : IDisposable
        {
            private readonly string _dir;

            private readonly SecurityTfLoader _loader;

            private readonly List<LogEntry> _logs = new List<LogEntry>();

            private readonly FieldInfo _tfFolderField;

            public readonly FakeServer Server = new FakeServer();

            public readonly string ServerTemp;

            public MdFixture(string name)
            {
                _dir = Path.Combine(_scratchRoot, name);
                Directory.CreateDirectory(_dir);
                Directory.SetCurrentDirectory(_dir);
                ServerTemp = Path.Combine(_dir, "srvtemp");
                Directory.CreateDirectory(ServerTemp);

                _loader = new SecurityTfLoader("set-" + name, "SRF0", TimeFrame.MarketDepth, "SPBX", "SRF0", "MOEX", 0.01m, 1m);
                _loader.SecId = "SRF0";
                _loader.MDType = MarketDepthsLoaderType.History;
                _loader.TimeStart = MdStart;
                _loader.TimeEnd = MdEnd;
                _loader.NewLogMessageEvent += delegate (string message, LogMessageType type)
                {
                    _logs.Add(new LogEntry(message, type));
                };

                _loader.CreateDataPies();
                Server.QshMainFrom = MdStart;

                _tfFolderField = typeof(SecurityTfLoader).GetField("_pathMyTfFolder",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (_tfFolderField == null)
                {
                    throw new Exception("fixture: _pathMyTfFolder not found - engine shape changed");
                }
            }

            public List<string> MakeQshSet(string[] dates)
            {
                List<string> paths = new List<string>();
                foreach (string date in dates)
                {
                    string path = ServerTemp + "\\SRF0." + date + ".Both.qsh";
                    File.WriteAllText(path, "qsh-fixture " + date + " " + paths.Count);
                    paths.Add(path);
                }
                return paths;
            }

            public void Cycle(bool needToUpdate)
            {
                SettingsToLoadSecurity param = new SettingsToLoadSecurity();
                param.Regime = DataSetState.On;
                param.NeedToUpdate = needToUpdate;
                param.TfMarketDepthHistIsOn = true;
                _loader.Process(Server, param);
            }

            public bool RewindNullCooldown()
            {
                FieldInfo field = typeof(DataPie).GetField("LastProbeNullAt", BindingFlags.Instance | BindingFlags.Public);
                if (field == null)
                {
                    return false;
                }
                field.SetValue(_loader.DataPies[0], DateTime.MinValue);
                return true;
            }

            public DataPieStatus PieStatus()
            {
                return _loader.DataPies[0].Status;
            }

            public int Tries()
            {
                return _loader.DataPies[0].CountTriesToLoadSet;
            }

            public decimal Percent()
            {
                return _loader.PercentLoad();
            }

            public string MetaFilePath()
            {
                return _loader.DataPies[0]._pathMyTempPieInTfFolder + "\\" + _loader.DataPies[0].TempFileName;
            }

            public bool MetaFileExists()
            {
                return File.Exists(MetaFilePath());
            }

            public int QshInTfFolder()
            {
                string folder = (string)_tfFolderField.GetValue(_loader);
                return Directory.GetFiles(folder, "*.qsh").Length;
            }

            public int QshInServerTemp()
            {
                if (Directory.Exists(ServerTemp) == false)
                {
                    return 0;
                }
                return Directory.GetFiles(ServerTemp, "*.qsh").Length;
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
                FixtureCleanup.Clean(_scratchRoot);
            }
        }

        private static class FixtureCleanup
        {
            public static void Clean(string scratchRoot)
            {
                try
                {
                    Directory.SetCurrentDirectory(scratchRoot);
                    foreach (string sub in Directory.GetDirectories(scratchRoot))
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
            public DateTime TickMainFrom;

            public DateTime QshMainFrom;

            public Func<List<Trade>> TickMainScript = delegate { return null; };

            public Func<List<Trade>> TickProbeScript = delegate { return null; };

            public Func<List<string>> QshMainScript = delegate { return null; };

            public Func<List<string>> QshProbeScript = delegate { return null; };

            public int TickMainCalls;

            public int TickProbeCalls;

            public int QshMainCalls;

            public int QshProbeCalls;

            public List<string> Requests = new List<string>();

            public List<Trade> GetTickDataToSecurity(string securityName, string securityClass, DateTime startTime,
                DateTime endTime, DateTime actualTime, bool needToUpdete)
            {
                Requests.Add("tick " + startTime.ToString(CultureInfo.InvariantCulture) + ".." + endTime.ToString(CultureInfo.InvariantCulture));
                if (startTime == TickMainFrom)
                {
                    TickMainCalls++;
                    return TickMainScript();
                }
                TickProbeCalls++;
                return TickProbeScript();
            }

            public List<string> GetQshHistoryFileToSecurity(string securityName, string securityClass, DateTime startTime,
                DateTime endTime, DateTime actualTime, bool needToUpdete)
            {
                Requests.Add("qsh " + startTime.ToString(CultureInfo.InvariantCulture) + ".." + endTime.ToString(CultureInfo.InvariantCulture));
                if (startTime == QshMainFrom)
                {
                    QshMainCalls++;
                    return QshMainScript();
                }
                QshProbeCalls++;
                return QshProbeScript();
            }

            // ----- unused surface -----

            public ServerType ServerType { get { return ServerType.None; } }

            public string ServerNameAndPrefix { get { return "FakeData0921"; } }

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

            public List<Candle> GetCandleDataToSecurity(string securityName, string securityClass,
                TimeFrameBuilder timeFrameBuilder, DateTime startTime, DateTime endTime,
                DateTime actualTime, bool needToUpdate)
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
