// bug-0909 (BUG-0909) unit tests: AServer price-repeat gate must reject before live enqueue,
// TZ v1 + approve remarks (Reviews/review-20261204-032.md approve, mandatory remark 2).
// Defect origin: commit a679eadc90628e786e6304a9591c6025fab3f6b6 "Core optimization" moved
// _tradesToSend.Enqueue(trade) to the head of lock(_newTradesLocker) in
// AServer.ServerRealization_NewTradesEvent, above the out-of-order and repeat-price "return"
// gates; the gates then trim only _allTrades (history) while the live queue keeps duplicates.
// Host: GetUninitializedObject over a bare AServer subclass; engine fields injected by name
// (_needToUpdateOnlyTradesWithNewPrice, _needToLoadBidAskInTrades=false,
// _needToRemoveTradesFromMemory=false, _newTradesLocker, _tradesToSend, _allTrades,
// _newServerTime, _serverRealization stub); method invoked by name via reflection.
// Invariant is framed as session increments with trim disabled and tick-storage off, so the
// orthogonal trim-to-100 / non-trading-drop / tick-storage-restore paths cannot skew it.
// Mode "red": fixed-behavior oracles must fail on exactly T1,T6,T7 (approved RED matrix) and
// pass T2,T3,T4,T5,T8 (lock-in guards); exit 0 only on an exact matrix match.
// Mode "green": every oracle passes; run only against the fix build (not executed in RED stage).
// Local harness, never goes to PR.
// Exit: 0 = expected matrix for the active mode confirmed, 1 = mismatch, 3 = harness error.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.Entity;

namespace Bug0909TradesGateUnits
{
    internal static class Program
    {
        private static readonly HashSet<string> ExpectedRed = new HashSet<string> { "T1", "T6", "T7" };

        private static readonly string[] AllTests = { "T1", "T2", "T3", "T4", "T5", "T6", "T7", "T8" };

        private static readonly List<string> Matrix = new List<string>();

        private static bool _greenMode;

        private static int _failCount;

        private static int _testFails;

        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "red";
            if (mode != "red" && mode != "green")
            {
                Console.WriteLine("USAGE: Bug0909TradesGateUnits.exe [red|green]");
                return 3;
            }
            _greenMode = mode == "green";

            Console.WriteLine("== bug-0909 trades-gate units | MODE=" + mode.ToUpperInvariant() + " ==");

            try
            {
                Run("T1", "RED core: gate=true, SEC@100 then repeat@100 -> duplicate is in neither live queue nor history", T1);
                Run("T2", "guard: gate=true, new price 101 -> live +1 and history +1, order kept", T2);
                Run("T3", "guard: gate=false, repeat@100 accepted -> live +1 and history +1", T3);
                Run("T4", "guard: gate=true, first tick of a fresh instrument -> enqueue + storage created", T4);
                Run("T5", "guard: alternating A(reject)/B(new price) -> per-instrument history isolation", T5);
                Run("T6", "RED stream: 100,100,101,101,102 gate=true -> live==history==[100,101,102], session increments equal", T6);
                Run("T7", "RED pin: out-of-order new-price trade rejected from live and history", T7);
                Run("T8", "guard: ServerTime advances even on the rejected repeat", T8);
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS ERROR: " + error);
                return 3;
            }

            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0909 " + mode + ", base origin/master @3a0090d) ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }

            bool matrixMatches = MatrixMatchesExpectation();
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + matrixMatches);
            Console.WriteLine("FAILS=" + _failCount);
            if (!matrixMatches)
            {
                return 1;
            }
            return _failCount == 0 ? 0 : (_greenMode ? 1 : 0);
        }

        private static bool MatrixMatchesExpectation()
        {
            foreach (string row in Matrix)
            {
                string[] parts = row.Split(' ');
                string id = parts[0];
                string verdict = parts[1];
                bool expectedFail = !_greenMode && ExpectedRed.Contains(id);
                if (expectedFail != (verdict == "FAIL"))
                {
                    return false;
                }
            }
            return Matrix.Count == AllTests.Length;
        }

        // ---------- fixtures ----------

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

        // Bare AServer subclass; only needed so GetUninitializedObject gets a concrete type.
        private sealed class TestableServer : AServer
        {
        }

        // Realization stub: the ServerTime setter writes ServerRealization.ServerTime,
        // everything else stays untouched by the tested path.
        private sealed class StubRealization : IServerRealization
        {
            public ServerType ServerType { get { return default(ServerType); } }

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
        }

        private static void SetField(object target, string name, object value)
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
            field.SetValue(target, value);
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

        private static ServerParameterBool MakeParam(string name, bool value)
        {
            return new ServerParameterBool { Name = name, Value = value };
        }

        private static DateTime Tm(int minute)
        {
            return new DateTime(2026, 12, 4, 10, 0, 0).AddMinutes(minute);
        }

        private sealed class Host
        {
            public TestableServer Server;

            public List<LogEntry> Sink = new List<LogEntry>();

            public MethodInfo Method;
        }

        // Fresh uninitialized AServer host; session increments are counted from zero,
        // trim disabled and tick-storage off per approve remark 2.
        private static Host NewHost(bool gate)
        {
            Host host = new Host();
            TestableServer server = (TestableServer)RuntimeHelpers.GetUninitializedObject(typeof(TestableServer));
            server.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                host.Sink.Add(new LogEntry(message, type));
            };
            SetField(server, "_newTradesLocker", new object());
            SetField(server, "_tradesToSend", new ConcurrentQueue<Trade>());
            SetField(server, "_allTrades", null);
            SetField(server, "_needToLoadBidAskInTrades", MakeParam("Bug0909BidAsk", false));
            SetField(server, "_needToRemoveTradesFromMemory", MakeParam("Bug0909Trim", false));
            SetField(server, "_needToUpdateOnlyTradesWithNewPrice", MakeParam("Bug0909Gate", gate));
            SetField(server, "_newServerTime", new ConcurrentQueue<DateTime>());
            SetField(server, "_serverRealization", new StubRealization());
            host.Server = server;

            MethodInfo method = typeof(AServer).GetMethod(
                "ServerRealization_NewTradesEvent", BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null)
            {
                throw new InvalidOperationException("ServerRealization_NewTradesEvent not found on AServer");
            }
            host.Method = method;
            return host;
        }

        private static void Feed(Host host, string security, decimal price, int minute)
        {
            Trade trade = new Trade();
            trade.SecurityNameCode = security;
            trade.Price = price;
            trade.Time = Tm(minute);
            trade.Volume = 1m;
            trade.MicroSeconds = minute * 1000;
            host.Method.Invoke(host.Server, new object[] { trade });
        }

        private static Trade[] QueueSnapshot(Host host)
        {
            ConcurrentQueue<Trade> queue = (ConcurrentQueue<Trade>)GetFieldValue(host.Server, "_tradesToSend");
            return queue.ToArray();
        }

        private static int QueueCount(Host host)
        {
            return QueueSnapshot(host).Length;
        }

        private static List<string> QueuePrices(Host host)
        {
            return QueueSnapshot(host).Select(trade => trade.Price.ToString()).ToList();
        }

        private static int HistoryCount(Host host)
        {
            List<Trade>[] allTrades = (List<Trade>[])GetFieldValue(host.Server, "_allTrades");
            if (allTrades == null)
            {
                return 0;
            }
            return allTrades.Sum(list => list == null ? 0 : list.Count);
        }

        private static List<string> HistoryPrices(Host host, string security)
        {
            List<Trade>[] allTrades = (List<Trade>[])GetFieldValue(host.Server, "_allTrades");
            if (allTrades == null)
            {
                return new List<string>();
            }
            List<Trade> list = allTrades.FirstOrDefault(
                storage => storage != null && storage.Count > 0 && storage[0].SecurityNameCode == security);
            if (list == null)
            {
                return new List<string>();
            }
            return list.Select(trade => trade.Price.ToString()).ToList();
        }

        private static List<string> HistoryPricesAll(Host host)
        {
            List<Trade>[] allTrades = (List<Trade>[])GetFieldValue(host.Server, "_allTrades");
            if (allTrades == null)
            {
                return new List<string>();
            }
            return allTrades.Where(storage => storage != null).SelectMany(storage => storage)
                .Select(trade => trade.Price.ToString()).ToList();
        }

        // The tested method has its own try/catch -> engine log lines would hide harness wiring
        // or engine-internal errors as silent test vacuity; every test pins the silence.
        private static void AssertLogSilence(Host host)
        {
            Check(host.Sink.Count == 0, "engine log silent (no swallowed exception)",
                string.Join(" | ", host.Sink.Select(entry => "[" + entry.Type + "] " + entry.Text)));
        }

        // Session-increment invariant per approve remark 2: every trade added to history this
        // session was delivered to live and in the same order (trim off, tick-storage off).
        private static void AssertLiveEqualsHistory(Host host)
        {
            Check(QueueCount(host) == HistoryCount(host),
                "session increment: live count == history count",
                QueueCount(host) + " vs " + HistoryCount(host));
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
            try
            {
                test();
            }
            catch (Exception error)
            {
                _testFails++;
                Console.WriteLine("  FAIL exception: " + error.GetType().Name + ": " + error.Message);
                Console.WriteLine(error.StackTrace);
            }
            string verdict = _testFails == 0 ? "PASS" : "FAIL";
            if (_testFails != 0)
            {
                _failCount += _testFails;
            }
            Matrix.Add(id + " " + verdict + " fails=" + _testFails);
        }

        // ---------- tests ----------

        // T1 (RED core). gate=true, repeat price: fixed behavior keeps the duplicate out of
        // both live queue and history. On master the duplicate is enqueued above the gates.
        private static void T1()
        {
            Host host = NewHost(true);
            Feed(host, "SEC", 100m, 0);
            Feed(host, "SEC", 100m, 1);
            AssertLogSilence(host);
            Check(QueueCount(host) == 1, "duplicate repeat is not enqueued to live", QueueCount(host).ToString());
            Check(HistoryCount(host) == 1, "duplicate repeat is not in history", HistoryCount(host).ToString());
            AssertLiveEqualsHistory(host);
        }

        // T2 (lock-in guard). New price passes both live and history unchanged by the fix.
        private static void T2()
        {
            Host host = NewHost(true);
            Feed(host, "SEC", 100m, 0);
            Feed(host, "SEC", 101m, 1);
            AssertLogSilence(host);
            Check(QueueCount(host) == 2, "new price enqueued", QueueCount(host).ToString());
            Check(HistoryCount(host) == 2, "new price in history", HistoryCount(host).ToString());
            Check(string.Join(",", QueuePrices(host)) == "100,101", "live order kept", string.Join(",", QueuePrices(host)));
            AssertLiveEqualsHistory(host);
        }

        // T3 (lock-in guard). gate=false keeps repeats in live and history.
        private static void T3()
        {
            Host host = NewHost(false);
            Feed(host, "SEC", 100m, 0);
            Feed(host, "SEC", 100m, 1);
            AssertLogSilence(host);
            Check(QueueCount(host) == 2, "gate=false keeps repeat in live", QueueCount(host).ToString());
            Check(HistoryCount(host) == 2, "gate=false keeps repeat in history", HistoryCount(host).ToString());
            AssertLiveEqualsHistory(host);
        }

        // T4 (lock-in guard). First tick of a fresh instrument (_allTrades == null branch)
        // reaches live and creates the storage.
        private static void T4()
        {
            Host host = NewHost(true);
            Feed(host, "AAA", 7m, 0);
            AssertLogSilence(host);
            Check(QueueCount(host) == 1, "first tick enqueued", QueueCount(host).ToString());
            Check(HistoryCount(host) == 1, "first tick in history", HistoryCount(host).ToString());
            Check(string.Join(",", HistoryPrices(host, "AAA")) == "7", "storage created for AAA",
                string.Join(",", HistoryPrices(host, "AAA")));
            AssertLiveEqualsHistory(host);
        }

        // T5 (lock-in guard, history side). Per-instrument isolation: rejected A repeat must
        // not block B's new price. Holds on master too (history filter unchanged since 2023).
        private static void T5()
        {
            Host host = NewHost(true);
            Feed(host, "A", 100m, 0);
            Feed(host, "B", 100m, 1);
            Feed(host, "A", 100m, 2);
            Feed(host, "B", 101m, 3);
            AssertLogSilence(host);
            Check(string.Join(",", HistoryPrices(host, "A")) == "100", "A keeps one trade",
                string.Join(",", HistoryPrices(host, "A")));
            Check(string.Join(",", HistoryPrices(host, "B")) == "100,101", "B isolation: reject of A did not block B",
                string.Join(",", HistoryPrices(host, "B")));
            Check(HistoryCount(host) == 3, "history session increment is 3", HistoryCount(host).ToString());
        }

        // T6 (RED core, approved matrix). Stream 100,100,101,101,102 under gate=true: fixed
        // behavior delivers exactly the 3 accepted trades to live, order equal to history.
        // On master the live queue holds all 5.
        private static void T6()
        {
            Host host = NewHost(true);
            Feed(host, "SEC", 100m, 0);
            Feed(host, "SEC", 100m, 1);
            Feed(host, "SEC", 101m, 2);
            Feed(host, "SEC", 101m, 3);
            Feed(host, "SEC", 102m, 4);
            AssertLogSilence(host);
            Check(QueueCount(host) == 3, "live drained count == 3 accepted", QueueCount(host).ToString());
            Check(string.Join(",", QueuePrices(host)) == "100,101,102", "live price order == [100,101,102]",
                string.Join(",", QueuePrices(host)));
            Check(string.Join(",", HistoryPricesAll(host)) == "100,101,102", "history order == [100,101,102]",
                string.Join(",", HistoryPricesAll(host)));
            AssertLiveEqualsHistory(host);
        }

        // T7 (RED pin, pre-regression). Out-of-order trade (earlier time, new price) must be
        // absent from both live and history after the fix. On master it is enqueued first and
        // only then dropped by the out-of-order gate.
        private static void T7()
        {
            Host host = NewHost(true);
            Feed(host, "A", 100m, 10);
            Feed(host, "A", 101m, 9);
            AssertLogSilence(host);
            Check(QueueCount(host) == 1, "out-of-order trade is not enqueued", QueueCount(host).ToString());
            Check(HistoryCount(host) == 1, "out-of-order trade is not in history", HistoryCount(host).ToString());
            AssertLiveEqualsHistory(host);
        }

        // T8 (lock-in guard). ServerTime is assigned before the gates, so even a rejected
        // repeat advances it (Label95 wording unaffected; pre-fix and post-fix behavior equal).
        private static void T8()
        {
            Host host = NewHost(true);
            Feed(host, "A", 100m, 0);
            Check(host.Server.ServerTime == Tm(0), "ServerTime advanced by accepted trade",
                host.Server.ServerTime.ToString("s"));
            Feed(host, "A", 100m, 1);
            Check(host.Server.ServerTime == Tm(1), "ServerTime advanced even by rejected repeat",
                host.Server.ServerTime.ToString("s"));
            AssertLogSilence(host);
        }
    }
}
