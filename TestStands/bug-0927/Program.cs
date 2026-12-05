// bug-0927 (BUG-0927) unit tests: AServer trades trim off-by-one freezes _allTrades (RED stage).
// Defect: AServer.MediumPriorityDataThreadArea trims per-security lists with
// GetRange(Count - 101, 100); under paced append/dequeue the window keeps the first 100 ticks
// forever and every newer tick is dropped. Fix form (TZ v1, review-20261205-009 approve):
// GetRange(Count - 100, 100), one line, gate Count > 100 untouched.
// Entry is production-shaped (no GetUninitializedObject): TestServer : AServer, stub
// IServerRealization with ServerType.None (ServerPermission null, no optional subsystems),
// real setter (params + worker threads), ticks raised through stub NewTradesEvent with
// increasing Time and distinct Price (handler gates :3788/:3832/:3837).
// Feed is paced 1:1 on the live path: after each tick wait for dequeue (NewTradeEvent count)
// and _tradesToSend drain, then a settle sleep, so the dequeue-side trim observes exactly
// Count = 101 (odB mandatory remark: assertions after the queue empties; fallback-only
// Enqueue without prefill would not reproduce the freeze and is not used here).
// Matrix: L1 liveness gate (abort, never a RED claim); T1/T2 are the two approved RED
// oracles (fresh-tail kept, second batch slides); T4/T5 and L1 are lock-in guards PASS on
// both sides; T6 is the GREEN window-content oracle, SKIP until the fix build; T7 first-trim
// window == ticks 2..101; G1 trim=false growth + live-toggle discriminator (off-gate fresh
// tail always, on-gate fresh tail only on the fixed form); B2 unpaced 151-tick batch keeps
// newest; XS security A buffer keeps its newest trade while security B streams, then stays
// byte-stable.
// Mode "red" (pin 3a0090d75): exit 0 only when FAILs are exactly T1,T2,T7,G1,B2,XS.
// Mode "green" (fix build / PR form): exit 0 when every test incl. T6/T7/G1/B2/XS PASSes.
// Exit: 0 = expected matrix for the active mode confirmed, 1 = mismatch, 3 = harness error.
// Local harness, never goes to PR.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.Entity;

namespace Bug0927TradeTrimUnits
{
    internal static class Program
    {
        // Approved RED matrix (Reviews/review-20261205-009) plus ODT G1-G3 gaps (plan-20261205-013):
        // T1/T2 fresh-tail loss and freeze; T7 first-trim boundary == ticks 2..101; G1 off-gate growth +
        // live-toggle discriminator to :1862; B2 unpaced >100 batch loses newest; XS cross-security tail.
        private static readonly HashSet<string> ExpectedRed = new HashSet<string> { "T1", "T2", "T7", "G1", "B2", "XS" };

        // Matrix order is fixed; L1 runs first and aborts with exit 3 when the штатный path is dead.
        private static readonly string[] OrderedRows = { "P0", "L1", "T1", "T2", "T4", "T5", "T6", "T7", "G1", "B2", "XS" };

        private static readonly List<string> Matrix = new List<string>();

        private static readonly DateTime BaseTime = new DateTime(2026, 12, 5, 10, 0, 0);

        private const string SecurityName = "SEC0927";

        private const int SettleMs = 25;

        private static bool _greenMode;

        private static int _failCount;

        private static int _testFails;

        private static int _logEvents;

        private static int _unobserved;

        private static volatile bool _watchdogStop;

        private static Host _shared;

        private static Host _g3;

        private static Host _g1;

        private static Host _b2;

        private static Host _xs;

        private static decimal _lastPriceAfterPhase1;

        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "red";
            if (mode != "red" && mode != "green")
            {
                Console.WriteLine("USAGE: Bug0927TradeTrimUnits.exe [red|green] [result.json]");
                return 3;
            }
            _greenMode = mode == "green";
            Console.WriteLine("== bug-0927 trades-trim units | MODE=" + mode.ToUpperInvariant() + " ==");

            AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs e)
            {
                Interlocked.Increment(ref _unobserved);
                Console.WriteLine("UNHANDLED: " + e.ExceptionObject);
            };
            TaskScheduler.UnobservedTaskException += delegate (object sender, UnobservedTaskExceptionEventArgs e)
            {
                Interlocked.Increment(ref _unobserved);
                Console.WriteLine("UNOBSERVED: " + e.Exception.ToString());
            };
            Thread watchdog = new Thread(ModalWatchdogLoop);
            watchdog.IsBackground = true;
            watchdog.Start();

            int exitCode;
            try
            {
                DirectorySetCurrentDirectoryToBase();
                OsEngine.MainWindow.ProccesIsWorked = true;

                Host small = new Host();
                try
                {
                    Run("P0", "premise: params created, trim param default true, trading period open", Premise);
                    if (LastRowVerdict() == "FAIL")
                    {
                        Console.WriteLine("HARNESS_ERROR: premise failed, no RED evidence claimed");
                        exitCode = 3;
                        Finish(mode, args, exitCode);
                        return exitCode;
                    }

                    Run("L1", "liveness gate: 90 ticks below threshold -> window == 90 supplied, tail fresh", delegate ()
                    {
                        StartHost(small);
                        Feed(small, 90);
                        AssertLogSilence(small);
                        List<Trade> window = Window(small);
                        Check(window != null && window.Count == 90, "window holds all 90 fed ticks", CountText(window));
                        Check(window != null && window.Count == 90 && window[window.Count - 1].Price == Price(90),
                            "window tail == tick 90 (штатный path alive)", TailText(window));
                    });
                    if (LastRowVerdict() == "FAIL")
                    {
                        Console.WriteLine("HARNESS_ERROR: штатный path not alive below threshold, no RED claim allowed");
                        exitCode = 3;
                        Finish(mode, args, exitCode);
                        return exitCode;
                    }

                    _shared = new Host();
                    Run("T1", "RED oracle 1 (fixed-behavior form): after 150 paced ticks window tail == tick 150", delegate ()
                    {
                        StartHost(_shared);
                        Feed(_shared, 150);
                        AssertLogSilence(_shared);
                        List<Trade> window = Window(_shared);
                        Check(window != null && window.Count > 0 && window[window.Count - 1].Price == Price(150),
                            "freshest tick 150 kept in window", TailText(window));
                        _lastPriceAfterPhase1 = window != null && window.Count > 0
                            ? window[window.Count - 1].Price
                            : -1m;
                        Console.WriteLine("EVIDENCE phase1_window_tail=" + _lastPriceAfterPhase1.ToString()
                            + " supplied_tail=" + Price(150).ToString());
                    });

                    Run("T2", "RED oracle 2 (fixed-behavior form): +50 paced ticks slide window tail to tick 200", delegate ()
                    {
                        Feed(_shared, 50);
                        AssertLogSilence(_shared);
                        List<Trade> window = Window(_shared);
                        Check(window != null && window.Count > 0 && window[window.Count - 1].Price == Price(200),
                            "window slid to fresh tick 200", TailText(window));
                        bool frozen = window != null && window.Count > 0
                            && window[window.Count - 1].Price == _lastPriceAfterPhase1;
                        Console.WriteLine("EVIDENCE phase2_window_tail=" + TailText(window)
                            + " frozen_after_50_more=" + frozen);
                    });

                    Run("T4", "guard: every fed tick passed handler gates and drained live (NewTradeEvent == 200, queue empty)", delegate ()
                    {
                        ConcurrentQueue<Trade> queue = Queue(_shared);
                        Check(queue != null && queue.Count == 0, "_tradesToSend drained", queue == null ? "null" : queue.Count.ToString());
                        Check(_shared.Processed == _shared.Fed && _shared.Fed == 200,
                            "live delivered count == 200 fed (no silent gate rejects)",
                            _shared.Processed.ToString() + "/" + _shared.Fed.ToString());
                    });

                    Run("T5", "guard/GREEN Count==100: trim active, window pinned at 100 (frozen wrong window OR sliding right window)", delegate ()
                    {
                        List<Trade> window = Window(_shared);
                        Check(window != null && window.Count == 100, "window.Count == 100 after 200 ticks", CountText(window));
                    });

                    Run("T6", "GREEN window content == last 100 supplied ticks in order (run at code stage only)", delegate ()
                    {
                        if (!_greenMode)
                        {
                            Console.WriteLine("  skip in RED mode (prepared GREEN oracle, odB remark 4 of TZ)");
                            return;
                        }
                        List<Trade> window = Window(_shared);
                        bool ok = window != null && window.Count == 100;
                        if (ok)
                        {
                            for (int i = 0; i < 100; i++)
                            {
                                if (window[i].Price != Price(101 + i))
                                {
                                    ok = false;
                                    break;
                                }
                            }
                        }
                        Check(ok, "content == ticks 101..200 (sliding window)", CountText(window));
                    });

                    _g3 = new Host();
                    Run("T7", "G3 exact-101 oracle: first trim (tick 101) yields window == supplied ticks 2..101", delegate ()
                    {
                        StartHost(_g3);
                        Feed(_g3, 101);
                        AssertLogSilence(_g3);
                        List<Trade> window = Window(_g3);
                        bool countOk = window != null && window.Count == 100;
                        Check(countOk, "first trim pins window at 100", CountText(window));
                        bool contentOk = countOk && ContentEquals(window, 2, 101);
                        Check(contentOk, "first trim window == ticks 2..101 (newest kept, oldest dropped)", ContentText(window));
                    });

                    _g1 = new Host();
                    Run("G1", "ODT G1: trim=false grows past 100; live-toggle on caps at 100; fresh tail only on fixed form (attribution to :1862)", delegate ()
                    {
                        StartHost(_g1);
                        SetTrim(_g1, false);
                        Feed(_g1, 150);
                        AssertLogSilence(_g1);
                        List<Trade> off = Window(_g1);
                        Check(off != null && off.Count == 150 && off[off.Count - 1].Price == Price(150),
                            "off-gate: window grows to 150, newest in tail", TailText(off));
                        SetTrim(_g1, true);
                        Feed(_g1, 1);
                        List<Trade> on = Window(_g1);
                        Check(on != null && on.Count == 100, "live-toggle on: window returns to cap 100", TailText(on));
                        Check(on != null && on.Count == 100 && on[on.Count - 1].Price == Price(151),
                            "trimmed tail == freshest tick 151", TailText(on));
                        Console.WriteLine("EVIDENCE g1_off_tail=" + TailText(off) + " g1_on_tail=" + TailText(on)
                            + " supplied=" + Price(151));
                    });

                    _b2 = new Host();
                    Run("B2", "ODT G2a: unpaced burst of 151 ticks (post-pause arrival) keeps newest in tail", delegate ()
                    {
                        StartHost(_b2);
                        FeedBurst(_b2, SecurityName, 151, 100m, 0d);
                        AssertLogSilence(_b2);
                        List<Trade> window = Window(_b2);
                        Check(window != null && window.Count > 0 && window[window.Count - 1].Price == Price(151),
                            "burst tail == tick 151 (newest survives the trim)", TailText(window));
                        Console.WriteLine("EVIDENCE b2_window=" + TailText(window) + " supplied_tail=" + Price(151));
                    });

                    _xs = new Host();
                    Run("XS", "ODT G2b: security A buffer keeps newest trade and stays stable while security B streams (trim loop visits all _allTrades)", delegate ()
                    {
                        StartHost(_xs);
                        SetTrim(_xs, false);
                        FeedBurst(_xs, SecurityName, 150, 100m, 0d);
                        SetTrim(_xs, true);
                        FeedSec(_xs, "SECB0927", 8, 200m, 2000d);
                        AssertLogSilence(_xs);
                        List<Trade> a = Window(_xs, SecurityName);
                        Check(a != null && a.Count == 100, "A capped at 100 once B dequeues start", CountText(a));
                        Check(a != null && a.Count == 100 && a[a.Count - 1].Price == Price(150),
                            "A tail keeps A's newest trade 150 (not eaten by B-triggered trim)", TailText(a));
                        List<string> snap = Snapshot(Window(_xs, SecurityName));
                        FeedSec(_xs, "SECB0927", 25, 200m, 2000d);
                        List<Trade> after = Window(_xs, SecurityName);
                        Check(SnapshotsEqual(snap, Snapshot(after)),
                            "A buffer byte-stable across further B traffic once capped at 100", TailText(after));
                        List<Trade> b = Window(_xs, "SECB0927");
                        Check(b != null && b.Count == 33 && b[b.Count - 1].Price == 200m + (150 + 33) * 0.01m,
                            "B streams normally through the shared trim loop", TailText(b));
                        Console.WriteLine("EVIDENCE xs_a_tail=" + TailText(after) + " xs_b_tail=" + TailText(b));
                    });
                }
                catch (Exception error)
                {
                    Console.WriteLine("HARNESS ERROR: " + error);
                    exitCode = 3;
                    Finish(mode, args, exitCode);
                    return exitCode;
                }
                finally
                {
                    Host[] hosts = new Host[] { small, _shared, _g3, _g1, _b2, _xs };
                    for (int i = 0; i < hosts.Length; i++)
                    {
                        if (hosts[i] != null && hosts[i].Server != null)
                        {
                            hosts[i].Server.IsDeleted = true;
                        }
                    }
                }

                exitCode = Result(mode);
            }
            finally
            {
                _watchdogStop = true;
            }
            Finish(mode, args, exitCode);
            return exitCode;
        }

        private static int Result(string mode)
        {
            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0927 " + mode + ", base origin/master @3a0090d) ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }

            bool matches = MatrixMatchesExpectation();
            string joined = string.Join("\n", Matrix.ToArray());
            string matrixSha = Sha256Hex(Encoding.UTF8.GetBytes(joined));
            Console.WriteLine("MATRIX_SHA256=" + matrixSha);
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + matches);
            Console.WriteLine("FAILS_TOTAL=" + _failCount);
            if (Volatile.Read(ref _unobserved) > 0)
            {
                Console.WriteLine("HARNESS_ERROR: unobserved exceptions present");
                return 3;
            }
            if (!matches)
            {
                return 1;
            }
            return 0;
        }

        private static void Finish(string mode, string[] args, int exitCode)
        {
            string resultPath = args.Length > 1 ? args[1] : "result.json";
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"mode\":\"").Append(mode).Append("\",\"exit\":").Append(exitCode)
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
                System.IO.File.WriteAllText(resultPath, sb.ToString());
            }
            catch (Exception error)
            {
                Console.WriteLine("RESULT_JSON_FAIL: " + error.Message);
            }
        }

        private static bool MatrixMatchesExpectation()
        {
            foreach (string row in Matrix)
            {
                string[] parts = row.Split(' ');
                string id = parts[0];
                string verdict = parts[1];
                if (_greenMode)
                {
                    if (verdict != "PASS")
                    {
                        return false;
                    }
                    continue;
                }
                if (id == "T6")
                {
                    if (verdict != "SKIP")
                    {
                        return false;
                    }
                    continue;
                }
                bool expectedFail = ExpectedRed.Contains(id);
                if (expectedFail != (verdict == "FAIL"))
                {
                    return false;
                }
            }
            return Matrix.Count == OrderedRows.Length;
        }

        private static string LastRowVerdict()
        {
            if (Matrix.Count == 0)
            {
                return "FAIL";
            }
            string row = Matrix[Matrix.Count - 1];
            return row.Split(' ')[1];
        }

        // ---------- host ----------

        private sealed class Host
        {
            public TestServer Server;

            public StubRealization Stub;

            public int Fed;

            public int Processed;

            public List<LogEntry> Sink = new List<LogEntry>();
        }

        private sealed class LogEntry
        {
            public LogEntry(string text, LogMessageType type)
            {
                Text = text;
                Type = type;
            }

            public readonly string Text;

            public readonly LogMessageType Type;
        }

        // Concrete AServer subclass; ServerType comes from the stub (None), so ServerPermission
        // stays null and no optional subsystem starts. ServerNum names local Engine files.
        private sealed class TestServer : AServer
        {
        }

        private static void StartHost(Host host)
        {
            TestServer server = new TestServer();
            server.ServerNum = 927;
            server.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                host.Sink.Add(new LogEntry(message, type));
            };
            server.NewTradeEvent += delegate (Trade trade)
            {
                Interlocked.Increment(ref host.Processed);
            };
            StubRealization stub = new StubRealization();
            host.Server = server;
            host.Stub = stub;
            // The setter is the whole production init: parameter set, tick/candle storages,
            // log, worker threads including MediumPriorityDataThreadArea.
            server.ServerRealization = stub;
        }

        private static void Premise()
        {
            Host host = new Host();
            StartHost(host);
            try
            {
                Check(host.Server.ServerParameters.Count >= 10, "setter created ServerParameters",
                    host.Server.ServerParameters.Count.ToString());
                object trim = GetFieldValue(host.Server, "_needToRemoveTradesFromMemory");
                object trimValue = trim == null ? null : trim.GetType().GetProperty("Value").GetValue(trim);
                Check(trimValue is bool && (bool)trimValue, "ServerParam8 default true gates the trim",
                    trimValue == null ? "null" : trimValue.ToString());
                Check(host.Server.IsNonTradePeriod == false, "trading period open (dequeue side not skipped)",
                    host.Server.IsNonTradePeriod.ToString());
                Check(OsEngine.MainWindow.ProccesIsWorked, "MainWindow.ProccesIsWorked true (medium thread alive)",
                    OsEngine.MainWindow.ProccesIsWorked.ToString());
            }
            finally
            {
                host.Server.IsDeleted = true;
            }
        }

        // ---------- feed ----------

        private static decimal Price(int tickIndex)
        {
            return 100m + tickIndex * 0.01m;
        }

        private static void Feed(Host host, int count)
        {
            FeedSec(host, SecurityName, count, 100m, 0d);
        }

        // Paced per-security supply: every tick is drained before the next one, so the
        // dequeue-side trim observes the append one by one.
        private static void FeedSec(Host host, string sec, int count, decimal priceBase, double timeBaseSec)
        {
            for (int i = 0; i < count; i++)
            {
                int seq = host.Fed + 1;
                host.Fed = seq;
                RaiseTrade(host, sec, seq, priceBase, timeBaseSec);
                // Paced 1:1: the dequeue-side trim must observe Count == 101 exactly.
                bool drained = SpinWait.SpinUntil(delegate ()
                {
                    ConcurrentQueue<Trade> queue = Queue(host);
                    return Volatile.Read(ref host.Processed) >= host.Fed && queue != null && queue.Count == 0;
                }, 15000);
                if (!drained)
                {
                    throw new TimeoutException("live drain timeout after seq " + seq
                        + " processed=" + host.Processed + " fed=" + host.Fed);
                }
                Thread.Sleep(SettleMs);
            }
        }

        // Unpaced arrival burst (post-non-trading-pause mode): all trades are raised at once,
        // the dequeue thread ingests them in chunks and the trim fires mid- or post-batch.
        private static void FeedBurst(Host host, string sec, int count, decimal priceBase, double timeBaseSec)
        {
            int start = host.Fed;
            for (int i = 0; i < count; i++)
            {
                host.Fed = start + 1 + i;
                RaiseTrade(host, sec, host.Fed, priceBase, timeBaseSec);
            }
            bool drained = SpinWait.SpinUntil(delegate ()
            {
                ConcurrentQueue<Trade> queue = Queue(host);
                return Volatile.Read(ref host.Processed) >= host.Fed && queue != null && queue.Count == 0;
            }, 20000);
            if (!drained)
            {
                throw new TimeoutException("burst drain timeout processed=" + host.Processed + " fed=" + host.Fed);
            }
            Thread.Sleep(300);
        }

        private static void RaiseTrade(Host host, string sec, int seq, decimal priceBase, double timeBaseSec)
        {
            Trade trade = new Trade();
            trade.SecurityNameCode = sec;
            trade.Price = priceBase + seq * 0.01m;
            trade.Time = BaseTime.AddSeconds(timeBaseSec + seq);
            trade.Volume = 1m;
            trade.MicroSeconds = seq * 1000;
            host.Stub.RaiseNewTrade(trade);
        }

        // Production-shaped live parameter toggle (the UI checkbox path).
        private static void SetTrim(Host host, bool value)
        {
            object param = GetFieldValue(host.Server, "_needToRemoveTradesFromMemory");
            param.GetType().GetProperty("Value").SetValue(param, value, null);
        }

        // ---------- reflection / observation ----------

        private static void DirectorySetCurrentDirectoryToBase()
        {
            string baseDir = AppContext.BaseDirectory;
            System.IO.Directory.SetCurrentDirectory(baseDir);
            System.IO.Directory.CreateDirectory("Engine");
            string[] stale = System.IO.Directory.GetFiles("Engine", "None_927*");
            for (int i = 0; i < stale.Length; i++)
            {
                try
                {
                    System.IO.File.Delete(stale[i]);
                }
                catch (Exception error)
                {
                    Console.WriteLine("STALE_FILE_KEEP: " + stale[i] + " " + error.Message);
                }
            }
        }

        private static object GetFieldValue(object target, string name)
        {
            Type type = target.GetType();
            FieldInfo field = null;
            while (type != null && field == null)
            {
                field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                type = type.BaseType;
            }
            if (field == null)
            {
                throw new InvalidOperationException("field not found on any base type: " + name);
            }
            return field.GetValue(target);
        }

        private static ConcurrentQueue<Trade> Queue(Host host)
        {
            if (host.Server == null)
            {
                return null;
            }
            return (ConcurrentQueue<Trade>)GetFieldValue(host.Server, "_tradesToSend");
        }

        // Re-fetch every time: the trim replaces the list reference under the gate.
        private static List<Trade> Window(Host host)
        {
            return Window(host, SecurityName);
        }

        private static List<Trade> Window(Host host, string sec)
        {
            Security security = new Security();
            security.Name = sec;
            return host.Server.GetAllTradesToSecurity(security);
        }

        // Content check against the SEC0927 price encoding (ticks fromTick..toTick).
        private static bool ContentEquals(List<Trade> window, int fromTick, int toTick)
        {
            if (window == null || window.Count != toTick - fromTick + 1)
            {
                return false;
            }
            for (int i = 0; i < window.Count; i++)
            {
                if (window[i].Price != Price(fromTick + i))
                {
                    return false;
                }
            }
            return true;
        }

        // Detached snapshot: GetAllTradesToSecurity may hand out the live list reference.
        private static List<string> Snapshot(List<Trade> window)
        {
            List<string> keys = new List<string>();
            if (window == null)
            {
                return keys;
            }
            for (int i = 0; i < window.Count; i++)
            {
                keys.Add(window[i].Price.ToString() + "@" + window[i].Time.Ticks);
            }
            return keys;
        }

        private static bool SnapshotsEqual(List<string> a, List<string> b)
        {
            if (a == null || b == null || a.Count != b.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static string ContentText(List<Trade> window)
        {
            if (window == null)
            {
                return "null";
            }
            if (window.Count == 0)
            {
                return "0/-";
            }
            return window.Count + "/" + window[0].Price + ".." + window[window.Count - 1].Price;
        }

        private static string CountText(List<Trade> window)
        {
            return window == null ? "null" : window.Count.ToString();
        }

        private static string TailText(List<Trade> window)
        {
            if (window == null)
            {
                return "null";
            }
            return window.Count + "/" + (window.Count == 0 ? "-" : window[window.Count - 1].Price.ToString());
        }

        private static void AssertLogSilence(Host host)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < host.Sink.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(" | ");
                }
                sb.Append("[").Append(host.Sink[i].Type).Append("] ").Append(host.Sink[i].Text);
            }
            Check(host.Sink.Count == 0, "engine log silent (no swallowed exception)", sb.ToString());
        }

        // ---------- assertions ----------

        private static void Check(bool condition, string label, string observed)
        {
            if (condition)
            {
                Console.WriteLine("  ok   " + label);
            }
            else
            {
                _testFails++;
                Console.WriteLine("  FAIL " + label + " | observed=" + observed);
            }
        }

        private static void Run(string id, string spec, Action test)
        {
            _testFails = 0;
            Console.WriteLine();
            Console.WriteLine("[" + id + "] " + spec);
            string verdict;
            try
            {
                test();
                verdict = _testFails == 0 ? "PASS" : "FAIL";
            }
            catch (Exception error)
            {
                _testFails++;
                Console.WriteLine("  FAIL exception: " + error.GetType().Name + ": " + error.Message);
                Console.WriteLine(error.StackTrace);
                verdict = "FAIL";
            }
            if (verdict == "PASS" && id == "T6" && !_greenMode)
            {
                verdict = "SKIP";
            }
            if (_testFails != 0)
            {
                _failCount += _testFails;
            }
            Matrix.Add(id + " " + verdict + " fails=" + _testFails);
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
                            Console.WriteLine("WATCHDOG: closing modal dialog #" + className);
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

        // ---------- utilities ----------

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        // ---------- stub realization ----------

        // Only ServerType is read by the tested path (None -> ServerPermission null).
        // RaiseNewTrade drives the production event the handler is subscribed to in the setter.
        private sealed class StubRealization : IServerRealization
        {
            public ServerType ServerType { get { return OsEngine.Market.ServerType.None; } }

            public ServerConnectStatus ServerStatus { get; set; }

            public DateTime ServerTime { get; set; }

            public List<IServerParameter> ServerParameters { get; set; }

            public bool IsCompletelyDeleted { get; set; }

            public void Connect(WebProxy proxy)
            {
            }

            public void Dispose()
            {
            }

            public event Action ConnectEvent;

            public event Action DisconnectEvent;

            public event Action ForceCheckOrdersAfterReconnectEvent;

            public void GetSecurities()
            {
            }

            public event Action<List<Security>> SecurityEvent;

            public void SetLeverage(Security security, decimal leverage)
            {
            }

            public void GetPortfolios()
            {
            }

            public event Action<List<Portfolio>> PortfolioEvent;

            public void Subscribe(Security security)
            {
            }

            public bool SubscribeNews()
            {
                return false;
            }

            public event Action<News> NewsEvent;

            public event Action<MarketDepth> MarketDepthEvent;

            public event Action<Trade> NewTradesEvent;

            public event Action<Funding> FundingUpdateEvent;

            public event Action<SecurityVolumes> Volume24hUpdateEvent;

            public event Action<Order> MyOrderEvent;

            public event Action<MyTrade> MyTradeEvent;

            public event Action<string, LogMessageType> LogMessageEvent;

            public event Action<OptionMarketDataForConnector> AdditionalMarketDataEvent;

            public List<Candle> GetLastCandleHistory(Security security, TimeFrameBuilder timeFrameBuilder, int candleCount)
            {
                return null;
            }

            public List<Candle> GetCandleDataToSecurity(Security security, TimeFrameBuilder timeFrameBuilder,
                DateTime startTime, DateTime endTime, DateTime actualTime)
            {
                return null;
            }

            public List<Trade> GetTickDataToSecurity(Security security, DateTime startTime, DateTime endTime, DateTime actualTime)
            {
                return null;
            }

            public void SendOrder(Order order)
            {
            }

            public void ChangeOrderPrice(Order order, decimal newPrice)
            {
            }

            public bool CancelOrder(Order order)
            {
                return false;
            }

            public void CancelAllOrders()
            {
            }

            public void CancelAllOrdersToSecurity(Security security)
            {
            }

            public void GetAllActivOrders()
            {
            }

            public OrderStateType GetOrderStatus(Order order)
            {
                return default(OrderStateType);
            }

            public List<Order> GetActiveOrders(int startIndex, int count)
            {
                return null;
            }

            public List<Order> GetHistoricalOrders(int startIndex, int count)
            {
                return null;
            }

            public void RaiseNewTrade(Trade trade)
            {
                Action<Trade> handler = NewTradesEvent;
                if (handler != null)
                {
                    handler(trade);
                }
            }
        }
    }
}
