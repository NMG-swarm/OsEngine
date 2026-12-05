/*
 * Your rights to use code governed by this license http://o-s-a.net/doc/license_simple_engine.pdf
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
 */

// bug-0930 RED/GREEN stand: trade-beep isolation in AServer behind a static seam.
// Headless console. On an unfixed base the seam does not exist and T1..T3 fail as
// member-absent RED; that is the honest expected matrix before the fix code.
// Exit 0 only when every check in the current pin-mode passes.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;

namespace Bug0930Red
{
    internal static class Program
    {
        private const BindingFlags NPS = BindingFlags.NonPublic | BindingFlags.Static;

        private const string ThrowMarker = "BUG0930_SEAM_THROW_T2";

        private static string _engineBin;
        private static string _aserverCsPath;
        private static string _shaPinFile;
        private static string _pinMode = "unfixed";

        private static Type _aserver;
        private static FieldInfo _seamField;
        private static FieldInfo _inFlightField;
        private static MethodInfo _tryStart;

        private static int _seamCalls;
        private static string _seamThreadName = "";
        private static bool _seamIsBackground;
        private static readonly ManualResetEventSlim SeamEntered = new ManualResetEventSlim(false);
        private static readonly ManualResetEventSlim SeamHold = new ManualResetEventSlim(false);

        private static readonly List<string> _logEvents = new List<string>();
        private static readonly object _logLock = new object();
        private static int _gateAtLastErrorLog = -1;
        private static string _lastErrorType = "";

        private static volatile bool _unhandledSeen;
        private static volatile bool _t4Triggered;
        private static string _tests = "all";

        private const string T4ThrowMarker = "BUG0930_T4_THROW";
        private const string T5ThrowMarker = "BUG0930_T5_THROW";
        private const string T5SubscriberMarker = "BUG0930_T5_SUBSCRIBER_THROW";

        private static int _t4Player2Calls;
        private static readonly ManualResetEventSlim T4Player2Entered = new ManualResetEventSlim(false);
        private static readonly ManualResetEventSlim T4Player2Hold = new ManualResetEventSlim(false);

        private static readonly string[] DefaultTests =
        {
            "P0-characterization", "P0.1", "P0.2", "P0.3",
            "T1", "T2", "T2v", "T3", "T4", "T5"
        };

        private sealed class TestFail : Exception
        {
            public TestFail(string message) : base(message)
            {
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--engine-bin")
                {
                    _engineBin = args[i + 1];
                    i++;
                }
                else if (args[i] == "--aserver-cs")
                {
                    _aserverCsPath = args[i + 1];
                    i++;
                }
                else if (args[i] == "--sha-pin")
                {
                    _shaPinFile = args[i + 1];
                    i++;
                }
                else if (args[i] == "--pin-mode")
                {
                    _pinMode = args[i + 1];
                    i++;
                }
                else if (args[i] == "--tests")
                {
                    _tests = args[i + 1];
                    i++;
                }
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
                _unhandledSeen = true;
                Console.WriteLine("UNHANDLED|" + e.ExceptionObject);
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Console.WriteLine("UNOBSERVED|" + e.Exception);
                e.SetObserved();
            };

            if (!CheckShaPin())
            {
                return 2;
            }

            Assembly engine = Assembly.LoadFrom(Path.Combine(_engineBin, "OsEngine.dll"));
            _aserver = engine.GetType("OsEngine.Market.Servers.AServer", true);
            _seamField = _aserver.GetField("TradeBeepAction", NPS);
            _inFlightField = _aserver.GetField("_tradeBeepInFlight", NPS);
            _tryStart = _aserver.GetMethod("TryStartTradeBeep", NPS);
            Console.WriteLine("BOOTSTRAP|ok|seam=" + (_seamField != null) +
                "|inflight=" + (_inFlightField != null) +
                "|trystart=" + (_tryStart != null));

            List<string> lines = new List<string>();
            string[] selected = _tests == "all"
                ? DefaultTests
                : _tests.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string name in selected)
            {
                string line = RunTest(name, TestCatalog(name));
                lines.Add(line);
                Console.WriteLine(line);
            }

            int pass = lines.Count(l => l.Contains("|PASS|"));
            int fail = lines.Count(l => l.Contains("|FAIL|"));

            Console.WriteLine();
            Console.WriteLine("=== bug-0930 MATRIX (base=35a89cdcc, pin-mode=" + _pinMode + ") ===");
            foreach (string line in lines)
            {
                string[] p = line.Split('|');
                Console.WriteLine(p[1].PadRight(24) + p[2].PadRight(7) + p[3]);
            }

            Console.WriteLine("TOTAL pass=" + pass + " fail=" + fail +
                (_pinMode == "unfixed" ? " green=NOT_RUN(no fix code on this base)" : ""));
            int exit = fail == 0 ? 0 : 1;
            Console.WriteLine("EXIT=" + exit);
            return exit;
        }

        private static Func<string> TestCatalog(string name)
        {
            switch (name)
            {
                case "P0-characterization": return TestCharacterizationPin;
                case "P0.1": return TestSeamDefaultPin;
                case "P0.2": return TestLoopCallPin;
                case "P0.3": return TestReleaseBeforeJournalPin;
                case "T1": return TestT1BlockingSingleFlight;
                case "T2": return TestT2ThrowReleasesGate;
                case "T2v": return TestT2vNullSeam;
                case "T3": return TestT3Coalescing;
                case "T4": return TestT4SingleRelease;
                case "T5": return TestT5CrashSafety;
                default: throw new TestFail("unknown test " + name);
            }
        }

        private static string ReadAserverSource()
        {
            if (string.IsNullOrEmpty(_aserverCsPath) || !File.Exists(_aserverCsPath))
            {
                throw new TestFail("--aserver-cs path to AServer.cs is required for the source pin");
            }

            return File.ReadAllText(_aserverCsPath);
        }

        private static string ExtractMethodBody(string text, string signature)
        {
            int start = text.IndexOf(signature, StringComparison.Ordinal);
            if (start < 0)
            {
                throw new TestFail("definition not found in AServer.cs: " + signature);
            }

            int open = text.IndexOf('{', start);
            int depth = 0;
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
                        return text.Substring(open, i - open + 1);
                    }
                }
            }

            throw new TestFail("method body braces not balanced: " + signature);
        }

        // P0.1: positive pin on the seam default (assembly-wide IL token is vacuous via Log.cs).
        private static string TestSeamDefaultPin()
        {
            string text = ReadAserverSource();
            int decl = text.IndexOf("internal static Action TradeBeepAction", StringComparison.Ordinal);
            if (decl < 0)
            {
                throw new TestFail("seam field declaration absent: internal static Action TradeBeepAction");
            }

            string line = text.Substring(decl, Math.Min(140, text.Length - decl));
            if (!line.Contains("= () => SystemSounds.Asterisk.Play();"))
            {
                throw new TestFail("seam default is not SystemSounds.Asterisk.Play(): " + line.Split('\n')[0].Trim());
            }

            return "positive source pin: 'TradeBeepAction = () => SystemSounds.Asterisk.Play();' present on the declaration";
        }

        // P0.2: positive pin that the loop still calls the gate (closes delete-mutation of the old RED gate).
        private static string TestLoopCallPin()
        {
            string body = ExtractMethodBody(
                ReadAserverSource(), "private async void MyTradesBeepThread()");
            if (!body.Contains("TryStartTradeBeep("))
            {
                throw new TestFail("MyTradesBeepThread body lost the TryStartTradeBeep call");
            }

            return "positive source pin: 'TryStartTradeBeep(' present in MyTradesBeepThread body";
        }

        // P0.3: positive source pin. The Start catch releases the gate then delegates to the
        // reporting helper; the helper itself must contain the journal try/catch fallback.
        private static string TestReleaseBeforeJournalPin()
        {
            string source = ReadAserverSource();
            string body = ExtractMethodBody(
                source, "private static void TryStartTradeBeep()");
            int catchAt = body.IndexOf("catch", StringComparison.Ordinal);
            if (catchAt < 0)
            {
                throw new TestFail("TryStartTradeBeep has no catch around Thread.Start");
            }

            int open = body.IndexOf('{', catchAt + 5);
            int depth = 0;
            int end = -1;
            for (int i = open; i < body.Length; i++)
            {
                if (body[i] == '{')
                {
                    depth++;
                }
                else if (body[i] == '}')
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
                throw new TestFail("catch block braces not balanced in TryStartTradeBeep");
            }

            string block = body.Substring(open, end - open);
            int release = block.IndexOf("Interlocked.Exchange(ref _tradeBeepInFlight, 0)", StringComparison.Ordinal);
            int report = block.IndexOf("ReportTradeBeepError(", StringComparison.Ordinal);
            if (release < 0 || report < 0 || release >= report)
            {
                throw new TestFail("Start catch must release the gate then delegate to ReportTradeBeepError, release=" +
                    release + " report=" + report);
            }

            string helper = ExtractMethodBody(
                source, "private static void ReportTradeBeepError(Exception error)");
            int tryAt = helper.IndexOf("try", StringComparison.Ordinal);
            int journal = helper.IndexOf("SendNewLogMessage", StringComparison.Ordinal);
            int logCatch = helper.IndexOf("catch", StringComparison.Ordinal);
            int trace = helper.IndexOf("Trace.WriteLine", StringComparison.Ordinal);
            if (tryAt < 0 || journal < 0 || logCatch < 0 || trace < 0 ||
                !(tryAt < journal && journal < logCatch && logCatch < trace))
            {
                throw new TestFail("ReportTradeBeepError must wrap the journal in try and fall back to Trace.WriteLine, try=" +
                    tryAt + " journal=" + journal + " catch=" + logCatch + " trace=" + trace);
            }

            return "positive source pin: Start catch releases gate then delegates to ReportTradeBeepError, helper journals inside try/catch with Trace.WriteLine";
        }

        private static string RunTest(string name, Func<string> body)
        {
            try
            {
                string detail = body();
                return "RESULT|" + name + "|PASS|" + detail;
            }
            catch (TestFail error)
            {
                return "RESULT|" + name + "|FAIL|" + error.Message;
            }
            catch (Exception error)
            {
                return "RESULT|" + name + "|FAIL|" + error.GetType().Name + ": " + error.Message;
            }
        }

        private static bool CheckShaPin()
        {
            if (string.IsNullOrEmpty(_shaPinFile) || !File.Exists(_shaPinFile))
            {
                Console.WriteLine("SHAPIN|missing|run halted: provide --sha-pin file (redpin)");
                return false;
            }

            string actual = Convert.ToHexString(SHA256.HashData(
                File.ReadAllBytes(Path.Combine(_engineBin, "OsEngine.dll")))).ToLowerInvariant();
            string expected = File.ReadAllText(_shaPinFile).Trim().Split(' ')[0].ToLowerInvariant();
            Console.WriteLine("SHAPIN|" + actual + "|loaded");
            if (actual != expected)
            {
                Console.WriteLine("FATAL|loaded dll sha " + actual + " != pin " + expected);
                return false;
            }

            return true;
        }

        // ---- pins ----

        private static string TestCharacterizationPin()
        {
            if (string.IsNullOrEmpty(_aserverCsPath) || !File.Exists(_aserverCsPath))
            {
                throw new TestFail("--aserver-cs path to AServer.cs is required for the source pin");
            }

            string body = ExtractBeepThreadBody(File.ReadAllText(_aserverCsPath));
            bool sourceHas = body.Contains("SystemSounds.Asterisk.Play()");
            bool ilPresent = BinaryContainsAscii(
                File.ReadAllBytes(Path.Combine(_engineBin, "OsEngine.dll")), "SystemSounds");
            bool expectedSource = _pinMode == "unfixed";

            Console.WriteLine("PIN|source=" + sourceHas + "|il_present=" + ilPresent +
                "|expected_source_present=" + expectedSource);

            if (!ilPresent)
            {
                throw new TestFail("System.Media presence oracle failed: no SystemSounds token in assembly");
            }

            if (sourceHas != expectedSource)
            {
                throw new TestFail(_pinMode == "unfixed"
                    ? "direct SystemSounds.Asterisk.Play() not found in MyTradesBeepThread body; pin form invalid"
                    : "direct SystemSounds.Asterisk.Play() still in MyTradesBeepThread body; inverted gate failed");
            }

            return sourceHas
                ? "risk present: direct SystemSounds.Asterisk.Play() in MyTradesBeepThread body (source), IL presence ok, unfixed base"
                : "inverted gate pass: no direct SystemSounds.Asterisk.Play() in MyTradesBeepThread body, IL presence kept (seam default)";
        }

        private static string ExtractBeepThreadBody(string text)
        {
            int start = text.IndexOf("private async void MyTradesBeepThread()", StringComparison.Ordinal);
            if (start < 0)
            {
                throw new TestFail("MyTradesBeepThread definition not found in AServer.cs");
            }

            int open = text.IndexOf('{', start);
            int depth = 0;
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
                        return text.Substring(open, i - open + 1);
                    }
                }
            }

            throw new TestFail("MyTradesBeepThread body braces not balanced");
        }

        private static bool BinaryContainsAscii(byte[] data, string token)
        {
            byte[] needle = Encoding.ASCII.GetBytes(token);
            for (int i = 0; i <= data.Length - needle.Length; i++)
            {
                bool hit = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (data[i + j] != needle[j])
                    {
                        hit = false;
                        break;
                    }
                }

                if (hit)
                {
                    return true;
                }
            }

            return false;
        }

        // ---- seam helpers ----

        private static void RequireSeam()
        {
            if (_seamField == null || _inFlightField == null || _tryStart == null)
            {
                throw new TestFail("RED(member-absent): TradeBeepAction/_tradeBeepInFlight/TryStartTradeBeep absent on this base");
            }

            if (!_tryStart.IsStatic)
            {
                throw new TestFail("TryStartTradeBeep must be static (design invariant)");
            }
        }

        private static void SetSeam(Action fake)
        {
            _seamField.SetValue(null, fake);
        }

        private static Action CountingNoop()
        {
            return () => Interlocked.Increment(ref _seamCalls);
        }

        private static Action BlockingFake()
        {
            return () =>
            {
                Interlocked.Increment(ref _seamCalls);
                _seamThreadName = Thread.CurrentThread.Name ?? "";
                _seamIsBackground = Thread.CurrentThread.IsBackground;
                SeamEntered.Set();
                SeamHold.Wait();
            };
        }

        private static void TryBeep()
        {
            _tryStart.Invoke(null, null);
        }

        private static int InFlight()
        {
            return (int)_inFlightField.GetValue(null);
        }

        private static bool WaitInFlightZero(int budgetMs)
        {
            int waited = 0;
            while (InFlight() != 0 && waited < budgetMs)
            {
                Thread.Sleep(25);
                waited += 25;
            }

            return InFlight() == 0;
        }

        private static int Threads()
        {
            Process current = Process.GetCurrentProcess();
            current.Refresh();
            return current.Threads.Count;
        }

        private static void ResetSeamState()
        {
            Interlocked.Exchange(ref _seamCalls, 0);
            _seamThreadName = "";
            _seamIsBackground = false;
            SeamEntered.Reset();
            SeamHold.Reset();
        }

        // ---- tests ----

        // T1: blocking fake, repeated and parallel TryStart calls: at most one fake entry,
        // TryStartTradeBeep returns immediately, held-thread delta is exactly one.
        private static string TestT1BlockingSingleFlight()
        {
            RequireSeam();
            ResetSeamState();
            SetSeam(BlockingFake());

            // A cold net10 process spawns three lazy GC threads on the first foreground collection.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(150);

            int before = Threads();
            Stopwatch watch = Stopwatch.StartNew();
            TryBeep();
            watch.Stop();
            long firstReturnMs = watch.ElapsedMilliseconds;

            if (!SeamEntered.Wait(3000))
            {
                SeamHold.Set();
                throw new TestFail("fake seam was never entered after TryStartTradeBeep");
            }

            int delta = Threads() - before;
            if (delta != 1)
            {
                SeamHold.Set();
                throw new TestFail("thread delta while held must be exactly 1, got " + delta);
            }

            if (_seamThreadName != "TradeBeep" || !_seamIsBackground)
            {
                SeamHold.Set();
                throw new TestFail("seam must run on a background thread named TradeBeep, got name='" +
                    _seamThreadName + "' background=" + _seamIsBackground);
            }

            int sequential = 50;
            watch.Restart();
            for (int i = 0; i < sequential; i++)
            {
                TryBeep();
            }

            watch.Stop();
            long stormMs = watch.ElapsedMilliseconds;

            Task[] pool = new Task[4];
            for (int i = 0; i < pool.Length; i++)
            {
                pool[i] = Task.Run(() =>
                {
                    for (int k = 0; k < 25; k++)
                    {
                        TryBeep();
                    }
                });
            }

            Task.WaitAll(pool, 5000);
            int entries = Volatile.Read(ref _seamCalls);

            SeamHold.Set();
            if (!WaitInFlightZero(3000))
            {
                throw new TestFail("gate still held after seam release");
            }

            if (entries != 1)
            {
                throw new TestFail("fake seam entries must be <=1 during hold, got " + entries);
            }

            if (firstReturnMs > 200 || stormMs > 2000)
            {
                throw new TestFail("TryStartTradeBeep must return immediately: first=" + firstReturnMs +
                    "ms, 50-call storm=" + stormMs + "ms");
            }

            return "blocking fake: entries=1, first return ok(<200ms), 50 seq + 100 par calls, threads +1 under hold, seam thread=TradeBeep background";
        }

        // T2: throwing fake: Error logged with the gate already released, flag back to 0,
        // the next attempt starts again.
        private static string TestT2ThrowReleasesGate()
        {
            RequireSeam();
            ResetSeamState();
            lock (_logLock)
            {
                _logEvents.Clear();
            }

            _gateAtLastErrorLog = -1;
            _lastErrorType = "";

            Action<string, LogMessageType> handler = (message, type) =>
            {
                if (type.ToString() == "Error" && message != null && message.Contains(ThrowMarker))
                {
                    _gateAtLastErrorLog = InFlight();
                    _lastErrorType = type.ToString();
                    lock (_logLock)
                    {
                        _logEvents.Add(message);
                    }
                }
            };

            ServerMaster.LogMessageEvent += handler;
            try
            {
                SetSeam(() =>
                {
                    Interlocked.Increment(ref _seamCalls);
                    throw new InvalidOperationException(ThrowMarker);
                });

                TryBeep();
                int waited = 0;
                while (Volatile.Read(ref _gateAtLastErrorLog) < 0 && waited < 3000)
                {
                    Thread.Sleep(25);
                    waited += 25;
                }

                if (_gateAtLastErrorLog < 0)
                {
                    throw new TestFail("no Error log after throwing seam");
                }

                if (_gateAtLastErrorLog != 0)
                {
                    throw new TestFail("in-flight gate must be released BEFORE the Error journal write, observed " +
                        _gateAtLastErrorLog);
                }

                if (!WaitInFlightZero(3000))
                {
                    throw new TestFail("gate stuck at 1 after seam throw");
                }

                SetSeam(CountingNoop());
                int before = Volatile.Read(ref _seamCalls);
                TryBeep();
                int retry = 0;
                while (Volatile.Read(ref _seamCalls) == before && retry < 2000)
                {
                    Thread.Sleep(25);
                    retry += 25;
                }

                if (Volatile.Read(ref _seamCalls) == before)
                {
                    throw new TestFail("attempt after throw must start a new beep");
                }

                WaitInFlightZero(3000);
            }
            finally
            {
                ServerMaster.LogMessageEvent -= handler;
            }

            return "throwing seam: Error logged (type=" + _lastErrorType + "), gate=0 at journal time, gate=0 after, next attempt played";
        }

        // T3: coalescing: while the gate is held, extra requests are dropped; after release
        // the next request produces exactly one playback call.
        private static string TestT3Coalescing()
        {
            RequireSeam();
            ResetSeamState();
            SetSeam(BlockingFake());

            TryBeep();
            if (!SeamEntered.Wait(3000))
            {
                throw new TestFail("fake seam was never entered");
            }

            for (int i = 0; i < 10; i++)
            {
                TryBeep();
            }

            int during = Volatile.Read(ref _seamCalls);
            SeamHold.Set();
            if (!WaitInFlightZero(3000))
            {
                throw new TestFail("gate stuck after release");
            }

            SetSeam(CountingNoop());
            TryBeep();
            int waited = 0;
            while (Volatile.Read(ref _seamCalls) <= during && waited < 3000)
            {
                Thread.Sleep(25);
                waited += 25;
            }

            Thread.Sleep(500);
            int total = Volatile.Read(ref _seamCalls);
            WaitInFlightZero(3000);

            if (during != 1)
            {
                throw new TestFail("held phase must absorb repeats, entries during hold=" + during);
            }

            if (total != 2)
            {
                throw new TestFail("exactly one playback call per flag after release, total entries=" + total);
            }

            return "coalescing: held absorbed 10 requests (entries=1), post-release exactly 1 new call (total=2)";
        }

        // T2v (G7): null seam must not wedge the gate: Error logged, gate 0, retry plays.
        private static string TestT2vNullSeam()
        {
            RequireSeam();
            ResetSeamState();
            _gateAtLastErrorLog = -1;
            _lastErrorType = "";

            Action<string, LogMessageType> handler = (message, type) =>
            {
                if (type.ToString() == "Error" && message != null &&
                    message.Contains("NullReferenceException") && _gateAtLastErrorLog < 0)
                {
                    _gateAtLastErrorLog = InFlight();
                    _lastErrorType = type.ToString();
                }
            };

            ServerMaster.LogMessageEvent += handler;
            try
            {
                _seamField.SetValue(null, null);
                TryBeep();
                int waited = 0;
                while (_gateAtLastErrorLog < 0 && waited < 3000)
                {
                    Thread.Sleep(25);
                    waited += 25;
                }

                if (_gateAtLastErrorLog < 0)
                {
                    throw new TestFail("null seam must surface an Error journal entry");
                }

                if (!WaitInFlightZero(3000))
                {
                    throw new TestFail("gate stuck after null seam");
                }

                SetSeam(CountingNoop());
                int before = Volatile.Read(ref _seamCalls);
                TryBeep();
                int retry = 0;
                while (Volatile.Read(ref _seamCalls) == before && retry < 2000)
                {
                    Thread.Sleep(25);
                    retry += 25;
                }

                if (Volatile.Read(ref _seamCalls) == before)
                {
                    throw new TestFail("attempt after null-seam failure must play");
                }

                WaitInFlightZero(3000);
            }
            finally
            {
                ServerMaster.LogMessageEvent -= handler;
            }

            return "null seam: gate 0, Error logged (type=" + _lastErrorType + "), retry plays";
        }

        // T4 (G1): single release. A re-entrant beep started while the error journal plays must keep
        // the gate; the third request must be suppressed while the second player is still active.
        private static string TestT4SingleRelease()
        {
            RequireSeam();
            ResetSeamState();
            _t4Triggered = false;
            Interlocked.Exchange(ref _t4Player2Calls, 0);
            T4Player2Entered.Reset();
            T4Player2Hold.Reset();

            Action<string, LogMessageType> handler = (message, type) =>
            {
                if (type.ToString() == "Error" && message != null &&
                    message.Contains(T4ThrowMarker) && !_t4Triggered)
                {
                    _t4Triggered = true;
                    SetSeam(() =>
                    {
                        Interlocked.Increment(ref _t4Player2Calls);
                        T4Player2Entered.Set();
                        T4Player2Hold.Wait();
                    });
                    TryBeep();
                }
            };

            ServerMaster.LogMessageEvent += handler;
            try
            {
                SetSeam(() =>
                {
                    Interlocked.Increment(ref _seamCalls);
                    throw new InvalidOperationException(T4ThrowMarker);
                });

                TryBeep();
                int waited = 0;
                while (!_t4Triggered && waited < 3000)
                {
                    Thread.Sleep(25);
                    waited += 25;
                }

                if (!_t4Triggered)
                {
                    throw new TestFail("no Error journal after throwing seam, re-entry never armed");
                }

                if (!T4Player2Entered.Wait(3000))
                {
                    throw new TestFail("re-entrant beep did not take the released gate");
                }

                TryBeep();
                Thread.Sleep(300);
                int concurrent = Volatile.Read(ref _t4Player2Calls);

                T4Player2Hold.Set();
                if (!WaitInFlightZero(3000))
                {
                    throw new TestFail("gate stuck after single-release scenario");
                }

                if (concurrent != 1)
                {
                    throw new TestFail("two simultaneous players: third TryStartTradeBeep was not suppressed, player entries=" +
                        concurrent);
                }
            }
            finally
            {
                T4Player2Hold.Set();
                ServerMaster.LogMessageEvent -= handler;
            }

            return "single release: re-entry owns gate during journal, third request suppressed, concurrent players=1";
        }

        // T5 (G6): a throwing log subscriber must not crash the bare TradeBeep thread.
        // The gate stays released (released before the journal) and the next attempt plays.
        private static string TestT5CrashSafety()
        {
            RequireSeam();
            ResetSeamState();
            _unhandledSeen = false;
            int gateAtJournal = -1;
            ManualResetEventSlim journalSeen = new ManualResetEventSlim(false);

            Action<string, LogMessageType> handler = (message, type) =>
            {
                if (type.ToString() == "Error" && message != null && message.Contains(T5ThrowMarker))
                {
                    gateAtJournal = InFlight();
                    journalSeen.Set();
                    throw new InvalidOperationException(T5SubscriberMarker);
                }
            };

            ServerMaster.LogMessageEvent += handler;
            try
            {
                SetSeam(() =>
                {
                    Interlocked.Increment(ref _seamCalls);
                    throw new InvalidOperationException(T5ThrowMarker);
                });

                TryBeep();
                if (!journalSeen.Wait(3000))
                {
                    throw new TestFail("Error journal call never reached the subscriber");
                }

                if (gateAtJournal != 0)
                {
                    throw new TestFail("gate must be released before the journal write, observed " + gateAtJournal);
                }

                Thread.Sleep(500);
                if (_unhandledSeen)
                {
                    throw new TestFail("logger exception escaped the beep thread (no containment wrapper)");
                }

                ServerMaster.LogMessageEvent -= handler;

                SetSeam(CountingNoop());
                int before = Volatile.Read(ref _seamCalls);
                TryBeep();
                int retry = 0;
                while (Volatile.Read(ref _seamCalls) == before && retry < 2000)
                {
                    Thread.Sleep(25);
                    retry += 25;
                }

                if (Volatile.Read(ref _seamCalls) == before)
                {
                    throw new TestFail("attempt after contained logger crash must play");
                }

                WaitInFlightZero(3000);
            }
            finally
            {
                ServerMaster.LogMessageEvent -= handler;
            }

            return "crash safety: logger throw contained, gate released before journal, thread alive, next attempt plays";
        }
    }
}
