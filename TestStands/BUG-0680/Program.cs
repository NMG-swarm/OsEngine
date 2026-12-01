// ST-1..ST-5 stands for BUG-0680 / bug-0681 (OdTS plan-20261201-003).
// Deterministic, fake CallInvoker, no network. A/B: build against master => RED set;
// build against fix/bug-0681 => all GREEN. Single expectation mode = fixed behaviour.
// Exit 0 = all pass, 1 = failures, 9 = watchdog.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using OsEngine.Entity;
using OsEngine.Logging;
using Tinkoff.InvestApi.V1;
using Order = OsEngine.Entity.Order;
using Type = System.Type;

internal static class St0680
{
    // ---------- fake invoker ----------

    private sealed class FakeCallInvoker : CallInvoker
    {
        public OrderState GetOrderStateToReturn;
        public Func<RpcException> CancelRpcThrow;
        public object CancelResponse = null; // null => return null without exception
        public bool CancelCalled;
        public readonly List<string> Calls = new List<string>();

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method, string host, CallOptions options, TRequest request)
        {
            Calls.Add(method.Name);

            if (method.Name == "GetOrderState")
            {
                return (TResponse)(object)GetOrderStateToReturn;
            }

            if (method.Name == "CancelOrder")
            {
                CancelCalled = true;
                Func<RpcException> thrower = CancelRpcThrow;
                if (thrower != null)
                {
                    throw thrower();
                }

                return (TResponse)(object)CancelResponse;
            }

            throw new NotImplementedException(method.FullName);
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

    // ---------- harness state ----------

    private static readonly List<Order> CapturedOrders = new List<Order>();
    private static readonly List<MyTrade> CapturedTrades = new List<MyTrade>();
    private static readonly List<(LogMessageType Type, string Text)> CapturedLogs = new List<(LogMessageType, string)>();
    private static int _failures;
    private static int _checks;

    private static int Main()
    {
        Thread watchdog = new Thread(() =>
        {
            if (!Debugger.IsAttached)
            {
                Thread.Sleep(180000);
                Console.WriteLine("WATCHDOG: harness exceeded 180s, abort");
                Environment.Exit(9);
            }
        });
        watchdog.IsBackground = true;
        watchdog.Start();

        try
        {
            RunAll();
        }
        catch (Exception error)
        {
            Console.WriteLine("HARNESS ERROR " + error);
            return 1;
        }

        Console.WriteLine($"SUMMARY checks={_checks} failures={_failures}");
        return _failures == 0 ? 0 : 1;
    }

    // ---------- fixtures ----------

    private static object NewServer(FakeCallInvoker invoker, out Type type)
    {
        object server = Activator.CreateInstance(
            typeof(OsEngine.Market.Servers.TInvest.TInvestServerRealization));
        type = server.GetType();

        Security sber = new Security
        {
            Name = "SBER",
            PriceStep = 0.01m,
            PriceStepCost = 0.01m,
            SecurityType = SecurityType.Stock
        };

        SetField(type, server, "_securities", new List<Security> { sber });
        SetField(type, server, "_orderNumbers", new Dictionary<string, int> { { "req-st", 6661 } });
        SetField(type, server, "_gRpcMetadata", new Metadata());
        SetField(type, server, "_ordersClient", new OrdersService.OrdersServiceClient(invoker));

        CapturedOrders.Clear();
        CapturedTrades.Clear();
        CapturedLogs.Clear();

        EventInfo orderEvent = type.GetEvent("MyOrderEvent");
        orderEvent.AddEventHandler(server, new Action<Order>(o => CapturedOrders.Add(o)));
        EventInfo tradeEvent = type.GetEvent("MyTradeEvent");
        tradeEvent.AddEventHandler(server, new Action<MyTrade>(t => CapturedTrades.Add(t)));
        EventInfo logEvent = type.GetEvent("LogMessageEvent");
        logEvent.AddEventHandler(server, new Action<string, LogMessageType>((t, ty) => CapturedLogs.Add((ty, t))));

        return server;
    }

    private static Order NewOrder(OrderStateType pre)
    {
        return new Order
        {
            NumberUser = 6661,
            NumberMarket = "87381830997",
            PortfolioNumber = "2036573527",
            SecurityNameCode = "SBER",
            Side = Side.Buy,
            TypeOrder = OrderPriceType.Limit,
            Volume = 1,
            Price = 278.04m,
            State = pre,
            TimeCreate = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified),
            TimeCallBack = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified)
        };
    }

    private static OrderState NewState(OrderExecutionReportStatus status, int exec, int req,
        int stageCount = 0, string requestId = "req-st", bool withDate = true)
    {
        OrderState state = new OrderState();
        state.OrderRequestId = requestId;
        state.OrderId = "87381830997";
        state.Direction = OrderDirection.Buy;
        state.OrderType = OrderType.Limit;
        state.LotsRequested = req;
        state.LotsExecuted = exec;
        state.ExecutionReportStatus = status;
        if (withDate)
        {
            state.OrderDate = Timestamp.FromDateTime(DateTime.UtcNow);
        }
        state.InitialSecurityPrice = new MoneyValue { Units = 278, Nano = 40000000 };

        for (int i = 0; i < stageCount; i++)
        {
            OrderStage stage = new OrderStage();
            stage.Price = new MoneyValue { Units = 278, Nano = 40000000 };
            stage.Quantity = 1;
            stage.TradeId = "trk-st-" + i;
            stage.ExecutionTime = Timestamp.FromDateTime(DateTime.UtcNow);
            state.Stages.Add(stage);
        }

        return state;
    }

    // ---------- assertions ----------

    private static void Check(string id, string label, bool ok, string observed)
    {
        _checks++;
        if (!ok)
        {
            _failures++;
        }
        Console.WriteLine($"CASE {id,-28} {label}: {(ok ? "PASS" : "FAIL")} observed: {observed}");
    }

    private static int ErrorLogs() => CapturedLogs.Count(l => l.Type == LogMessageType.Error);

    // ---------- cases ----------

    private static void RunAll()
    {
        RunSt1();
        RunSt2();
        RunSt3();
        RunSt4();
        RunSt5();
    }

    // ST-1: classifier matrix. Expectation = FIXED behaviour (hold known state / classify by facts).
    private static void RunSt1()
    {
        Console.WriteLine("--- ST-1 classifier matrix (expectation = fixed) ---");
        (OrderStateType pre, int exec, int req, OrderStateType expected)[] holds =
        {
            (OrderStateType.None, 0, 0, OrderStateType.None),
            (OrderStateType.Pending, 0, 1, OrderStateType.Pending),
            (OrderStateType.Active, 0, 1, OrderStateType.Active),
            (OrderStateType.Partial, 0, 1, OrderStateType.Partial),
            (OrderStateType.Done, 0, 1, OrderStateType.Done),
            (OrderStateType.Cancel, 0, 1, OrderStateType.Cancel),
            (OrderStateType.Fail, 0, 1, OrderStateType.Fail),
            (OrderStateType.LostAfterActive, 0, 1, OrderStateType.LostAfterActive),
        };

        foreach ((OrderStateType pre, int exec, int req, OrderStateType expected) c in holds)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, c.exec, c.req);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(c.pre);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
            Check("ST1.hold." + c.pre, $"{c.pre} x exec={c.exec}/{c.req}",
                got == c.expected, $"return={got} expected={c.expected}");
        }

        (int exec, int req, OrderStateType expected)[] classes =
        {
            (1, 1, OrderStateType.Done),
            (1, 2, OrderStateType.Partial),
            (2, 1, OrderStateType.Partial),
            (1, 0, OrderStateType.Active),
        };

        foreach ((int exec, int req, OrderStateType expected) c in classes)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, c.exec, c.req);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel); // known pre-state, must not win over facts
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
            Check("ST1.class." + c.exec + "of" + c.req, $"exec={c.exec}/{c.req}",
                got == c.expected, $"return={got} expected={c.expected}");
        }

        // negative Lots: no exception, hold (exec<0 is not >0)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, -1, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
            Check("ST1.negative", "exec=-1 no crash, hold", got == OrderStateType.Active, $"return={got}");
        }

        // OrderRequestId="" : NumberUser must stay 6661 (no misattribution)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1, requestId: "");
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            CallGost(t, server, order, false);
            int nu = CapturedOrders.Count > 0 ? CapturedOrders[^1].NumberUser : order.NumberUser;
            Check("ST1.reqIdEmpty", "empty OrderRequestId keeps NumberUser", nu == 6661, $"nu={nu}");
        }

        // OrderDate=null : NRE -> caught -> None, no crash
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1, withDate: false);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
            Check("ST1.dateNull", "null OrderDate -> None via catch, no crash",
                got == OrderStateType.None, $"return={got}");
        }

        // exec=req>0, Stages=0 -> Done without fills
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 2, 2, stageCount: 0);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, true);
            Check("ST1.doneZeroStages", "exec=req, 0 stages -> Done, no fills",
                got == OrderStateType.Done && CapturedTrades.Count == 0,
                $"return={got} trades={CapturedTrades.Count}");
        }
    }

    // ST-2: CancelOrder races and false errors. Expectation = FIXED behaviour.
    private static void RunSt2()
    {
        Console.WriteLine("--- ST-2 CancelOrder (expectation = fixed) ---");

        // helper: cancel RPC throws InvalidArgument
        Func<RpcException> invalidArgument = () =>
        {
            Metadata trailers = new Metadata();
            trailers.Add("x-tracking-id", "trk-st0680");
            return new RpcException(new Status(StatusCode.InvalidArgument, string.Empty),
                trailers,
                "Tracking id: trk-st0680; Message: Cancel order error: The order has been cancelled or rejected.");
        };

        // 1) double cancel, UNSPECIFIED exec=req>0 -> graceful true, "already Done", zero Error
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = invalidArgument;
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 1, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            string logs = string.Join("|", CapturedLogs.Select(l => l.Text));
            Check("ST2.gracefulDone", "UNSPEC exec=req -> true + not-needed(Done), 0 Error",
                r && logs.Contains("Cancel was not needed") && logs.Contains("Done") && ErrorLogs() == 0,
                $"ret={r} err={ErrorLogs()}");
        }

        // 2) UNSPECIFIED 0<exec<req -> true (Partial graceful)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = invalidArgument;
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 1, 2);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            Check("ST2.gracefulPartial", "UNSPEC 1/2 -> true (Partial)", r && ErrorLogs() == 0,
                $"ret={r} err={ErrorLogs()}");
        }

        // 3) KEY A/B: exec=0, hub=Cancel -> true (graceful), no Error
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = invalidArgument;
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            string logs = string.Join("|", CapturedLogs.Select(l => l.Text));
            Check("ST2.keyHoldCancel", "exec=0 hub=Cancel -> true + not-needed, 0 Error (A/B core)",
                r && logs.Contains("Cancel was not needed") && ErrorLogs() == 0,
                $"ret={r} err={ErrorLogs()}");
        }

        // 4) NO-OP pin: exec=0, hub=Active -> false + exactly one Error (real failure still errors)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = invalidArgument;
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            Check("ST2.activeNoop", "exec=0 hub=Active -> false + one Error (same on both)",
                !r && ErrorLogs() == 1, $"ret={r} err={ErrorLogs()}");
        }

        // 5) cancel before registration: empty NumberMarket -> false, no RPC, no Error
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Pending);
            order.NumberMarket = "";
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            Check("ST2.notSent", "no NumberMarket -> false, no RPC, 0 Error",
                !r && !invoker.CancelCalled && ErrorLogs() == 0,
                $"ret={r} rpc={invoker.CancelCalled} err={ErrorLogs()}");
        }

        // 6) deadline/Unavailable + real Cancelled state -> graceful true (tr481 regression pin)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = () => new RpcException(new Status(StatusCode.Unavailable, "boom"));
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusCancelled, 0, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            Check("ST2.unavailableCancelled", "Unavailable + state Cancelled -> true (tr481 shape)",
                r && ErrorLogs() == 0, $"ret={r} err={ErrorLogs()}");
        }

        // 7) response==null without exception: master false / fix true (A/B pin)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelResponse = null; // returns null, no exception
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Cancel);
            bool r = (bool)t.GetMethod("CancelOrder").Invoke(server, new object[] { order });
            Check("ST2.respNull", "CancelOrder resp null + hub=Cancel held -> true",
                r && ErrorLogs() == 0, $"ret={r} err={ErrorLogs()}");
        }

        // 8) _cancelOrderNums: after 2 failed cancels, 3rd -> Label292, no RPC
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.CancelRpcThrow = invalidArgument;
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            MethodInfo cancel = t.GetMethod("CancelOrder");
            cancel.Invoke(server, new object[] { order });
            cancel.Invoke(server, new object[] { order });
            int rpcAfter2 = invoker.Calls.Count(c => c == "CancelOrder");
            CapturedLogs.Clear();
            bool r = (bool)cancel.Invoke(server, new object[] { order });
            int rpcAfter3 = invoker.Calls.Count(c => c == "CancelOrder");
            Check("ST2.label292", "3rd cancel after 2 fails -> false, no RPC, one Error",
                !r && rpcAfter3 == rpcAfter2 && ErrorLogs() == 1,
                $"ret={r} rpc {rpcAfter2}->{rpcAfter3} err={ErrorLogs()}");
        }
    }

    // ST-3: fills re-emission. Characterization of current mechanism + fix-only UNSPECIFIED path.
    private static void RunSt3()
    {
        Console.WriteLine("--- ST-3 fills re-emission ---");

        // characterization: Partiallyfill, 2 stages, two repeated polls -> server re-emits every call
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusPartiallyfill, 1, 2, stageCount: 2);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            CallGost(t, server, order, true);
            int first = CapturedTrades.Count;
            CallGost(t, server, order, true);
            int second = CapturedTrades.Count - first;
            // mechanism: no dedup on server side -> re-emits all stages every call (AServer re-fires too, static note)
            Check("ST3.charReemit", "Partiallyfill x2 polls: server re-emits 2+2 (current spec)",
                first == 2 && second == 2, $"trades {first}+{second}");
        }

        // fix-only: UNSPECIFIED exec=req=2 with 2 stages -> Done + 2 fills (new path)
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 2, 2, stageCount: 2);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, true);
            Check("ST3.unspecDoneTrades", "UNSPEC 2/2 + 2 stages -> Done + 2 fills",
                got == OrderStateType.Done && CapturedTrades.Count == 2,
                $"return={got} trades={CapturedTrades.Count}");
        }
    }

    // ST-4: hold payload vs hub wholesale replace (AServerOrdersHub.cs:407-413 replica).
    private static void RunSt4()
    {
        Console.WriteLine("--- ST-4 hold payload vs hub ---");

        // ST4a: fully unset payload (no OrderDate): NRE -> None, no event at all -> hub untouched. Same on both branches.
        {
            OrderState unset = new OrderState();
            unset.ExecutionReportStatus = OrderExecutionReportStatus.ExecutionReportStatusUnspecified;
            unset.OrderId = "87381830997";
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = unset;
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
            Check("ST4a.fullyUnset", "no-date unset -> None, NO event, hub untouched (both branches)",
                got == OrderStateType.None && CapturedOrders.Count == 0,
                $"return={got} events={CapturedOrders.Count}");
        }

        // ST4b: partial payload (date present, quantities and enum unset), hub live order Active.
        // Fixed behaviour expected: if the state is held live, the event MUST carry the live order's
        // real Volume/Price/TimeCallBack, because hub (:411) replaces _ordersActive wholesale.
        {
            FakeCallInvoker invoker = new FakeCallInvoker();
            invoker.GetOrderStateToReturn = NewState(
                OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 0);
            object server = NewServer(invoker, out Type t);
            Order order = NewOrder(OrderStateType.Active);
            OrderStateType got = (OrderStateType)CallGost(t, server, order, false);

            if (CapturedOrders.Count == 0)
            {
                Check("ST4b.holdPayload", "live hold event intact", false, $"return={got} but no MyOrderEvent");
                return;
            }

            Order ev = CapturedOrders[^1];
            Console.WriteLine($"ST4b-FACT state={got} event: State={ev.State} Side={ev.Side} TypeOrder={ev.TypeOrder} Volume={ev.Volume} " +
                $"Price={ev.Price} VolExec={ev.VolumeExecute} TimeCallBack={ev.TimeCallBack:O} NumMarket='{ev.NumberMarket}'");

            bool replaced = ev.State == OrderStateType.Active
                || ev.State == OrderStateType.Partial || ev.State == OrderStateType.Pending;
            bool intact = ev.Volume == order.Volume && ev.Price == order.Price
                && ev.TimeCallBack != default(DateTime) && ev.TimeCallBack.Year >= 2000
                && ev.NumberMarket == order.NumberMarket
                && ev.Side == order.Side && ev.TypeOrder == order.TypeOrder;
            // fixed behaviour = state held live AND payload carries the live order's facts.
            // master fails via None-degradation (hub then logs "Order in state None." @AServer:4438 and drops).
            Check("ST4b.holdPayload", "UNSPEC partial payload: hold Active AND payload intact",
                got == OrderStateType.Active && intact,
                replaced
                    ? $"state={got}, hub REPLACES live order with event: Volume={ev.Volume} Price={ev.Price} TCB={ev.TimeCallBack:O} (live was 1 x 278.04)"
                    : $"state={got}, hub error-gate (AServer:4438 'Order in state None.') fires and order is dropped");

            if (replaced && !intact)
            {
                Console.WriteLine("ST4-BLOCKER-CANDIDATE: hold branch emits live-state event with blank payload; " +
                    "hub (:411) replaces _ordersActive wholesale -> live order and _active_orders.db blanked; " +
                    "guard needed: on hold take Volume/Price/TimeCallBack/VolumeExecute/NumberMarket from caller order, or skip event emit");
            }
        }
    }

    // ST-5: post_retry unreachable for this defect: GOST guards empty NumberMarket before RPC.
    private static void RunSt5()
    {
        Console.WriteLine("--- ST-5 characterization ---");

        FakeCallInvoker invoker = new FakeCallInvoker();
        invoker.GetOrderStateToReturn = NewState(
            OrderExecutionReportStatus.ExecutionReportStatusUnspecified, 0, 1);
        object server = NewServer(invoker, out Type t);
        Order order = NewOrder(OrderStateType.Pending);
        order.NumberMarket = "";
        OrderStateType got = (OrderStateType)CallGost(t, server, order, false);
        Check("ST5.guardNoRpc", "post->empty NumberMarket -> None before RPC (post_retry :6723 unreachable)",
            got == OrderStateType.None && invoker.Calls.Count == 0,
            $"return={got} calls={invoker.Calls.Count}");
    }

    // ---------- reflection helpers ----------

    private static object CallGost(Type t, object server, Order order, bool processTrades)
    {
        MethodInfo m = t.GetMethod("GetOrderStatusWithTrades",
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(Order), typeof(bool), typeof(string) },
            null);
        return m.Invoke(server, new object[] { order, processTrades, "ST0680" });
    }

    private static void SetField(System.Type declared, object target, string name, object value)
    {
        FieldInfo f = null;
        System.Type cur = declared;
        while (cur != null && f == null)
        {
            f = cur.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            cur = cur.BaseType;
        }

        if (f == null)
        {
            throw new MissingFieldException(declared.FullName, name);
        }

        f.SetValue(target, value);
    }
}
