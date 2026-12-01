// NMG OsEngine | BUG-0807 / bug-0805 | P805StopPin — A/B юнит-пины UNSPECIFIED на стоп-статусах TInvest
// База A/B: fix/bug-0800@3ba8441 (стек, без прод-кода фиксов 1a/1b/S3) — RED ожидаем на R1 и R5.
// GREEN ожидаем на fix/bug-0805 после правок 1a+1b+S3 по ТЗ (review-20261201-017, итерация 2).
// Seam = P800StreamReplica: public AsyncServerStreamingCall<T>(IAsyncStreamReader<T>,...) + fake reader,
// один payload oneof stop_order_state (orders.proto :319); стрим-пины идут через живой
// OrderStateMessageReader (:5566) и ProcessStopOrderStateFromStream (:5950), без сети и Connect().
// Матрица (ТЗ bug-0805, «Живой контур»):
//   R1 стрим UNSPECIFIED своего стопа -> MyOrderEvent=0, стоп ОСТАЛСЯ в _activeStopOrders,
//      _stopOrderNumbers цел, форензик-пара (лог со маркером UNSPECIFIED есть / события нет).
//      На базе RED: выталкивание (:6022-6024) + безусловный Invoke (:6066), State=None в ядро.
//   R2 no-over-block ACTIVE: 1 событие Active, стоп жив (GREEN на обеих базах).
//   R3 no-over-block CANCELED: 1 событие Cancel, легитимное вытеснение + чистка _stopOrderNumbers (both).
//   R4 чужой стоп UNSPECIFIED: молчание, без исключения, реестры целы (both).
//   R5 история GetHistoricalStopOrders: UNSPECIFIED-строки нет (S3 continue), легитимные CANCELED/EXECUTED
//      строки на месте, ACTIVE фильтрован (BC = форма выдачи). На базе RED (None-строка + count 3).
//   R6 characterization: S2 GetStopOrderStatus fail-closed (UNSPECIFIED -> return None, эмиссия 0,
//      состояние не мутируется) + контракт хелпера: Unknown(999)/ALL/Unspecified -> None-sentinel,
//      таблица не деградирует (both).
//   R7 Executed-регрессстраховка: ветка :6056-6062 жива — Enqueue в _stopOrderExecutions, return без
//      безусловного Invoke; живой reader после refetch-ошибки испускает Cancel (:6117) — 1 событие,
//      _stopOrderNumbers не тронут (both, characterization асинхронного пути).
//   R8 ALL=1 characterization (зеркало S2.C8): guard скоуплен на UNSPECIFIED, поэтому ALL=1 сохраняет
//      поведение базы: 1 событие State=None + вытеснение. GREEN на обеих базах, ПЕРЕВОРОТ запрещён
//      без отдельного решения (расширение guard'а на ALL = смена контракта).
//   R9 (блокер вердикта covered) fallback guard: стоп только в _stopOrderNumbers; UNSPECIFIED ->
//      0 событий + форензик-маркер + номер цел; в том же стенде ALL(1) -> РОВНО 1 событие None.
//      На базе RED (безусловный Invoke :6066), GREEN на фиксе (guard :6048 после fallback).
//   R10 секвенция UNSPECIFIED -> CANCELED: залипания нет, ровно 1 событие Cancel + чистка.
//      На базе RED (None+Cancel = 2 события), GREEN на фиксе.
//   R11 Unknown(999) сквозным путём: characterization база==фикс (guard строго ==Unspecified).
// Exit codes: 0 = GREEN (все пины прошли), 1 = RED, 2 = ошибка стенда/таймаут.
// Маркерный контракт R1.log_skip_marker: прод-код фикса ОБЯЗАН залоировать skip строкой, содержащей
// подстроку "UNSPECIFIED" и NumberMarket стопа (LogOrderInFullLog(order, "...UNSPECIFIED...")).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market.Servers;
using OsEngine.Market.Servers.TInvest;
using Tinkoff.InvestApi.V1;
using Order = OsEngine.Entity.Order;
using Security = OsEngine.Entity.Security;
using Type = System.Type;

internal static class P805StopPin
{
    private const string TestAccount = "portfolio-XXXX";
    private const string TestUid = "uid-0805";

    private static int _checks;
    private static readonly List<string> Failures = new List<string>();

    // ---------- fake stream (seam P800StreamReplica) ----------

    private sealed class FakeReader : IAsyncStreamReader<OrderStateStreamResponse>
    {
        public readonly Queue<OrderStateStreamResponse> Queue = new Queue<OrderStateStreamResponse>();
        public readonly object Locker = new object();
        public int MoveNextCount;

        public OrderStateStreamResponse Current { get; private set; }

        public void Push(OrderStateStreamResponse response)
        {
            lock (Locker)
            {
                Queue.Enqueue(response);
            }
        }

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            lock (Locker)
            {
                MoveNextCount++;
                if (Queue.Count > 0)
                {
                    Current = Queue.Dequeue();
                    return Task.FromResult(true);
                }
            }
            Thread.Sleep(2);
            return Task.FromResult(false);
        }
    }

    // ---------- routing CallInvoker (fake unary, precedent T3) ----------

    private sealed class Box
    {
        public readonly object Value;

        public Box(object value)
        {
            Value = value;
        }
    }

    private sealed class RoutingInvoker : CallInvoker
    {
        private readonly Func<string, Box> _handler;

        public RoutingInvoker(Func<string, Box> handler)
        {
            _handler = handler;
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options, TRequest request)
        {
            Box box = _handler(method.Name);
            if (box == null)
            {
                throw new NotImplementedException(method.FullName);
            }

            return (TResponse)box.Value;
        }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options, TRequest request)
            => throw new NotImplementedException(method.FullName);

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options)
            => throw new NotImplementedException(method.FullName);

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options, TRequest request)
            => throw new NotImplementedException(method.FullName);

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options)
            => throw new NotImplementedException(method.FullName);
    }

    // ---------- rig: fresh server + injected fake stream + live reader ----------

    private sealed class Rig
    {
        public TInvestServerRealization Server;
        public FakeReader Reader;
        public readonly List<Order> Events = new List<Order>();
        public readonly List<string> Logs = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public volatile bool Ended;
    }

    private static Rig NewStreamRig(TInvestServerRealization server, FakeReader reader)
    {
        Rig rig = new Rig();
        rig.Server = server;
        rig.Reader = reader;

        server.LogMessageEvent += (string message, LogMessageType type) =>
        {
            string head = message.Length > 2000 ? message.Substring(0, 2000) : message;
            lock (rig.Logs)
            {
                rig.Logs.Add(type + "|" + head.Replace("\n", " | "));
                if (type == LogMessageType.Error
                    && !head.Contains("GetPortfolioRecursion")
                    && !head.Contains("GetOrderRecursion"))
                {
                    // фоновый NRE connect-пайплайна на неинициализированном клиенте (SideTradeCounter/
                    // portfolio-рекурсия, триггер ServerStatus=Connect) — артефакт headless-стенда,
                    // не путь бага; игнор явный и поименованный. Остальные Error считаются.
                    rig.Errors.Add(head);
                }
            }
        };
        server.MyOrderEvent += (Order order) =>
        {
            lock (rig.Events)
            {
                rig.Events.Add(order);
            }
        };

        SeedCommon(server);
        Field(server, "_fullLog").SetValue(server, true); // форензик-пара требует LogOrderInFullLog
        Field(server, "_gRpcMetadata").SetValue(server, new Metadata());
        // neutralize reconnect: cooldown makes TryReconnectOrdersStream (:3057) return false
        Field(server, "_lastTryReconnectOrdersStream").SetValue(server, DateTime.Now);
        Field(server, "_lastMyOrderStateDataTime").SetValue(server, DateTime.UtcNow);

        AsyncServerStreamingCall<OrderStateStreamResponse> call = new AsyncServerStreamingCall<OrderStateStreamResponse>(
            reader,
            Task.FromResult(new Metadata()),
            () => default(Status),
            () => new Metadata(),
            () => { });
        Field(server, "_myOrderStateDataStream").SetValue(server, call);

        server.ServerStatus = ServerConnectStatus.Connect;

        Thread statusKeeper = new Thread(() =>
        {
            // unrelated background state resets ServerStatus; keep the reader gate (:5574) satisfied
            while (!rig.Ended)
            {
                server.ServerStatus = ServerConnectStatus.Connect;
                Thread.Sleep(50);
            }
        });
        statusKeeper.IsBackground = true;
        statusKeeper.Start();

        Thread handler = new Thread(() =>
        {
            MethodInfo mi = typeof(TInvestServerRealization).GetMethod("OrderStateMessageReader",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (mi == null)
            {
                Console.WriteLine("[FATAL] OrderStateMessageReader not found");
                Environment.Exit(2);
            }
            try
            {
                mi.Invoke(server, new object[0]);
            }
            catch (Exception error)
            {
                Console.WriteLine("[FATAL] handler crashed: " + error);
                Environment.Exit(2);
            }
        });
        handler.IsBackground = true;
        handler.Start();

        return rig;
    }

    private static void SeedCommon(TInvestServerRealization server)
    {
        Security sec = new Security();
        sec.Name = "RMO-0805";
        sec.NameClass = "Stock RUB";
        sec.SecurityType = SecurityType.Stock;

        ((Dictionary<string, Security>)Field(server, "_securitiesDictionary").GetValue(server))[TestUid] = sec;
        ((List<Security>)Field(server, "_securities").GetValue(server)).Add(sec);
    }

    // R9: стоп ТОЛЬКО в _stopOrderNumbers (нет в _activeStopOrders) — fallback-ветка :6030-6040.
    // Сид одного реестра: R1 (оба реестра) её не различает с «guard только в активной ветке».
    private static void SeedStopNumberOnly(TInvestServerRealization server, string stopId, int numberUser)
    {
        ((Dictionary<string, int>)Field(server, "_stopOrderNumbers").GetValue(server))[stopId] = numberUser;
    }

    private static void SeedOurStop(TInvestServerRealization server, string stopId, int numberUser)
    {
        Order stop = new Order();
        stop.NumberMarket = stopId;
        stop.NumberUser = numberUser;
        stop.SecurityNameCode = "RMO-0805";
        stop.PortfolioNumber = TestAccount;
        stop.State = OrderStateType.Active;
        stop.Price = 100m;
        stop.StopPrice = 99m;
        stop.Volume = 1m;
        ((List<Order>)Field(server, "_activeStopOrders").GetValue(server)).Add(stop);
        ((Dictionary<string, int>)Field(server, "_stopOrderNumbers").GetValue(server))[stopId] = numberUser;
    }

    // ---------- protobuf builders ----------

    private static MoneyValue Mv(decimal value)
    {
        return new MoneyValue { Units = (long)value };
    }

    private static OrderStateStreamResponse MakeStopEvent(string stopId, StopOrderStatusOption status)
    {
        OrderStateStreamResponse.Types.StopOrderState state = new OrderStateStreamResponse.Types.StopOrderState();
        state.StopOrderId = stopId;
        state.AccountId = TestAccount;
        state.InstrumentUid = TestUid;
        state.Status = status;
        state.Direction = OrderDirection.Sell;
        state.OrderType = OrderType.Limit;
        state.Price = Mv(100m);
        state.StopPrice = Mv(99m);
        state.CreatedAt = Timestamp.FromDateTime(DateTime.UtcNow);
        OrderStateStreamResponse response = new OrderStateStreamResponse();
        response.StopOrderState = state;
        return response;
    }

    private static StopOrder MakeHistoryStop(string stopId, StopOrderStatusOption status, string childOrderId)
    {
        StopOrder stop = new StopOrder();
        stop.StopOrderId = stopId;
        stop.InstrumentUid = TestUid;
        stop.Status = status;
        stop.Direction = StopOrderDirection.Sell;
        stop.ExchangeOrderType = ExchangeOrderType.Limit;
        stop.LotsRequested = 1;
        stop.Price = Mv(100m);
        stop.StopPrice = Mv(99m);
        stop.CreateDate = Timestamp.FromDateTime(DateTime.UtcNow);
        stop.ExpirationTime = Timestamp.FromDateTime(DateTime.UtcNow);
        if (childOrderId != null)
        {
            stop.ExchangeOrderId = childOrderId;
            stop.ActivationDateTime = Timestamp.FromDateTime(DateTime.UtcNow);
        }
        return stop;
    }

    // ---------- reflection helpers ----------

    private static FieldInfo Field(object target, string name)
    {
        Type t = target.GetType();
        while (t != null)
        {
            FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f != null)
            {
                return f;
            }
            t = t.BaseType;
        }
        throw new InvalidOperationException("field '" + name + "' not found on " + target.GetType().Name);
    }

    private static MethodInfo FindMethod(string name, int paramCount)
    {
        MethodInfo found = null;
        foreach (MethodInfo mi in typeof(TInvestServerRealization).GetMethods(
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (mi.Name == name && mi.GetParameters().Length == paramCount)
            {
                found = mi;
            }
        }
        return found;
    }

    private static List<Order> StopEvents(Rig rig, string stopId)
    {
        List<Order> result = new List<Order>();
        lock (rig.Events)
        {
            foreach (Order o in rig.Events)
            {
                if (o.NumberMarket == stopId)
                {
                    result.Add(o);
                }
            }
        }
        return result;
    }

    private static bool HasStopInActive(TInvestServerRealization server, string stopId)
    {
        List<Order> active = (List<Order>)Field(server, "_activeStopOrders").GetValue(server);
        lock (Field(server, "_stopOrdersLocker").GetValue(server))
        {
            foreach (Order o in active)
            {
                if (o.NumberMarket == stopId)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool HasStopNumber(TInvestServerRealization server, string stopId)
    {
        Dictionary<string, int> numbers = (Dictionary<string, int>)Field(server, "_stopOrderNumbers").GetValue(server);
        lock (Field(server, "_orderNumbersLocker").GetValue(server))
        {
            return numbers.ContainsKey(stopId);
        }
    }

    private static bool LogHasMarker(Rig rig, string stopId, string marker)
    {
        lock (rig.Logs)
        {
            foreach (string line in rig.Logs)
            {
                if (line.IndexOf(stopId, StringComparison.Ordinal) >= 0
                    && line.IndexOf(marker, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static int ExecutionsCount(TInvestServerRealization server)
    {
        object queue = Field(server, "_stopOrderExecutions").GetValue(server);
        PropertyInfo count = queue.GetType().GetProperty("Count");
        return (int)count.GetValue(queue, null);
    }

    // ---------- harness plumbing ----------

    private static void Check(string name, bool ok, string observed, string expected)
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine("PASS  " + name);
            return;
        }
        Failures.Add(name);
        Console.WriteLine("FAIL  " + name + " :: observed: " + observed + " | expected: " + expected);
    }

    // Диагностика RED-фазы: полный дамп логов коннектора рига + событий/очереди — чтобы
    // «загадочные» Error/Cancel-события были атрибутированы по месту, а не по догадкам.
    private static void DumpRig(Rig rig)
    {
        lock (rig.Logs)
        {
            foreach (string line in rig.Logs)
            {
                Console.WriteLine("  [dump] " + line);
            }
        }
        lock (rig.Events)
        {
            foreach (Order o in rig.Events)
            {
                Console.WriteLine("  [dump-event] id=" + o.NumberMarket + " NumberUser=" + o.NumberUser
                    + " State=" + o.State + " Price=" + o.Price + " Volume=" + o.Volume
                    + " TimeCallBack=" + o.TimeCallBack.ToString("O"));
            }
        }
        int queueCount = ExecutionsCount(rig.Server);
        Console.WriteLine("  [dump-queue] _stopOrderExecutions.Count=" + queueCount);
    }

    private static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }
            Thread.Sleep(10);
        }
        return condition();
    }

    private static bool PushAndWait(Rig rig, OrderStateStreamResponse response, int timeoutMs)
    {
        rig.Reader.Push(response);
        return WaitFor(() => rig.Reader.Queue.Count == 0, timeoutMs);
    }

    private static string DescribeEvents(Rig rig, string stopId)
    {
        List<Order> events = StopEvents(rig, stopId);
        if (events.Count == 0)
        {
            return "events=0";
        }
        string s = "events=" + events.Count;
        foreach (Order o in events)
        {
            s += " State=" + o.State;
        }
        return s;
    }

    // ---------- pins ----------

    // R1: stream UNSPECIFIED our stop — expectation = FIXED branch. RED on base by construction:
    // base выталкивает живой стоп (:6022-6024) и безусловно испускает State=None (:6066).
    private static void RunR1()
    {
        Console.WriteLine("--- R1 стрим UNSPECIFIED своего стопа: skip+keep+форензик (expectation = fixed) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r1", 9101);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r1", StopOrderStatusOption.StopOrderStatusUnspecified), 8000);
        Check("R1.consumed", consumed, "queue drained=" + consumed, "stop_order_state event consumed by reader");

        bool emitted = WaitFor(() => StopEvents(rig, "stop-0805-r1").Count > 0, 2000);
        Thread.Sleep(300); // grace: Remove/cleanup happen synchronously with processing
        Check("R1.no_event", emitted == false, DescribeEvents(rig, "stop-0805-r1") + " (base emits State=None)",
            "UNSPECIFIED -> MyOrderEvent=0 (transient skip, guard до мутаций)");
        Check("R1.stop_kept", HasStopInActive(server, "stop-0805-r1"),
            "_activeStopOrders kept=" + HasStopInActive(server, "stop-0805-r1"),
            "живой стоп НЕ вытеснен (Remove под условием, 1a)");
        Check("R1.numbers_intact", HasStopNumber(server, "stop-0805-r1"),
            "_stopOrderNumbers kept=" + HasStopNumber(server, "stop-0805-r1"), "реестр номерации цел");
        Check("R1.log_skip_marker", LogHasMarker(rig, "stop-0805-r1", "UNSPECIFIED"),
            "log line with NumberMarket + 'UNSPECIFIED' present=" + LogHasMarker(rig, "stop-0805-r1", "UNSPECIFIED"),
            "форензик до skip (маркерный контракт 1b)");
        lock (rig.Logs)
        {
            Check("R1.no_error_logs", rig.Errors.Count == 0, "errors=" + rig.Errors.Count, "без исключения в пути");
        }
        DumpRig(rig);
        rig.Ended = true;
    }

    // R2: no-over-block ACTIVE (characterization, GREEN on both).
    private static void RunR2()
    {
        Console.WriteLine("--- R2 ACTIVE не блокируется: 1 событие Active (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r2", 9102);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r2", StopOrderStatusOption.StopOrderStatusActive), 8000);
        Check("R2.consumed", consumed, "queue drained=" + consumed, "event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r2").Count >= 1, 3000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r2");
        Check("R2.active_event", got && events[0].State == OrderStateType.Active,
            DescribeEvents(rig, "stop-0805-r2"), "ACTIVE -> 1 событие State=Active");
        Check("R2.active_count1", events.Count == 1, DescribeEvents(rig, "stop-0805-r2"), "ровно одно событие");
        Check("R2.stop_kept", HasStopInActive(server, "stop-0805-r2"), "kept=" + HasStopInActive(server, "stop-0805-r2"),
            "Active не вытесняет");
        rig.Ended = true;
    }

    // R3: no-over-block CANCELED — легитимная ветка Cancel жива и на базе, и на фиксе.
    private static void RunR3()
    {
        Console.WriteLine("--- R3 CANCELED: 1 событие Cancel + легитимная чистка (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r3", 9103);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r3", StopOrderStatusOption.StopOrderStatusCanceled), 8000);
        Check("R3.consumed", consumed, "queue drained=" + consumed, "event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r3").Count >= 1, 3000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r3");
        Check("R3.cancel_event", got && events[0].State == OrderStateType.Cancel,
            DescribeEvents(rig, "stop-0805-r3"), "CANCELED -> 1 событие State=Cancel");
        Check("R3.stop_evicted", HasStopInActive(server, "stop-0805-r3") == false,
            "kept=" + HasStopInActive(server, "stop-0805-r3"), "легитимное вытеснение из _activeStopOrders сохранено");
        Check("R3.numbers_cleaned", HasStopNumber(server, "stop-0805-r3") == false,
            "kept=" + HasStopNumber(server, "stop-0805-r3"), "_stopOrderNumbers cleaned (:6050-6053)");
        rig.Ended = true;
    }

    // R4: чужой стоп (нет ни в одном реестре) с UNSPECIFIED — молчание и без исключения.
    private static void RunR4()
    {
        Console.WriteLine("--- R4 чужой стоп UNSPECIFIED: молчание (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r4-ours", 9104);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r4-foreign", StopOrderStatusOption.StopOrderStatusUnspecified), 8000);
        Check("R4.consumed", consumed, "queue drained=" + consumed, "event consumed");
        Thread.Sleep(600); // absence wait
        Check("R4.silent", StopEvents(rig, "stop-0805-r4-foreign").Count == 0,
            DescribeEvents(rig, "stop-0805-r4-foreign"), "чужой стоп -> эмиссии нет");
        Check("R4.ours_untouched", HasStopInActive(server, "stop-0805-r4-ours")
                && ((List<Order>)Field(server, "_activeStopOrders").GetValue(server)).Count == 1,
            "active count=" + ((List<Order>)Field(server, "_activeStopOrders").GetValue(server)).Count,
            "наш стоп не затронут");
        lock (rig.Logs)
        {
            Check("R4.no_error_logs", rig.Errors.Count == 0, "errors=" + rig.Errors.Count, "без исключения");
        }
        DumpRig(rig);
        rig.Ended = true;
    }

    // R5: история GetHistoricalStopOrders — row_skip для UNSPECIFIED (S3 continue), BC = форма выдачи.
    // RED на базе: None-строка попадает в выдачу (NumberUser резолвится -> :8440 continue не спасает).
    private static void RunR5()
    {
        Console.WriteLine("--- R5 история: UNSPECIFIED-строки нет, легитимные на месте (expectation = fixed) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        SeedCommon(server);

        GetStopOrdersResponse response = new GetStopOrdersResponse();
        response.StopOrders.Add(MakeHistoryStop("stop-0805-h-u", StopOrderStatusOption.StopOrderStatusUnspecified, null));
        response.StopOrders.Add(MakeHistoryStop("stop-0805-h-c", StopOrderStatusOption.StopOrderStatusCanceled, null));
        response.StopOrders.Add(MakeHistoryStop("stop-0805-h-e", StopOrderStatusOption.StopOrderStatusExecuted, "child-e-0805"));
        response.StopOrders.Add(MakeHistoryStop("stop-0805-h-a", StopOrderStatusOption.StopOrderStatusActive, null));
        response.StopOrders.Add(MakeHistoryStop("stop-0805-h-x", StopOrderStatusOption.StopOrderStatusExpired, null));

        Field(server, "_stopOrdersClient").SetValue(server, new StopOrdersService.StopOrdersServiceClient(
            new RoutingInvoker(name => name == "GetStopOrders" ? new Box(response) : null)));
        Field(server, "_gRpcMetadata").SetValue(server, new Metadata());
        Field(server, "_myPortfolios").SetValue(server, new List<Portfolio> { new Portfolio { Number = TestAccount } });

        Dictionary<string, int> numbers = (Dictionary<string, int>)Field(server, "_stopOrderNumbers").GetValue(server);
        numbers["stop-0805-h-u"] = 9501;
        numbers["stop-0805-h-c"] = 9502;
        numbers["stop-0805-h-e"] = 9503;
        numbers["stop-0805-h-a"] = 9504;
        numbers["stop-0805-h-x"] = 9505;

        MethodInfo hist = FindMethod("GetHistoricalStopOrders", 0);
        if (hist == null)
        {
            Check("R5.method", false, "method not found", "private List<Order> GetHistoricalStopOrders()");
            return;
        }

        List<Order> rows = (List<Order>)hist.Invoke(server, new object[0]);
        Check("R5.call", rows != null, rows == null ? "null" : "rows=" + rows.Count, "список не null");
        if (rows == null)
        {
            return;
        }

        bool noneRow = false;
        Order rowCancelled = null;
        Order rowExecuted = null;
        bool activeRow = false;
        Order rowExpired = null;
        foreach (Order row in rows)
        {
            if (row.State == OrderStateType.None)
            {
                noneRow = true;
            }
            if (row.NumberMarket == "stop-0805-h-c")
            {
                rowCancelled = row;
            }
            if (row.NumberMarket == "stop-0805-h-e")
            {
                rowExecuted = row;
            }
            if (row.NumberMarket == "stop-0805-h-a")
            {
                activeRow = true;
            }
            if (row.NumberMarket == "stop-0805-h-x")
            {
                rowExpired = row;
            }
        }
        Check("R5.no_none_row", noneRow == false,
            (noneRow ? "None-строка present" : "None-строка absent") + " rows=" + rows.Count,
            "UNSPECIFIED row_skip (S3 continue): None-строк в выдаче нет (base: None row -> RED)");
        Check("R5.count3", rows.Count == 3, "rows=" + rows.Count,
            "BC форма выдачи: seeded 5 (U,C,E,A,X); Active фильтрован; фикс = 3 (C,E,X), base = 4 (U+C+E+X) -> RED");
        Check("R5.bc_cancelled", rowCancelled != null && rowCancelled.State == OrderStateType.Cancel,
            rowCancelled == null ? "absent" : "State=" + rowCancelled.State, "CANCELED строка жива, State=Cancel");
        Check("R5.bc_executed", rowExecuted != null && rowExecuted.State == OrderStateType.Cancel
                && rowExecuted.ChildOrderNumberMarket == "child-e-0805",
            rowExecuted == null ? "absent" : "State=" + rowExecuted.State + " child=" + rowExecuted.ChildOrderNumberMarket,
            "EXECUTED строка: Cancel + ExchangeOrderId (форма выдачи BC)");
        Check("R5.bc_expired", rowExpired != null && rowExpired.State == OrderStateType.Cancel,
            rowExpired == null ? "absent" : "State=" + rowExpired.State, "EXPIRED строка жива");
        Check("R5.active_filtered", activeRow == false, "active row present=" + activeRow,
            "ACTIVE фильтрован :8367 как прежде");
    }

    // R6: characterization — S2 fail-closed + контракт хелпера (Unknown enum -> default None).
    // GREEN на обеих базах: S2 и H правок не получают (ТЗ п.3).
    private static void RunR6()
    {
        Console.WriteLine("--- R6 characterization: S2 fail-closed + хелпер default=None (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        SeedCommon(server);

        GetStopOrdersResponse response = new GetStopOrdersResponse();
        response.StopOrders.Add(MakeHistoryStop("stop-0805-p1", StopOrderStatusOption.StopOrderStatusUnspecified, null));
        Field(server, "_stopOrdersClient").SetValue(server, new StopOrdersService.StopOrdersServiceClient(
            new RoutingInvoker(name => name == "GetStopOrders" ? new Box(response) : null)));
        Field(server, "_gRpcMetadata").SetValue(server, new Metadata());
        ((Dictionary<string, int>)Field(server, "_stopOrderNumbers").GetValue(server))["stop-0805-p1"] = 9601;

        List<Order> emitted = new List<Order>();
        server.MyOrderEvent += (Order o) => { lock (emitted) emitted.Add(o); };

        Order order = new Order();
        order.NumberMarket = "stop-0805-p1";
        order.NumberUser = 9601;
        order.PortfolioNumber = TestAccount;
        order.State = OrderStateType.Active;

        MethodInfo poll = FindMethod("GetStopOrderStatus", 2);
        if (poll == null)
        {
            Check("R6.method", false, "method not found", "private OrderStateType GetStopOrderStatus(Order, string)");
        }
        else
        {
            object[] args = new object[] { order, "" };
            OrderStateType returned = (OrderStateType)poll.Invoke(server, args);
            Thread.Sleep(300);
            Check("R6.poll_none", returned == OrderStateType.None, "returned=" + returned, "UNSPECIFIED -> return None");
            lock (emitted)
            {
                Check("R6.poll_no_emit", emitted.Count == 0, "events=" + emitted.Count, "эмиссии нет (fail-closed)");
            }
            Check("R6.poll_state_unmutated", order.State == OrderStateType.Active, "State=" + order.State,
                "состояние ордера не перезаписано");
            Check("R6.poll_numbers_intact", HasStopNumber(server, "stop-0805-p1"),
                "kept=" + HasStopNumber(server, "stop-0805-p1"), "_stopOrderNumbers не тронут");
        }

        MethodInfo helper = FindMethod("GetStateFromStopOrderStatus", 1);
        if (helper == null)
        {
            Check("R6.helper_method", false, "method not found", "private OrderStateType GetStateFromStopOrderStatus(StopOrderStatusOption)");
            return;
        }
        Check("R6.h_active", (OrderStateType)helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusActive }) == OrderStateType.Active,
            "Active->" + helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusActive }), "Active->Active");
        Check("R6.h_executed", (OrderStateType)helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusExecuted }) == OrderStateType.Cancel,
            "Executed->" + helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusExecuted }), "Executed->Cancel");
        Check("R6.h_canceled", (OrderStateType)helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusCanceled }) == OrderStateType.Cancel,
            "Canceled->" + helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusCanceled }), "Canceled->Cancel");
        Check("R6.h_expired", (OrderStateType)helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusExpired }) == OrderStateType.Cancel,
            "Expired->" + helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusExpired }), "Expired->Cancel");
        Check("R6.h_unspecified_none", (OrderStateType)helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusUnspecified }) == OrderStateType.None,
            "Unspecified->" + helper.Invoke(server, new object[] { StopOrderStatusOption.StopOrderStatusUnspecified }),
            "UNSPECIFIED -> None sentinel (контракт хелпера H не трогаем)");
        Check("R6.h_unknown_none", (OrderStateType)helper.Invoke(server, new object[] { (StopOrderStatusOption)999 }) == OrderStateType.None,
            "Unknown(999)->" + helper.Invoke(server, new object[] { (StopOrderStatusOption)999 }),
            "неизвестный enum -> default None (PR-note characterization)");
    }

    // R7: Executed-регрессстраховка — ветка :6056-6062 жива: Enqueue в _stopOrderExecutions,
    // return без безусловного Invoke. Асинхронно живой StopOrderExecutionsReader Consumes очередь,
    // refetch падает без клиента (NRE :8513, логируется, не Error-тип) и испускает Cancel (:6117).
    // Фиксы 1a/1b/S3 ветку Executed и путь reader не меняют -> GREEN на обеих базах (characterization).
    private static void RunR7()
    {
        Console.WriteLine("--- R7 Executed: Enqueue -> reader -> Cancel-эмиссия после refetch-ошибки (branch alive, green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r7", 9107);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r7", StopOrderStatusOption.StopOrderStatusExecuted), 8000);
        Check("R7.consumed", consumed, "queue drained=" + consumed, "event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r7").Count >= 1, 4000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r7");
        Check("R7.reader_refetch_cancel", got && events[0].State == OrderStateType.Cancel,
            DescribeEvents(rig, "stop-0805-r7"),
            "Executed -> Enqueue (:6060) -> reader -> refetch-ошибка -> 1 событие Cancel (:6117), не unconditional");
        Check("R7.stop_evicted", HasStopInActive(server, "stop-0805-r7") == false,
            "kept=" + HasStopInActive(server, "stop-0805-r7"), "Executed легитимно вытесняет из актив-листа");
        Check("R7.numbers_intact", HasStopNumber(server, "stop-0805-r7"),
            "kept=" + HasStopNumber(server, "stop-0805-r7"), "_stopOrderNumbers не тронут до refetch (:6048)");
        DumpRig(rig);
        rig.Ended = true;
    }

    // R8: characterization ALL=1 (зеркало S2.C8 bug-0800). Guard скоуплен на UNSPECIFIED,
    // поэтому фикс сохраняет поведение базы: 1 событие State=None + вытеснение. ПЕРЕВОРОТ пина
    // без отдельного решения = смена контракта (ALL — фильтр запроса, в ответах не бывает).
    private static void RunR8()
    {
        Console.WriteLine("--- R8 ALL=1 characterization: поведение база==фикс (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r8", 9108);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r8", StopOrderStatusOption.StopOrderStatusAll), 8000);
        Check("R8.consumed", consumed, "queue drained=" + consumed, "event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r8").Count >= 1, 2000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r8");
        Check("R8.all_none_emitted", got && events[0].State == OrderStateType.None,
            DescribeEvents(rig, "stop-0805-r8"),
            "ALL=1 -> default None + unconditional emit (characterization residual, как S2.C8)");
        Check("R8.stop_evicted", HasStopInActive(server, "stop-0805-r8") == false,
            "kept=" + HasStopInActive(server, "stop-0805-r8"), "вытеснение сохранено (guard НЕ шире UNSPECIFIED)");
        Check("R8.numbers_intact", HasStopNumber(server, "stop-0805-r8"),
            "kept=" + HasStopNumber(server, "stop-0805-r8"), "None != Cancel: номерация не чистится");
        rig.Ended = true;
    }

    // R9 (блокер вердикта covered, план ОдТС): guard FALLBACK-ветки — стоп только в _stopOrderNumbers.
    // База: guard'а нет -> безусловный Invoke (:6066) -> 1 событие State=None -> RED.
    // Фикс 7b00532: guard :6048 ПОСЛЕ fallback (:6030-6040) -> форензик + return, событий 0 -> GREEN.
    // Assert ALL(1) в том же стенде: guard скоуплен на UNSPECIFIED -> ALL легитимно эмитит 1 None-событие.
    private static void RunR9()
    {
        Console.WriteLine("--- R9 fallback (_stopOrderNumbers only): UNSPECIFIED -> 0 событий + маркер; ALL(1) -> 1 событие None ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedStopNumberOnly(server, "stop-0805-r9", 9109);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r9", StopOrderStatusOption.StopOrderStatusUnspecified), 8000);
        Check("R9.consumed", consumed, "queue drained=" + consumed, "event consumed");
        Thread.Sleep(400); // absence wait: на базе здесь уже лежит None-событие
        Check("R9.no_event", StopEvents(rig, "stop-0805-r9").Count == 0,
            DescribeEvents(rig, "stop-0805-r9") + " (base emits State=None via :6066)",
            "fallback UNSPECIFIED -> MyOrderEvent=0 (guard :6048 до эмиссии)");
        Check("R9.log_skip_marker", LogHasMarker(rig, "stop-0805-r9", "UNSPECIFIED"),
            "marker present=" + LogHasMarker(rig, "stop-0805-r9", "UNSPECIFIED"),
            "форензик до skip на fallback (маркерный контракт 1b)");
        Check("R9.number_kept", HasStopNumber(server, "stop-0805-r9"),
            "kept=" + HasStopNumber(server, "stop-0805-r9"), "_stopOrderNumbers цел (None!=Cancel)");
        Check("R9.no_active_row", ((List<Order>)Field(server, "_activeStopOrders").GetValue(server)).Count == 0,
            "active count=" + ((List<Order>)Field(server, "_activeStopOrders").GetValue(server)).Count,
            "fallback не добавляет в актив-лист");

        bool allConsumed = PushAndWait(rig, MakeStopEvent("stop-0805-r9", StopOrderStatusOption.StopOrderStatusAll), 8000);
        Check("R9.all_consumed", allConsumed, "queue drained=" + allConsumed, "ALL event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r9").Count >= 1, 2000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r9");
        Check("R9.all_emitted_none", got && events.Count == 1 && events[0].State == OrderStateType.None,
            DescribeEvents(rig, "stop-0805-r9"),
            "ALL(1) на fallback -> РОВНО 1 событие None (base: None от UNSPECIFIED + None от ALL = 2 -> RED)");
        Check("R9.number_kept_after_all", HasStopNumber(server, "stop-0805-r9"),
            "kept=" + HasStopNumber(server, "stop-0805-r9"), "номер цел после ALL (None!=Cancel)");
        DumpRig(rig);
        rig.Ended = true;
    }

    // R10 (дёшейшая опция, план ОдТС): секвенция UNSPECIFIED -> легитимный терминал CANCELED —
    // «стоп не залипает»: после skip легитимный Cancel проходит полностью.
    // База: None-событие от UNSPECIFIED + Cancel = 2 события -> RED; фикс: ровно 1 Cancel -> GREEN.
    private static void RunR10()
    {
        Console.WriteLine("--- R10 секвенция UNSPECIFIED -> CANCELED: 1 событие Cancel, залипания нет ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r10", 9110);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        PushAndWait(rig, MakeStopEvent("stop-0805-r10", StopOrderStatusOption.StopOrderStatusUnspecified), 8000);
        Thread.Sleep(300);
        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r10", StopOrderStatusOption.StopOrderStatusCanceled), 8000);
        Check("R10.consumed", consumed, "queue drained=" + consumed, "terminal event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r10").Count >= 1, 3000);
        Thread.Sleep(400);
        List<Order> events = StopEvents(rig, "stop-0805-r10");
        Check("R10.one_cancel", got && events.Count == 1 && events[0].State == OrderStateType.Cancel,
            DescribeEvents(rig, "stop-0805-r10") + " (base: None+Cancel = 2)",
            "skip не глушит легитимный терминал: ровно 1 событие Cancel");
        Check("R10.stop_evicted", HasStopInActive(server, "stop-0805-r10") == false,
            "kept=" + HasStopInActive(server, "stop-0805-r10"), "стоп не залип: легитимное вытеснение");
        Check("R10.numbers_cleaned", HasStopNumber(server, "stop-0805-r10") == false,
            "kept=" + HasStopNumber(server, "stop-0805-r10"), "_stopOrderNumbers почищен терминалом (:6057-6060)");
        DumpRig(rig);
        rig.Ended = true;
    }

    // R11 (опция): Unknown(999) сквозным путём стрима — characterization: guard 1b строго
    // ==Unspecified, неизвестный enum идёт через default-маппинг H -> None как на базе.
    // Поведение база==фикс -> GREEN на обеих.
    private static void RunR11()
    {
        Console.WriteLine("--- R11 Unknown(999) сквозной стрим: characterization, база==фикс (green on both) ---");
        TInvestServerRealization server = new TInvestServerRealization();
        FakeReader reader = new FakeReader();
        Rig rig = NewStreamRig(server, reader);
        SeedOurStop(server, "stop-0805-r11", 9111);
        WaitFor(() => rig.Reader.MoveNextCount > 0, 6000);

        bool consumed = PushAndWait(rig, MakeStopEvent("stop-0805-r11", (StopOrderStatusOption)999), 8000);
        Check("R11.consumed", consumed, "queue drained=" + consumed, "event consumed");
        bool got = WaitFor(() => StopEvents(rig, "stop-0805-r11").Count >= 1, 2000);
        Thread.Sleep(300);
        List<Order> events = StopEvents(rig, "stop-0805-r11");
        Check("R11.unknown_none", got && events.Count == 1 && events[0].State == OrderStateType.None,
            DescribeEvents(rig, "stop-0805-r11"),
            "Unknown(999) -> default None + эмиссия (guard НЕ шире UNSPECIFIED, зеркало R8)");
        Check("R11.stop_evicted", HasStopInActive(server, "stop-0805-r11") == false,
            "kept=" + HasStopInActive(server, "stop-0805-r11"), "вытеснение как на базе");
        Check("R11.number_kept", HasStopNumber(server, "stop-0805-r11"),
            "kept=" + HasStopNumber(server, "stop-0805-r11"), "None!=Cancel: номерация цела");
        DumpRig(rig);
        rig.Ended = true;
    }

    private static int Main()
    {
        try
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Console.WriteLine("[FATAL] " + e.ExceptionObject);
                Environment.Exit(2);
            };
            Thread watchdog = new Thread(() =>
            {
                Thread.Sleep(240000);
                Console.WriteLine("[WATCHDOG] P805StopPin timeout");
                Environment.Exit(2);
            });
            watchdog.IsBackground = true;
            watchdog.Start();

            // NumberGen file-saving task off (headless side-effect guard, precedent P800UnitPin)
            FieldInfo firstTime = typeof(NumberGen).GetField("_isFirstTime", BindingFlags.NonPublic | BindingFlags.Static);
            if (firstTime != null)
            {
                firstTime.SetValue(null, false);
            }

            Console.WriteLine("P805StopPin BUG-0807/bug-0805. Engine=" +
                typeof(TInvestServerRealization).Assembly.Location + " v" +
                System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(TInvestServerRealization).Assembly.Location).FileVersion);
            Console.WriteLine("Ожидания пинов = ТЗ bug-0805 (review-20261201-017 it-2) + R9-R11 по plan-20261201-009 (ОдТС).");
            Console.WriteLine("RED на базе 3ba8441: R1, R5, R9, R10. GREEN на фиксе 7b00532 — все.");

            RunR1();
            RunR2();
            RunR3();
            RunR4();
            RunR5();
            RunR6();
            RunR7();
            RunR8();
            RunR9();
            RunR10();
            RunR11();

            Console.WriteLine("SUMMARY checks=" + _checks + " failures=" + Failures.Count);
            if (Failures.Count == 0)
            {
                Console.WriteLine("GREEN");
                return 0;
            }
            Console.WriteLine("RED (" + Failures.Count + " пин(ов) не прошли)");
            foreach (string failure in Failures)
            {
                Console.WriteLine("  FAILED: " + failure);
            }
            return 1;
        }
        catch (Exception error)
        {
            Console.WriteLine("P805StopPin: ERROR " + error);
            return 2;
        }
    }
}
