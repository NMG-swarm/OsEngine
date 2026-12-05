// bug-0923 (BUG-0923): OptimizerUi.Ui_Closing does not request OptimizerExecutor.Stop().
// Matrix corpus for the approved TZ (U1-U8 + S1 mechanical half + approver option U9).
// Never goes to PR. Canon: TestStands/bug-0927 (mode-gated expectations, exit protocol).
//
// Rows:
//   P0      premise: sources parse, method bodies extracted, ProccesIsWorked round-trip.
//   U1-SRC  Ui_Closing body contains exactly one "_master?.Stop();" after "_isClosed = true",
//           before "OptimizerMaster.Master = null", before the first " -=" unsubscribe,
//           before the first ".Dispose()" and before "Closing -= Ui_Closing".  RED on base.
//   U2-SRC  Stop sits after the dialog-decline gate ("e.Cancel = true" precedes it):
//           a declined close must not stop the run.  RED on base.
//   U3-SRC  Stop sits after the IsProgrammaticClose gate: programmatic shutdown stops too.  RED on base.
//   U5-SRC  OptimizerExecutor.Start resets _needToStop before creating the prime thread
//           (static half of the flag-reset claim).  PASS both modes.
//   U7-SRC  _master_TestReadyEvent guards on _isClosed between the Dispatcher marshal and
//           the _testEndEventLocker lock.  RED on base.
//   U1      replica of the fixed Ui_Closing order with a call recorder: confirmed close stops
//           exactly once and before the first unsubscribe and the first Dispose; e.Cancel false.
//   U2      replica: declined close - no stop, e.Cancel true, _isClosed false, subscriptions alive.
//   U3      replica: IsProgrammaticClose - no dialog, stop called.
//   U4      replica: decline then confirm - two dialogs, stop exactly once.
//   U5      real OptimizerExecutor (GetUninitializedObject master): stop at idle is a no-op run-wise,
//           repeat stop is idempotent (flag only, one log echo per call), IsRunning stays false.
//   U6      replica of the phase loop with fake draining servers: stop between combos drains
//           active servers, EndOfFazeFiltration runs once for the interrupted phase, exactly one
//           TestReadyEvent with partial reports, IsRunning false, zero bot starts after the flag.
//   U7      guard model: the stop checkpoint DOES raise TestReadyEvent with partial reports;
//           the UI handler drops it via the _isClosed guard and creates no report window.
//           The control pass without the guard shows the dialog once, so the guard - not an
//           absent event - is what silences the stop.  Approver requirement, review-20261205-006.
//   U8      real AsyncBotFactory: workers spin while ProccesIsWorked is true and exit within
//           their poll cycle after ProccesIsWorked=false; no bots created meanwhile.
//   U9      approver option: re-close after a partial cleanup failure - stop already happened
//           before the failure, cleanup retries on the next confirmed close and completes,
//           the repeat stop is safe (flag-only, cross-ref U5).
//
// Mode semantics: red = base without the fix, defect-encoder rows must FAIL;
// green = fixed branch, every row must PASS. Exit 0 only when actual equals expected
// for every row.  Exit 1 on any mismatch, exit 3 on harness error (P0 included).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using OsEngine.OsOptimizer;
using OsEngine.OsOptimizer.OptimizerEntity;

namespace Bug0923UiClosingUnits
{
    internal static class Program
    {
        private static string _mode = "red";
        private static string _repo = "";
        private static bool _harnessError;

        private static int Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (i == 0) { _mode = args[i].ToLowerInvariant(); }
                else if (args[i] == "--repo" && i + 1 < args.Length) { _repo = args[i + 1]; i++; }
            }
            if (_mode != "red" && _mode != "green")
            {
                Console.Error.WriteLine("usage: Bug0923UiClosingUnits.exe red|green --repo <worktree-root>");
                return 3;
            }
            // CWD pinned to the app dir so lazy loaders (OsLocalization) see a stable place.
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                _harnessError = true;
                Console.Error.WriteLine("[FATAL] " + (e.ExceptionObject as Exception)?.ToString());
            };
            RegisterTaskGuard();

            try
            {
                return RunMatrix();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[HARNESS-ERROR] " + ex);
                return 3;
            }
            finally
            {
                // factory workers are foreground threads: releasing the flag lets them exit
                try { OsEngine.MainWindow.ProccesIsWorked = false; } catch { }
            }
        }

        private static void RegisterTaskGuard()
        {
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                _harnessError = true;
                Console.Error.WriteLine("[UNOBSERVED] " + e.Exception);
            };
        }

        // ---- matrix framework -------------------------------------------------

        private sealed class Row
        {
            public string Id;
            public string Desc;
            public bool ExpectedPass;
            public bool Actual;
            public string Detail = "";
            public bool Ran;
        }

        private static readonly List<Row> Rows = new List<Row>();

        // Defect encoders: expected to FAIL in red mode, PASS in green mode.
        private static readonly HashSet<string> DefectEncoders = new HashSet<string>
        {
            "U1-SRC", "U2-SRC", "U3-SRC", "U7-SRC"
        };

        private static void Run(string id, string desc, Func<string> check)
        {
            Row row = new Row { Id = id, Desc = desc, ExpectedPass = _mode == "green" || !DefectEncoders.Contains(id) };
            Rows.Add(row);
            try
            {
                row.Detail = check() ?? "";
                row.Actual = true;
            }
            catch (AssertFail ex)
            {
                row.Detail = ex.Message;
                row.Actual = false;
            }
            catch (Exception ex)
            {
                row.Detail = "[ROW-ERROR] " + ex.GetType().Name + ": " + ex.Message;
                row.Actual = false;
            }
            row.Ran = true;
            Console.WriteLine("ROW " + row.Id + " actual=" + (row.Actual ? "PASS" : "FAIL") +
                " expected=" + (row.ExpectedPass ? "PASS" : "FAIL") + " detail=" + OneLine(row.Detail));
        }

        private sealed class AssertFail : Exception
        {
            public AssertFail(string message) : base(message) { }
        }

        private static void True(bool condition, string failDetail)
        {
            if (!condition) { throw new AssertFail(failDetail); }
        }

        private static void Eq<T>(T actual, T expected, string what)
        {
            if (!Equals(actual, expected))
            {
                throw new AssertFail(what + ": expected " + expected + ", got " + actual);
            }
        }

        private static string OneLine(string s)
        {
            if (string.IsNullOrEmpty(s)) { return "-"; }
            return Regex.Replace(s, "\\s+", " ").Trim();
        }

        private static int RunMatrix()
        {
            Console.WriteLine("== bug-0923 Ui_Closing stop units | mode=" + _mode + " | repo=" + _repo + " ==");

            string uiPath = Path.Combine(_repo, "project", "OsEngine", "OsOptimizer", "OptimizerUi.xaml.cs");
            string execPath = Path.Combine(_repo, "project", "OsEngine", "OsOptimizer", "OptimizerExecutor.cs");

            string uiClosing = null;
            string uiTestReady = null;
            string execStart = null;

            Run("P0", "premise: sources parse, bodies extracted, ProccesIsWorked round-trip", () =>
            {
                True(File.Exists(uiPath), "OptimizerUi source missing: " + uiPath);
                True(File.Exists(execPath), "OptimizerExecutor source missing: " + execPath);
                uiClosing = ExtractMethod(File.ReadAllText(uiPath), "private void Ui_Closing(");
                uiTestReady = ExtractMethod(File.ReadAllText(uiPath), "private void _master_TestReadyEvent(");
                execStart = ExtractMethod(File.ReadAllText(execPath), "public bool Start(List<bool> parametersOn");
                OsEngine.MainWindow.ProccesIsWorked = false;
                True(!OsEngine.MainWindow.ProccesIsWorked, "ProccesIsWorked false not observed");
                OsEngine.MainWindow.ProccesIsWorked = true;
                True(OsEngine.MainWindow.ProccesIsWorked, "ProccesIsWorked true not observed");
                return "bodies: Ui_Closing=" + uiClosing.Length + "B, TestReady=" + uiTestReady.Length + "B, Start=" + execStart.Length + "B";
            });
            if (!Rows[Rows.Count - 1].Actual)
            {
                Console.Error.WriteLine("P0 failed - harness cannot trust the matrix");
                return 3;
            }

            // ---- source gates (defect encoders) ----

            Run("U1-SRC", "Ui_Closing contains one _master?.Stop(); placed after _isClosed=true, before Master=null, first -=, first Dispose, Closing-=", () =>
            {
                int count = CountOf(uiClosing, "_master?.Stop(");
                if (count == 0 && CountOf(uiClosing, "_master.Stop(") == 1)
                {
                    throw new AssertFail("Stop is called but as _master.Stop(); - the approved form is _master?.Stop();");
                }
                Eq(count, 1, "Stop call count in Ui_Closing");
                True(uiClosing.Contains("_master?.Stop();"), "Stop must be written as the bare statement _master?.Stop();");
                int stop = Idx(uiClosing, "_master?.Stop(");
                int closed = Idx(uiClosing, "_isClosed = true");
                int masterNull = Idx(uiClosing, "OptimizerMaster.Master = null");
                int firstUnsub = Idx(uiClosing, " -=");
                int firstDispose = Idx(uiClosing, ".Dispose()");
                int closingUnsub = Idx(uiClosing, "Closing -= Ui_Closing");
                True(closed >= 0, "_isClosed = true missing");
                True(masterNull >= 0, "OptimizerMaster.Master = null missing");
                True(firstUnsub >= 0, "first unsubscribe missing");
                True(firstDispose >= 0, "first Dispose missing");
                True(closingUnsub >= 0, "Closing -= Ui_Closing missing");
                True(stop > closed, "Stop must follow _isClosed = true (stop before the flag can re-enter via TestReadyEvent)");
                True(stop < masterNull, "Stop must precede OptimizerMaster.Master = null");
                True(stop < firstUnsub, "Stop must precede the first unsubscribe");
                True(stop < firstDispose, "Stop must precede the first Dispose");
                True(stop < closingUnsub, "Stop must precede Closing -= Ui_Closing");
                return "stop@" + stop + " closed@" + closed + " masterNull@" + masterNull +
                    " firstUnsub@" + firstUnsub + " firstDispose@" + firstDispose + " closingUnsub@" + closingUnsub;
            });

            Run("U2-SRC", "Stop placed after the dialog-decline gate (declined close must not stop)", () =>
            {
                int stop = Idx(uiClosing, "_master?.Stop(");
                True(stop >= 0, "no _master?.Stop(); call in Ui_Closing");
                int cancel = Idx(uiClosing, "e.Cancel = true");
                int accept = Idx(uiClosing, "UserAcceptAction");
                True(cancel >= 0, "dialog decline path (e.Cancel = true) missing");
                True(accept >= 0, "UserAcceptAction check missing");
                True(cancel < stop, "Stop must sit after the decline early-return (e.Cancel = true)");
                True(accept < stop, "Stop must sit after the UserAcceptAction gate");
                return "cancel@" + cancel + " accept@" + accept + " stop@" + stop;
            });

            Run("U3-SRC", "Stop placed after the IsProgrammaticClose gate (programmatic close stops too)", () =>
            {
                int stop = Idx(uiClosing, "_master?.Stop(");
                True(stop >= 0, "no _master?.Stop(); call in Ui_Closing");
                int prog = Idx(uiClosing, "IsProgrammaticClose");
                True(prog >= 0, "IsProgrammaticClose gate missing");
                True(prog < stop, "Stop must sit after the IsProgrammaticClose dialog-skip gate");
                return "gate@" + prog + " stop@" + stop;
            });

            Run("U5-SRC", "OptimizerExecutor.Start resets _needToStop before spawning the prime thread", () =>
            {
                int reset = Idx(execStart, "_needToStop = false");
                int spawn = Idx(execStart, "new Thread(PrimeThreadWorkerPlace)");
                True(reset >= 0, "flag reset missing in Start");
                True(spawn >= 0, "prime thread spawn missing in Start");
                True(reset < spawn, "flag reset must precede the thread spawn");
                return "reset@" + reset + " spawn@" + spawn;
            });

            Run("U7-SRC", "_master_TestReadyEvent guards _isClosed between the Dispatcher marshal and the lock", () =>
            {
                int guard = Idx(uiTestReady, "if (_isClosed)");
                True(guard >= 0, "no if (_isClosed) guard in _master_TestReadyEvent (race: stop completes during teardown)");
                int marshal = Idx(uiTestReady, "Dispatcher.CheckAccess()");
                int locker = Idx(uiTestReady, "lock (_testEndEventLocker");
                True(marshal >= 0, "Dispatcher marshal missing");
                True(locker >= 0, "_testEndEventLocker lock missing");
                True(marshal < guard, "guard must run after the UI-thread marshal (each call re-enters the guard)");
                True(guard < locker, "guard must run before the lock body (before RepaintResults/ShowResultDialog)");
                return "marshal@" + marshal + " guard@" + guard + " lock@" + locker;
            });

            // ---- behavior replicas (semantics lock-in, PASS both modes) ----

            Run("U1", "replica: confirmed close stops exactly once, before unsubs/Dispose; e.Cancel false", () =>
            {
                ClosingModel m = new ClosingModel();
                m.Close(false, true, null);
                Eq(m.StopCalls, 1, "Stop calls");
                True(!m.LastCancel, "e.Cancel must stay false on confirmed close");
                True(m.IsClosedFlag, "_isClosed must be set");
                List<string> r = m.Recorder;
                int stop = r.IndexOf("stop");
                True(stop >= 0, "stop not recorded");
                True(r.IndexOf("isClosed_set") < stop, "isClosed must precede stop");
                True(r.IndexOf("master_null") > stop, "Master=null must follow stop");
                True(r.IndexOf("unsubscribe") > stop, "first unsubscribe must follow stop");
                True(r.IndexOf("chart_dispose") > stop, "chart Dispose must follow stop");
                True(r.IndexOf("grid_dispose") > stop, "grid Dispose must follow stop");
                True(r.IndexOf("closing_unsubscribed") > stop, "Closing -= must follow stop");
                Eq(r.IndexOf("stop", stop + 1), -1, "Stop must be recorded exactly once");
                return "order=" + string.Join(">", r);
            });

            Run("U2", "replica: declined close - no stop, e.Cancel=true, _isClosed=false, subscriptions alive", () =>
            {
                ClosingModel m = new ClosingModel();
                m.Close(false, false, null);
                Eq(m.StopCalls, 0, "Stop calls on decline");
                True(m.LastCancel, "e.Cancel must be true on decline");
                True(!m.IsClosedFlag, "_isClosed must stay false on decline");
                True(m.ClosingStillSubscribed, "Closing subscription must survive decline");
                Eq(m.Recorder.Count, 1, "only the dialog must be recorded on decline");
                Eq(m.Recorder[0], "dialog_shown", "decline path record");
                return "recorder=" + string.Join(">", m.Recorder);
            });

            Run("U3", "replica: IsProgrammaticClose - dialog skipped, stop called", () =>
            {
                ClosingModel m = new ClosingModel();
                m.Close(true, false, null);
                Eq(m.StopCalls, 1, "Stop calls on programmatic close");
                True(!m.Recorder.Contains("dialog_shown"), "dialog must be skipped on programmatic close");
                True(!m.LastCancel, "e.Cancel must stay false");
                return "order=" + string.Join(">", m.Recorder);
            });

            Run("U4", "replica: decline then confirm - two dialogs, Stop exactly once overall", () =>
            {
                ClosingModel m = new ClosingModel();
                m.Close(false, false, null);
                True(m.ClosingStillSubscribed, "subscription must survive decline (Closing -= is the last cleanup step)");
                m.Close(false, true, null);
                Eq(m.StopCalls, 1, "total Stop calls");
                Eq(CountOfRaw(m.Recorder, "dialog_shown"), 2, "dialogs shown");
                True(!m.ClosingStillSubscribed, "confirmed close must unsubscribe Closing");
                return "stops=" + m.StopCalls + " dialogs=2";
            });

            Run("U9", "replica (approver option): re-close after partial cleanup failure - stop already done, cleanup retried and completes", () =>
            {
                ClosingModel m = new ClosingModel();
                m.Close(false, true, "chart_dispose");
                Eq(m.StopCalls, 1, "Stop before the injected cleanup failure must have run");
                True(m.ClosingStillSubscribed, "throw before Closing -= must keep the subscription (next close still works)");
                Eq(m.ErrorLogs, 1, "Ui_Closing catch must log the cleanup failure");
                True(!m.Recorder.Contains("grid_dispose"), "grid disposal must not have been reached in the failed pass");
                True(!m.Recorder.Contains("closing_unsubscribed"), "Closing -= must not have been reached in the failed pass");
                m.Close(false, true, null);
                Eq(m.StopCalls, 2, "re-close repeats the flag-only Stop (idempotent, cross-ref U5)");
                True(m.Recorder.Contains("closing_unsubscribed"), "second confirmed close must complete cleanup");
                True(m.Recorder.Contains("grid_dispose"), "cleanup retry must reach the grid disposal after the fixed chart step");
                return "stops=" + m.StopCalls + " errorLogs=1 cleanupCompleted=true";
            });

            Run("U5", "real OptimizerExecutor: idle Stop is run-wise no-op and idempotent (flag only, echo per call)", () =>
            {
                OsEngine.MainWindow.ProccesIsWorked = true;
                OptimizerMaster master = (OptimizerMaster)FormatterServices.GetUninitializedObject(typeof(OptimizerMaster));
                OptimizerExecutor executor = new OptimizerExecutor(master);
                FieldInfo needField = typeof(OptimizerExecutor).GetField("_needToStop", BindingFlags.NonPublic | BindingFlags.Instance);
                True(needField != null, "_needToStop field not found");
                int echoes = 0;
                executor.LogMessageEvent += (msg, type) => { Interlocked.Increment(ref echoes); };
                True(!executor.IsRunning, "IsRunning must be false before any Start");
                executor.Stop();
                True((bool)needField.GetValue(executor), "Stop must set _needToStop");
                Eq(echoes, 1, "Stop logs exactly one service line per call");
                True(!executor.IsRunning, "Stop must not start anything on an idle executor");
                executor.Stop();
                True((bool)needField.GetValue(executor), "repeat Stop keeps the flag set (idempotent)");
                Eq(echoes, 2, "repeat Stop keeps the one-line-per-call echo (no escalation)");
                True(!executor.IsRunning, "repeat Stop must not start anything");
                return "idle stop: flag set once, echoes=2, IsRunning false throughout";
            });

            Run("U6", "phase-loop replica: mid-phase stop drains servers, one TestReadyEvent with partial reports, no starts after flag", () =>
            {
                PhaseLoop loop = new PhaseLoop(3, 2);
                loop.Start();
                True(loop.WaitBotsStarted(1, 5000), "run did not start any bot within 5s");
                loop.RequestStop();
                True(loop.WaitFinished(10000), "prime thread did not finish within 10s after stop");
                Eq(loop.TestReadyFires, 1, "TestReadyEvent must fire exactly once on stop");
                True(loop.PartialReportsOnReady, "the single event must carry partial reports (checkpoint :127)");
                True(loop.ReportsAtReady < loop.TotalPhases, "reports must be partial, not a completed run");
                Eq(loop.BotsStartedAfterStop, 0, "no bot may start after the stop flag");
                Eq(loop.FiltrationRuns, 1, "EndOfFazeFiltration runs once for the interrupted phase (current stop-button flow)");
                True(!loop.IsRunning, "IsRunning must be false after the stop checkpoint");
                return "fires=1 partial=true botsAfterStop=0 filtration=1";
            });

            Run("U7", "guard model: stop raises TestReadyEvent with partial reports; _isClosed guard drops it, no report window", () =>
            {
                List<OptimizerFazeReport> partial = new List<OptimizerFazeReport> { new OptimizerFazeReport() };
                HandlerModel guarded = new HandlerModel(true);
                guarded.Handle(partial, true);
                Eq(guarded.Entries, 1, "the event must genuinely arrive (approver: not an absent event)");
                Eq(guarded.Dialogs, 0, "guarded handler must not open the report dialog after close");
                True(!guarded.TestIsEnd, "guarded handler must not mutate closed-UI state");

                HandlerModel unguarded = new HandlerModel(false);
                unguarded.Handle(partial, true);
                Eq(unguarded.Dialogs, 1, "control without the guard must show the dialog once (proves the guard silences it)");
                return "arrived=1 guardedDialogs=0 controlDialogs=1";
            });

            Run("U8", "real AsyncBotFactory: workers live while ProccesIsWorked, exit within their poll cycle after the flag, no bots created", () =>
            {
                OsEngine.MainWindow.ProccesIsWorked = true;
                Thread.Sleep(300);
                int baseline = Process.GetCurrentProcess().Threads.Count;
                AsyncBotFactory factory = new AsyncBotFactory();
                Thread.Sleep(400);
                int spawned = Process.GetCurrentProcess().Threads.Count - baseline;
                True(spawned >= 8, "constructor must spawn the 10 worker threads (delta=" + spawned + ")");
                Thread.Sleep(250);
                True(Process.GetCurrentProcess().Threads.Count - baseline >= 8, "workers must stay alive while ProccesIsWorked is true");
                OsEngine.MainWindow.ProccesIsWorked = false;
                bool exited = WaitUntil(() => Process.GetCurrentProcess().Threads.Count - baseline <= 3, 5000);
                OsEngine.MainWindow.ProccesIsWorked = true;
                True(exited, "workers must exit within their 10ms poll cycle after ProccesIsWorked=false");
                Eq(factory._bots.Count, 0, "no bots may be created without an active batch (drain after stop starts no tests)");
                return "workers delta=" + spawned + ", exit-on-flag=true, bots=0";
            });

            // ---- verdict ----

            List<string> fails = new List<string>();
            List<string> mismatches = new List<string>();
            foreach (Row r in Rows)
            {
                if (!r.Actual) { fails.Add(r.Id); }
                if (r.Actual != r.ExpectedPass) { mismatches.Add(r.Id + "(actual=" + (r.Actual ? "PASS" : "FAIL") + " expected=" + (r.ExpectedPass ? "PASS" : "FAIL") + ")"); }
            }
            Console.WriteLine("FAILS: " + (fails.Count == 0 ? "none" : string.Join(",", fails)));
            Console.WriteLine("MISMATCHES: " + (mismatches.Count == 0 ? "none" : string.Join(" ", mismatches)));
            Console.WriteLine(_harnessError ? "HARNESS_ERROR=seen (async failures observed)" : "HARNESS_ERROR=none");
            if (_harnessError) { return 3; }
            Console.WriteLine(mismatches.Count == 0
                ? "MATRIX CONFIRMED for mode=" + _mode
                : "MATRIX MISMATCH for mode=" + _mode);
            return mismatches.Count == 0 ? 0 : 1;
        }

        // ---- source extraction -------------------------------------------------

        // Naive brace-matching on the fixed corpus files; line comments stripped first so
        // commented tokens cannot fake a gate.
        private static string ExtractMethod(string text, string signature)
        {
            int sig = text.IndexOf(signature, StringComparison.Ordinal);
            True(sig >= 0, "method not found: " + signature);
            int open = text.IndexOf('{', sig);
            True(open >= 0, "no body for: " + signature);
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '{') { depth++; }
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return StripComments(text.Substring(open, i - open + 1));
                    }
                }
            }
            throw new AssertFail("unbalanced braces in: " + signature);
        }

        private static string StripComments(string body)
        {
            string[] lines = body.Replace("\r\n", "\n").Split('\n');
            StringBuilder sb = new StringBuilder();
            foreach (string line in lines)
            {
                int c = line.IndexOf("//", StringComparison.Ordinal);
                sb.Append(c >= 0 ? line.Substring(0, c) : line).Append(' ');
            }
            return sb.ToString();
        }

        private static string Norm(string s)
        {
            return Regex.Replace(s, "\\s+", " ");
        }

        private static int Idx(string body, string token)
        {
            return Norm(body).IndexOf(token, StringComparison.Ordinal);
        }

        private static int CountOf(string body, string token)
        {
            string n = Norm(body);
            int count = 0;
            int at = n.IndexOf(token, StringComparison.Ordinal);
            while (at >= 0)
            {
                count++;
                at = n.IndexOf(token, at + token.Length, StringComparison.Ordinal);
            }
            return count;
        }

        private static bool WaitUntil(Func<bool> predicate, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (predicate()) { return true; }
                Thread.Sleep(50);
            }
            return predicate();
        }

        private static int CountOfRaw(List<string> list, string item)
        {
            int count = 0;
            foreach (string s in list) { if (s == item) { count++; } }
            return count;
        }

        // ---- Ui_Closing replica (1:1 order, injectable dialog/failure) ----------

        private sealed class ClosingModel
        {
            public List<string> Recorder = new List<string>();
            public int StopCalls;
            public int ErrorLogs;
            public bool LastCancel;
            public bool IsClosedFlag;
            public bool ClosingStillSubscribed = true;
            private bool _masterPresent = true;

            // Mirrors Ui_Closing with fix edit 1: dialog gate -> _isClosed = true -> Stop ->
            // Master=null -> unsubscribes -> chart/grid disposal -> Closing -= (last).
            public void Close(bool programmatic, bool userAccepts, string throwAtStep)
            {
                LastCancel = false;
                try
                {
                    if (!programmatic)
                    {
                        Recorder.Add("dialog_shown");
                        if (!userAccepts)
                        {
                            LastCancel = true;
                            return;
                        }
                    }

                    IsClosedFlag = true;
                    Recorder.Add("isClosed_set");

                    if (_masterPresent)
                    {
                        StopCalls++;
                        Recorder.Add("stop");
                    }

                    Recorder.Add("master_null");
                    Recorder.Add("unsubscribe");

                    Recorder.Add("chart_dispose");
                    if (throwAtStep == "chart_dispose")
                    {
                        throw new ObjectDisposedException("chart");
                    }

                    Recorder.Add("grid_dispose");

                    ClosingStillSubscribed = false;
                    Recorder.Add("closing_unsubscribed");
                }
                catch (Exception ex)
                {
                    ErrorLogs++;
                    Recorder.Add("log_error:" + ex.GetType().Name);
                }
            }
        }

        // ---- _master_TestReadyEvent handler model -------------------------------

        private sealed class HandlerModel
        {
            private readonly bool _guardPresent;
            private DateTime _last = DateTime.MinValue;
            private readonly object _locker = new object();
            public int Entries;
            public int Dialogs;
            public bool TestIsEnd;

            public HandlerModel(bool guardPresent) { _guardPresent = guardPresent; }

            // Mirrors the handler after the Dispatcher marshal: guard -> lock -> throttle ->
            // RepaintResults + ShowResultDialog (OptimizerReportUi).
            public void Handle(List<OptimizerFazeReport> reports, bool isClosed)
            {
                Entries++;
                if (_guardPresent && isClosed)
                {
                    return;
                }
                lock (_locker)
                {
                    if (_last.AddSeconds(3) > DateTime.Now)
                    {
                        return;
                    }
                    _last = DateTime.Now;
                    Dialogs++;
                    TestIsEnd = true;
                }
            }
        }

        // ---- PrimeThreadWorkerPlace replica (checkpoints :123/:626, drain, filtration) ----

        private sealed class PhaseLoop
        {
            private readonly int _phases;
            private readonly int _botsPerPhase;
            private readonly List<int> _servers = new List<int>();
            private volatile bool _needToStop;
            private volatile bool _running;
            private Thread _prime;
            public int TestReadyFires;
            public int BotsStartedAfterStop;
            public int FiltrationRuns;
            public int ReportsAtReady;
            public bool PartialReportsOnReady;
            public int TotalPhases => _phases;
            public bool IsRunning => _running;

            public PhaseLoop(int phases, int botsPerPhase)
            {
                _phases = phases;
                _botsPerPhase = botsPerPhase;
            }

            public void Start()
            {
                _running = true;
                _prime = new Thread(Prime) { Name = "U6ReplicaPrime", IsBackground = true };
                _prime.Start();
            }

            public void RequestStop() { _needToStop = true; }

            public bool WaitBotsStarted(int atLeast, int timeoutMs)
            {
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < deadline)
                {
                    lock (_servers) { if (BotsStartedTotal() >= atLeast) { return true; } }
                    Thread.Sleep(10);
                }
                return false;
            }

            private int _startedTotal;

            private int BotsStartedTotal()
            {
                return _startedTotal;
            }

            public bool WaitFinished(int timeoutMs)
            {
                Thread p = _prime;
                return p != null && p.Join(timeoutMs);
            }

            private void Prime()
            {
                List<OptimizerFazeReport> reports = new List<OptimizerFazeReport>();
                try
                {
                    for (int i = 0; i < _phases; i++)
                    {
                        if (_needToStop)
                        {
                            // inter-phase checkpoint (:123-129): one TestReadyEvent with partial reports
                            _running = false;
                            Interlocked.Increment(ref TestReadyFires);
                            ReportsAtReady = reports.Count;
                            PartialReportsOnReady = reports.Count < _phases;
                            return;
                        }
                        reports.Add(new OptimizerFazeReport());
                        RunPhase();
                        // interrupted phase still gets exactly one EndOfFazeFiltration (:142)
                        Interlocked.Increment(ref FiltrationRuns);
                    }
                    _running = false;
                    Interlocked.Increment(ref TestReadyFires);
                    ReportsAtReady = reports.Count;
                    PartialReportsOnReady = reports.Count < _phases;
                }
                catch (Exception)
                {
                    _running = false;
                    Interlocked.Increment(ref TestReadyFires);
                    ReportsAtReady = reports.Count;
                    PartialReportsOnReady = reports.Count < _phases;
                }
            }

            private void RunPhase()
            {
                for (int b = 0; b < _botsPerPhase; b++)
                {
                    while (true)
                    {
                        lock (_servers) { if (_servers.Count < 1) { break; } }
                        Thread.Sleep(1);
                    }
                    if (_needToStop)
                    {
                        // intra-phase checkpoint (:626-640): drain active servers, then return
                        while (true)
                        {
                            Thread.Sleep(1);
                            lock (_servers) { if (_servers.Count == 0) { break; } }
                        }
                        return;
                    }
                    StartBot();
                }
                while (true)
                {
                    Thread.Sleep(1);
                    lock (_servers) { if (_servers.Count == 0) { break; } }
                }
            }

            private void StartBot()
            {
                _startedTotal++;
                if (_needToStop) { Interlocked.Increment(ref BotsStartedAfterStop); }
                int id;
                lock (_servers)
                {
                    id = _servers.Count;
                    _servers.Add(id);
                }
                Thread ender = new Thread(() =>
                {
                    Thread.Sleep(20);
                    lock (_servers) { _servers.Remove(id); }
                })
                { IsBackground = true };
                ender.Start();
            }
        }
    }
}
