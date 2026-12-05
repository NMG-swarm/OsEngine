/*
 * Your rights to use code governed by this license http://o-s-a.net/doc/license_simple_engine.pdf
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

// bug-0906 RED/GREEN stand: headless-WPF host with a real Dispatcher around Log.SetNewErrorMessage.
// Exit 0 only when every check passes. On an unfixed base the beep seam does not exist and
// T1..T5 fail as member-absent RED; that is the honest expected matrix before the fix.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OsEngine;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.PrimeSettings;

namespace Bug0906Red
{
    internal static class Program
    {
        private const BindingFlags NPS = BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags NPI = BindingFlags.NonPublic | BindingFlags.Instance;

        private const string SeamFailMarker = "BEEPSEAM_FAIL_0906";

        private static Dispatcher _dispatcher;
        private static string _engineBin;
        private static string _logCsPath;
        private static string _shaPinFile;
        private static string _pinMode = "unfixed";
        private static int _uiFaults;
        private static readonly object _seenLock = new object();
        private static readonly List<string> _seenLogMessages = new List<string>();

        private enum SeamMode
        {
            Noop,
            Sleep,
            Sticky,
            ThrowOnceThenCount,
            StickyForever,
            ThrowAlways
        }

        private static SeamMode _seamMode;
        private static int _seamSleepMs;
        private static int _seamCalls;
        private static int _throwArmed;
        private static readonly ManualResetEventSlim StickyHold = new ManualResetEventSlim(true);
        private static string _mode = "all";
        private static string _childPhase = "idle";
        private static int _callsAtRelease;
        private static volatile bool _cascadeRelay;
        private static volatile bool _logChannelFails;
        private static int _relayCount;

        private sealed class TestFail : Exception
        {
            public TestFail(string message, bool redExpected)
                : base(message)
            {
                RedExpected = redExpected;
            }

            public bool RedExpected { get; }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length > 0) _mode = args[0];
            if (args.Length > 1 && (args[1] == "idle" || args[1] == "stuck")) _childPhase = args[1];
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--engine-bin") { _engineBin = args[i + 1]; i++; }
                else if (args[i] == "--log-cs") { _logCsPath = args[i + 1]; i++; }
                else if (args[i] == "--sha-pin") { _shaPinFile = args[i + 1]; i++; }
                else if (args[i] == "--pin-mode") { _pinMode = args[i + 1]; i++; }
            }

            if (string.IsNullOrEmpty(_engineBin) || !Directory.Exists(_engineBin))
            {
                Console.WriteLine("FATAL|--engine-bin <dir> with built OsEngine.dll is required");
                return 2;
            }

            string runDir = Path.Combine(AppContext.BaseDirectory, "run");
            Directory.CreateDirectory(Path.Combine(runDir, "Engine"));
            Directory.SetCurrentDirectory(runDir);

            AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                string candidate = Path.Combine(_engineBin, name.Name + ".dll");
                return File.Exists(candidate) ? ctx.LoadFromAssemblyPath(candidate) : null;
            };

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Interlocked.Increment(ref _uiFaults);
                Console.WriteLine("UNHANDLED|" + e.ExceptionObject);
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Interlocked.Increment(ref _uiFaults);
                Console.WriteLine("UNOBSERVED|" + e.Exception);
                e.SetObserved();
            };

            Application app = new Application();
            app.DispatcherUnhandledException += (s, e) =>
            {
                Interlocked.Increment(ref _uiFaults);
                Console.WriteLine("UI_FAULT|" + e.Exception);
                e.Handled = true;
            };

            _dispatcher = Dispatcher.CurrentDispatcher;

            Thread watchdog = new Thread(WatchdogLoop) { IsBackground = true };
            watchdog.Start();

            Thread driver = new Thread(RunAll) { IsBackground = false, Name = "test-driver" };
            driver.Start();

            Dispatcher.Run();
            return 1;
        }

        private static void RunAll()
        {
            if (_mode == "child-s6" || _mode == "child-s7" || _mode == "child-s7x")
            {
                RunChild();
                return;
            }

            List<(string Id, string Status, string Reason)> rows = new List<(string, string, string)>();
            int exit = 0;
            try
            {
                _dispatcher.Invoke(Bootstrap);

                Add(rows, ref exit, "P0-characterization", TestCharacterizationPin);
                Add(rows, ref exit, "P1-sticky-cas", TestStickyCasPin);
                Add(rows, ref exit, "T3", TestT3GateOff);
                Add(rows, ref exit, "T1", TestT1UiAlive);
                Add(rows, ref exit, "T2", TestT2StuckPumpCoalesce);
                Add(rows, ref exit, "T6", TestT6ExactlyOneAfterRelease);
                Add(rows, ref exit, "T4", TestT4StormCoalesce);
                Add(rows, ref exit, "T5", TestT5PumpSurvivesSeamThrow);
                Add(rows, ref exit, "T7", TestT7OffAfterOnSequence);
                Add(rows, ref exit, "S6-idle", () => TestS6("idle"));
                Add(rows, ref exit, "S6-stuck", () => TestS6("stuck"));
                Add(rows, ref exit, "S7-cascade", TestS7Cascade);
                Add(rows, ref exit, "S7-double-fail", TestS7DoubleFailure);
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS_ABORT|" + error);
                exit = 2;
            }

            Console.WriteLine();
            Console.WriteLine("=== bug-0906 MATRIX (base=fixed 6b093a888, pin-mode=" + _pinMode + ") ===");
            int pass = 0;
            int fail = 0;
            foreach ((string id, string status, string reason) in rows)
            {
                if (status == "PASS") pass++; else fail++;
                Console.WriteLine($"{id,-24} {status,-4}  {reason}");
            }
            Console.WriteLine($"TOTAL pass={pass} fail={fail}");
            Console.WriteLine($"EXIT={exit}");
            Console.Out.Flush();
            Environment.Exit(exit);
        }

        private static void ChildFail(string reason)
        {
            Console.WriteLine("CHILD_RESULT|FAIL|" + reason);
            Console.Out.Flush();
            Environment.Exit(3);
        }

        private static void RunChild()
        {
            try
            {
                _dispatcher.Invoke(Bootstrap);

                if (_mode == "child-s6")
                {
                    InstallSeam();
                    PrimeSettingsMaster.ErrorLogBeepIsActive = true;
                    SetSeam(_childPhase == "stuck" ? SeamMode.StickyForever : SeamMode.Noop);
                    FireErrors(1);
                    int waited = 0;
                    while (SeamCalls < 1 && waited < 3000)
                    {
                        Thread.Sleep(50);
                        waited += 50;
                    }

                    if (SeamCalls < 1)
                    {
                        ChildFail("seam never entered, pump not alive");
                    }

                    Console.WriteLine("PUMP_ALIVE|calls=" + SeamCalls + "|phase=" + _childPhase);
                    if (_childPhase == "idle")
                    {
                        Thread.Sleep(300);
                        PingUi(1500);
                    }

                    Console.WriteLine("EXIT_INTENT|0");
                    Console.Out.Flush();
                    Environment.Exit(0);
                }

                if (_mode == "child-s7")
                {
                    _cascadeRelay = true;
                    InstallSeam();
                    PrimeSettingsMaster.ErrorLogBeepIsActive = true;
                    SetSeam(SeamMode.ThrowAlways);
                    FireErrors(3);
                    int lastCalls = -1;
                    int stableMs = 0;
                    Stopwatch total = Stopwatch.StartNew();
                    while (total.ElapsedMilliseconds < 25000)
                    {
                        Thread.Sleep(500);
                        int now = SeamCalls;
                        if (now == lastCalls)
                        {
                            stableMs += 500;
                            if (stableMs >= 1500)
                            {
                                break;
                            }
                        }
                        else
                        {
                            stableMs = 0;
                            lastCalls = now;
                        }
                    }

                    int calls = SeamCalls;
                    int rowsCount = (int)_dispatcher.Invoke(() => ErrorGrid().Rows.Count);
                    PingUi(1500);
                    object shutdown = RequireMember("_errorLogShutDown").GetValue(null);
                    int silentBase = SeamCalls;
                    FireErrors(50);
                    Thread.Sleep(1000);
                    int silentDelta = SeamCalls - silentBase;

                    if (calls < 2)
                    {
                        ChildFail($"cascade cycles not proven: seam calls={calls}");
                    }

                    if (!(bool)shutdown)
                    {
                        ChildFail("_errorLogShutDown did not fire during cascade");
                    }

                    if (rowsCount > 501)
                    {
                        ChildFail($"grid rows {rowsCount} exceed shutdown cap 501");
                    }

                    if (silentDelta != 0)
                    {
                        ChildFail($"beep after shutdown: seam calls +{silentDelta}, expected silence");
                    }

                    Console.WriteLine($"S7_RESULT|PASS|calls={calls}|rows={rowsCount}|cascade_ms={total.ElapsedMilliseconds}|relay={Volatile.Read(ref _relayCount)}|post_shutdown_delta={silentDelta}");
                    Console.Out.Flush();
                    Environment.Exit(0);
                }

                if (_mode == "child-s7x")
                {
                    _logChannelFails = true;
                    InstallSeam();
                    PrimeSettingsMaster.ErrorLogBeepIsActive = true;
                    SetSeam(SeamMode.ThrowAlways);
                    Console.WriteLine("S7X_SEAM|armed|log-channel=poisoned");
                    Console.Out.Flush();
                    FireErrors(1);
                    Thread.Sleep(15000);
                    Console.WriteLine("S7X_RESULT|FAIL|no fail-fast: pump unhandled did not kill the process");
                    Console.Out.Flush();
                    Environment.Exit(3);
                }

                ChildFail("unknown child mode " + _mode);
            }
            catch (Exception error)
            {
                Console.WriteLine("CHILD_ABORT|" + error);
                Console.Out.Flush();
                Environment.Exit(2);
            }
        }

        private static void Add(List<(string, string, string)> rows, ref int exit, string id, Func<string> test)
        {
            string reason;
            string status;
            try
            {
                reason = test();
                status = "PASS";
            }
            catch (TestFail fail)
            {
                status = "FAIL";
                reason = (fail.RedExpected ? "RED(member-absent): " : "behavior: ") + fail.Message;
                exit = 1;
            }
            catch (Exception error)
            {
                status = "FAIL";
                reason = "harness-error: " + error.GetType().Name + ": " + error.Message;
                exit = 1;
            }
            rows.Add((id, status, reason));
            Console.WriteLine($"RESULT|{id}|{status}|{reason}");
        }

        // ---- bootstrap: real UI thread, injected host points, synthetic error grid ----

        private static void Bootstrap()
        {
            PinCheck();

            Type mainWindowType = typeof(MainWindow);
            object fakeWindow = RuntimeHelpers.GetUninitializedObject(mainWindowType);
            FieldInfo dispatcherField = typeof(DispatcherObject).GetField("_dispatcher", NPI);
            if (dispatcherField == null)
            {
                throw new InvalidOperationException("DispatcherObject._dispatcher not found in this WPF build");
            }

            dispatcherField.SetValue(fakeWindow, _dispatcher);
            mainWindowType.GetField("_window", NPS).SetValue(null, fakeWindow);
            MainWindow.ProccesIsWorked = true;

            // Stand replicates the three-column error grid: the original CreateErrorLogGreed and the
            // shutdown banner both use 3 cells (Log.cs:1198-1213, banner Log.cs:1285-1292).
            System.Windows.Forms.DataGridView grid = new System.Windows.Forms.DataGridView();
            grid.AllowUserToAddRows = false;
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn());
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn());
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn());
            typeof(Log).GetField("_gridErrorLog", NPS).SetValue(null, grid);

            ServerMaster.LogMessageEvent += (message, type) =>
            {
                if (_logChannelFails)
                {
                    throw new InvalidOperationException("stand log channel failure (simulated subscriber death)");
                }

                lock (_seenLock)
                {
                    _seenLogMessages.Add(message);
                }

                if (_cascadeRelay)
                {
                    // Replica of the ProcessMessage Error branch: file queue and ring stay offline in the stand.
                    Interlocked.Increment(ref _relayCount);
                    LogMessage relayed = new LogMessage
                    {
                        Message = message,
                        Time = DateTime.Now,
                        Type = type
                    };
                    SetErrorMessageMethod.Invoke(null, new object[] { relayed });
                }
            };

            // MessageBox auto-show is F2 territory; kept off here so the beep path is isolated and no window can appear.
            // _isLoad freezes PrimeSettings defaults: the settings file must not flip the gate mid-run.
            typeof(PrimeSettingsMaster).GetField("_errorLogMessageBoxIsActive", NPS).SetValue(null, false);
            typeof(PrimeSettingsMaster).GetField("_isLoad", NPS).SetValue(null, true);
            Console.WriteLine("BOOTSTRAP|ok|thread=" + Thread.CurrentThread.ManagedThreadId +
                " sta=" + Thread.CurrentThread.GetApartmentState());
        }

        private static void PinCheck()
        {
            if (string.IsNullOrEmpty(_shaPinFile) || !File.Exists(_shaPinFile))
            {
                Console.WriteLine("SHAPIN|missing|run halted: provide --sha-pin file (redpin)");
                throw new InvalidOperationException("sha pin file missing");
            }

            string location = typeof(Log).Assembly.Location;
            string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(location))).ToLowerInvariant();
            string expected = File.ReadAllText(_shaPinFile).Trim().Split(new[] { ' ' }, 2)[0].ToLowerInvariant();
            Console.WriteLine($"SHAPIN|{actual}|loaded");
            if (actual != expected)
            {
                throw new InvalidOperationException($"loaded OsEngine.dll {actual} != redpin {expected} (dll substitution)");
            }
        }

        // ---- reflection handles for the pump protocol members (present only on fixed base) ----

        private static FieldInfo SeamField
        {
            get { return typeof(Log).GetField("BeepAction", NPS); }
        }

        private static FieldInfo LogField(string name)
        {
            return typeof(Log).GetField(name, NPS);
        }

        private static MethodInfo SetErrorMessageMethod
        {
            get { return typeof(Log).GetMethod("SetNewErrorMessage", NPS); }
        }

        private static FieldInfo RequireMember(string name)
        {
            FieldInfo field = LogField(name);
            if (field == null)
            {
                throw new TestFail($"{name} absent on this base", true);
            }

            return field;
        }

        private static int ReadInt(FieldInfo field)
        {
            return Convert.ToInt32(field.GetValue(null));
        }

        // ---- seam install ----

        private static void InstallSeam()
        {
            RequireMember("BeepAction");
            SeamField.SetValue(null, (Action)SeamBody);
        }

        private static void SeamBody()
        {
            Interlocked.Increment(ref _seamCalls);
            switch (_seamMode)
            {
                case SeamMode.Sleep:
                    Thread.Sleep(_seamSleepMs);
                    break;
                case SeamMode.Sticky:
                    StickyHold.Wait(30000);
                    break;
                case SeamMode.StickyForever:
                    Thread.Sleep(Timeout.InfiniteTimeSpan);
                    break;
                case SeamMode.ThrowAlways:
                    throw new InvalidOperationException(SeamFailMarker + "-always");
                case SeamMode.ThrowOnceThenCount:
                    if (Interlocked.Exchange(ref _throwArmed, 0) == 1)
                    {
                        throw new InvalidOperationException(SeamFailMarker);
                    }

                    Thread.Sleep(10);
                    break;
            }
        }

        private static void SetSeam(SeamMode mode, int sleepMs = 0, bool resetCounter = true)
        {
            _seamMode = mode;
            _seamSleepMs = sleepMs;
            if (resetCounter)
            {
                Volatile.Write(ref _seamCalls, 0);
            }
        }

        private static int SeamCalls
        {
            get { return Volatile.Read(ref _seamCalls); }
        }

        // ---- UI helpers ----

        private static void FireErrors(int count)
        {
            MethodInfo set = SetErrorMessageMethod;
            for (int i = 0; i < count; i++)
            {
                LogMessage message = new LogMessage
                {
                    Message = "synthetic error " + i.ToString(CultureInfo.InvariantCulture),
                    Time = DateTime.Now,
                    Type = LogMessageType.Error
                };
                set.Invoke(null, new object[] { message });
            }
        }

        private static void PrimeUi()
        {
            _dispatcher.Invoke(() => Log.ClearErrorLog());
            InstallSeam();
            SetSeam(SeamMode.Noop);
            FireErrors(1);
            Drain(2000);
            Interlocked.Exchange(ref _uiFaults, 0);
        }

        private static void Drain(int budgetMs)
        {
            FieldInfo pending = LogField("_errorUiPending");
            if (pending == null)
            {
                Thread.Sleep(200);
                return;
            }

            int waited = 0;
            while (ReadInt(pending) != 0 && waited < budgetMs)
            {
                Thread.Sleep(25);
                waited += 25;
            }

            Thread.Sleep(100);
        }

        private static void PingUi(int budgetMs)
        {
            DispatcherOperation op = _dispatcher.InvokeAsync(() => 42);
            if (!op.Task.Wait(budgetMs))
            {
                throw new TestFail($"UI dispatcher did not answer within {budgetMs} ms", false);
            }

            if (Volatile.Read(ref _uiFaults) != 0)
            {
                throw new TestFail($"UI dispatcher faulted {Volatile.Read(ref _uiFaults)} time(s)", false);
            }
        }

        private static int Threads()
        {
            Process current = Process.GetCurrentProcess();
            current.Refresh();
            return current.Threads.Count;
        }

        // ---- tests ----

        private static string TestCharacterizationPin()
        {
            bool sourceHas = SourcePinHasBeep();
            (bool IlHas, string Detail) il = IlPinHasBeep();
            bool has = sourceHas && il.IlHas;
            bool expected = _pinMode == "unfixed";
            Console.WriteLine($"PIN|source={sourceHas}|il={il.IlHas}|{il.Detail}|expected_present={expected}");
            if (sourceHas != il.IlHas)
            {
                throw new TestFail("source and IL pin channels disagree", false);
            }

            if (has != expected)
            {
                throw new TestFail(
                    _pinMode == "unfixed"
                        ? "synchronous beep call not found on master base; pin form invalid"
                        : "SystemSounds.Beep.Play still on the UI path; inverted gate failed",
                    false);
            }

            return has
                ? "risk present: SystemSounds.Beep.Play in SetNewErrorMessage body (source+IL), unfixed base"
                : "inverted gate pass: no SystemSounds.Beep.Play on the UI path";
        }

        private static bool SourcePinHasBeep()
        {
            if (string.IsNullOrEmpty(_logCsPath) || !File.Exists(_logCsPath))
            {
                throw new TestFail("--log-cs path to Log.cs is required for the source pin", false);
            }

            string text = File.ReadAllText(_logCsPath);
            int start = text.IndexOf("private static void SetNewErrorMessage(LogMessage", StringComparison.Ordinal);
            if (start < 0)
            {
                throw new TestFail("SetNewErrorMessage definition not found in Log.cs", false);
            }

            int open = text.IndexOf('{', start);
            int depth = 0;
            int end = -1;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    depth++;
                }
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = i;
                        break;
                    }
                }
            }

            if (end < 0)
            {
                throw new TestFail("method body brace scan failed", false);
            }

            string body = text.Substring(start, end - start + 1);
            string[] lines = body.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int comment = lines[i].IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0)
                {
                    lines[i] = lines[i].Substring(0, comment);
                }
            }

            return string.Join("\n", lines).Contains("SystemSounds.Beep.Play");
        }

        private static (bool, string) IlPinHasBeep()
        {
            MethodBody body = SetErrorMessageMethod.GetMethodBody();
            byte[] il = body.GetILAsByteArray();
            Module module = SetErrorMessageMethod.Module;
            for (int i = 0; i + 5 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F)
                {
                    continue;
                }

                int token = BitConverter.ToInt32(il, i + 1);
                MethodBase called;
                try
                {
                    called = module.ResolveMethod(token);
                }
                catch (Exception)
                {
                    continue;
                }

                string owner = called.DeclaringType == null ? "" : called.DeclaringType.FullName;
                if (owner == "System.Media.SystemSounds" || owner == "System.Media.SystemSound")
                {
                    return (true, $"0x{token:X8} -> {owner}::{called.Name}");
                }
            }

            return (false, "no System.Media call token in SetNewErrorMessage IL");
        }

        private static string TestT1UiAlive()
        {
            RequireMember("BeepAction");
            RequireMember("_pumpStarted");
            PrimeUi();
            FireErrors(1);
            Thread.Sleep(300);
            int threadsBefore = Threads();
            SetSeam(SeamMode.Sleep, 200);
            int callsBefore = SeamCalls;

            Stopwatch watch = Stopwatch.StartNew();
            FireErrors(1000);
            watch.Stop();
            PingUi(1500);
            Drain(5000);
            int threadsAfter = Threads();

            if (watch.ElapsedMilliseconds > 30000)
            {
                throw new TestFail($"storm of 1000 errors took {watch.ElapsedMilliseconds} ms", false);
            }

            if (threadsAfter - threadsBefore > 1)
            {
                throw new TestFail($"threads grew by {threadsAfter - threadsBefore}; the pump must be one persistent thread", false);
            }

            if (SeamCalls <= callsBefore)
            {
                throw new TestFail("beep request never reached the pump seam", false);
            }

            int stormCalls = SeamCalls;
            SetSeam(SeamMode.Noop);

            return $"storm 1000 in {watch.ElapsedMilliseconds} ms, UI ping ok, threads +{threadsAfter - threadsBefore}, seam calls {stormCalls - callsBefore}";
        }

        private static string TestT2StuckPumpCoalesce()
        {
            RequireMember("BeepAction");
            RequireMember("_beepPending");
            PrimeUi();
            StickyHold.Reset();
            SetSeam(SeamMode.Sticky);
            try
            {
                FireErrors(1);
                int threadsBefore = Threads();
                for (int i = 0; i < 20 && SeamCalls < 1; i++)
                {
                    Thread.Sleep(100);
                }

                if (SeamCalls < 1)
                {
                    throw new TestFail("stuck fake seam was never entered", false);
                }

                Thread.Sleep(300);
                int threadsAtStuck = Threads();
                FireErrors(500);
                Thread.Sleep(1000);
                PingUi(1500);
                int callsNow = SeamCalls;
                int pending = ReadInt(RequireMember("_beepPending"));
                if (callsNow > 1)
                {
                    throw new TestFail($"seam entered {callsNow} times while stuck; coalesce broken", false);
                }

                if (pending > 1)
                {
                    throw new TestFail($"_beepPending={pending} while stuck; must coalesce to <= 1", false);
                }

                if (Threads() - threadsAtStuck > 0)
                {
                    throw new TestFail($"new threads appeared while pump stuck ({threadsAtStuck} -> {Threads()})", false);
                }

                if (Threads() - threadsBefore > 1)
                {
                    throw new TestFail($"more than one pump thread over the test", false);
                }

                return "stuck seam: UI alive, seam calls<=1, pending<=1, no extra pump thread";
            }
            finally
            {
                _callsAtRelease = SeamCalls;
                StickyHold.Set();
                SetSeam(SeamMode.Noop, resetCounter: false);
            }
        }

        private static string TestT3GateOff()
        {
            RequireMember("BeepAction");
            RequireMember("_pumpStarted");
            PrimeSettingsMaster.ErrorLogBeepIsActive = false;
            PrimeUi();
            SetSeam(SeamMode.Noop);
            try
            {
                FireErrors(50);
                PingUi(1500);
                Drain(2000);
                if (SeamCalls != 0)
                {
                    throw new TestFail($"seam called {SeamCalls} times with beep gate off", false);
                }

                int started = ReadInt(RequireMember("_pumpStarted"));
                if (started != 0)
                {
                    throw new TestFail("_pumpStarted!=0: pump thread was created with beep gate off", false);
                }

                return "gate off: seam never called, no pump thread created (runs first: _pumpStarted is sticky per process)";
            }
            finally
            {
                PrimeSettingsMaster.ErrorLogBeepIsActive = true;
            }
        }

        private static string TestT4StormCoalesce()
        {
            RequireMember("BeepAction");
            PrimeUi();
            SetSeam(SeamMode.Sleep, 100);
            Stopwatch watch = Stopwatch.StartNew();
            FireErrors(10000);
            watch.Stop();
            PingUi(2000);
            Drain(6000);
            int calls = SeamCalls;
            SetSeam(SeamMode.Noop);

            if (watch.ElapsedMilliseconds > 45000)
            {
                throw new TestFail($"storm of 10000 took {watch.ElapsedMilliseconds} ms", false);
            }

            if (calls < 1)
            {
                throw new TestFail("no beep played during storm", false);
            }

            // UI path caps at the 500-row shutdown line, so at most ~501 requests can reach the beep site.
            if (calls > 250)
            {
                throw new TestFail($"seam called {calls} times during storm; coalesce expected <= 250 of ~501 reachable", false);
            }

            return $"storm 10000 in {watch.ElapsedMilliseconds} ms, UI alive, seam calls {calls} (coalesced)";
        }

        private static string TestT5PumpSurvivesSeamThrow()
        {
            RequireMember("BeepAction");
            PrimeUi();
            _throwArmed = 1;
            SetSeam(SeamMode.ThrowOnceThenCount);
            lock (_seenLock)
            {
                _seenLogMessages.Clear();
            }

            int before = SeamCalls;
            FireErrors(1);
            bool logged = false;
            int waited = 0;
            while (waited < 3000 && !logged)
            {
                lock (_seenLock)
                {
                    foreach (string seen in _seenLogMessages)
                    {
                        if (seen.Contains(SeamFailMarker))
                        {
                            logged = true;
                            break;
                        }
                    }
                }

                Thread.Sleep(50);
                waited += 50;
            }

            if (!logged)
            {
                throw new TestFail("seam exception was not reported to the log channel", false);
            }

            int afterThrow = SeamCalls;
            FireErrors(1);
            waited = 0;
            while (waited < 3000 && SeamCalls < afterThrow + 1)
            {
                Thread.Sleep(50);
                waited += 50;
            }

            if (SeamCalls < afterThrow + 1)
            {
                throw new TestFail("pump loop did not play the next beep after the throwing seam", false);
            }

            SetSeam(SeamMode.Noop);
            return "seam throw: error logged, loop alive, next beep played";
        }

        // ---- G3/G1/G2 additions ----

        private static string TestT6ExactlyOneAfterRelease()
        {
            int expected = _callsAtRelease + 1;
            int waited = 0;
            while (SeamCalls < expected && waited < 3000)
            {
                Thread.Sleep(50);
                waited += 50;
            }

            if (SeamCalls != expected)
            {
                throw new TestFail($"after release seam calls={SeamCalls}, expected exactly {expected}", false);
            }

            Thread.Sleep(800);
            if (SeamCalls != expected)
            {
                throw new TestFail($"seam calls grew past the single coalesced beep: {SeamCalls}", false);
            }

            return $"release of stuck seam produced exactly +1 beep (Set between Reset and drain), then silence";
        }

        private static string TestT7OffAfterOnSequence()
        {
            RequireMember("BeepAction");
            PrimeSettingsMaster.ErrorLogBeepIsActive = true;
            PrimeUi();
            SetSeam(SeamMode.Noop);
            FireErrors(1);
            int waited = 0;
            while (SeamCalls < 1 && waited < 2000)
            {
                Thread.Sleep(50);
                waited += 50;
            }

            int onCalls = SeamCalls;
            if (onCalls != 1)
            {
                throw new TestFail($"gate-on phase: seam calls={onCalls}, expected 1", false);
            }

            PrimeSettingsMaster.ErrorLogBeepIsActive = false;
            FireErrors(20);
            Thread.Sleep(400);
            if (SeamCalls != onCalls)
            {
                throw new TestFail($"beep during gate off: +{SeamCalls - onCalls}", false);
            }

            int pendingWhileOff = ReadInt(RequireMember("_beepPending"));
            if (pendingWhileOff != 0)
            {
                throw new TestFail($"_beepPending={pendingWhileOff} while gate off: Exchange ran despite gate (expected skip at gate read)", false);
            }

            PrimeSettingsMaster.ErrorLogBeepIsActive = true;
            FireErrors(1);
            waited = 0;
            while (SeamCalls < onCalls + 1 && waited < 2000)
            {
                Thread.Sleep(50);
                waited += 50;
            }

            if (SeamCalls != onCalls + 1)
            {
                throw new TestFail($"gate back on: seam calls={SeamCalls}, expected exactly {onCalls + 1}", false);
            }

            Thread.Sleep(500);
            if (SeamCalls != onCalls + 1)
            {
                throw new TestFail($"extra beep after gate re-on: {SeamCalls}", false);
            }

            return "off-after-on: beep on, silence off with pending==0 (gate read before Exchange), post-on plays exactly once";
        }

        private static string TestStickyCasPin()
        {
            if (string.IsNullOrEmpty(_logCsPath) || !File.Exists(_logCsPath))
            {
                throw new TestFail("--log-cs path to Log.cs is required for the sticky-CAS pin", false);
            }

            string raw = File.ReadAllText(_logCsPath);
            string[] lines = raw.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int comment = lines[i].IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0)
                {
                    lines[i] = lines[i].Substring(0, comment);
                }
            }

            string text = string.Join("\n", lines);
            MatchCollection cas = Regex.Matches(text, @"CompareExchange\(\s*ref\s+_pumpStarted\s*,\s*(\d+)\s*,\s*(\d+)\s*\)");
            if (cas.Count < 1)
            {
                throw new TestFail("no CompareExchange(ref _pumpStarted, ...) found: sticky-CAS pin form broken", false);
            }

            foreach (Match match in cas)
            {
                string value = match.Groups[1].Value;
                string comparand = match.Groups[2].Value;
                if (value != "1" || comparand != "0")
                {
                    throw new TestFail(
                        $"inverted CAS form found: value={value} comparand={comparand}; sticky protocol requires (1, 0) only",
                        false);
                }
            }

            MatchCollection resets = Regex.Matches(text, @"(?<!private static int )(_pumpStarted\s*=\s*0\s*;|Exchange\(\s*ref\s+_pumpStarted\s*,\s*0\b)");
            if (resets.Count > 0)
            {
                throw new TestFail("found a write of 0 to _pumpStarted outside the declaration: sticky invariant broken", false);
            }

            return $"sticky CAS: {cas.Count} occurrence(s), const 1 only as value, no reset write";
        }

        private static System.Windows.Forms.DataGridView ErrorGrid()
        {
            return (System.Windows.Forms.DataGridView)typeof(Log).GetField("_gridErrorLog", NPS).GetValue(null);
        }

        private static string TestS6(string phase)
        {
            return RunChildProcess("child-s6 " + phase, 0, new[] { "PUMP_ALIVE", "EXIT_INTENT|0" },
                phase + " phase: live pump must not block managed self-exit");
        }

        private static string TestS7Cascade()
        {
            string detail = RunChildProcess("child-s7", 0, new[] { "S7_RESULT|PASS" }, "cascade from pump catch");
            string resultLine = detail.Split('\n').FirstOrDefault(l => l.StartsWith("S7_RESULT|")) ?? detail;
            return resultLine.Trim();
        }

        private static string TestS7DoubleFailure()
        {
            // Double failure (throwing seam + failing log subscriber) is an unhandled pump-thread crash:
            // fail-fast with a nonzero natural exit is the inherited contract, no survival form required.
            string detail = RunChildProcess("child-s7x", -1, new[] { "S7X_SEAM|armed", "UNHANDLED" }, "double failure fail-fast");
            return detail.Length > 160 ? detail.Substring(0, 160) : detail;
        }

        private static string RunChildProcess(string modeArgs, int expectedExitCode, string[] requiredMarkers, string what)
        {
            string exe = Environment.ProcessPath;
            string args = modeArgs
                + " --engine-bin \"" + _engineBin + "\""
                + " --log-cs \"" + _logCsPath + "\""
                + " --sha-pin \"" + _shaPinFile + "\"";
            ProcessStartInfo start = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            System.Text.StringBuilder output = new System.Text.StringBuilder();
            using (Process child = new Process())
            {
                child.StartInfo = start;
                child.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                child.ErrorDataReceived += (s, e) => { if (e.Data != null) output.AppendLine("STDERR|" + e.Data); };
                child.Start();
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();

                if (!child.WaitForExit(60000))
                {
                    child.Kill(true);
                    child.WaitForExit(5000);
                    throw new TestFail($"S-child for {what} did not exit by itself within 60 s; watchdog kill is not a completion", false);
                }

                int code = child.ExitCode;
                string text = output.ToString();
                foreach (string marker in requiredMarkers)
                {
                    if (!text.Contains(marker))
                    {
                        throw new TestFail($"S-child for {what} exited {code} without marker {marker}", false);
                    }
                }

                if (expectedExitCode >= 0 && code != expectedExitCode)
                {
                    throw new TestFail($"S-child for {what} exited {code}, expected {expectedExitCode}", false);
                }

                if (expectedExitCode < 0 && code == 0)
                {
                    throw new TestFail($"S-child for {what} exited 0, expected nonzero fail-fast", false);
                }

                return what + ": self-exited code=" + code + " | " + text.Replace("\r\n", " | ");
            }
        }

        // ---- modal window watchdog: closes native dialogs without a human ----

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, System.Text.StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        private static void WatchdogLoop()
        {
            while (true)
            {
                try
                {
                    EnumWindows((window, parameter) =>
                    {
                        System.Text.StringBuilder builder = new System.Text.StringBuilder(256);
                        GetClassName(window, builder, builder.Capacity);
                        if (builder.ToString() == "#32770")
                        {
                            PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        }

                        return true;
                    }, IntPtr.Zero);
                }
                catch (Exception error)
                {
                    Console.WriteLine("WATCHDOG|" + error.Message);
                }

                Thread.Sleep(500);
            }
        }
    }
}
