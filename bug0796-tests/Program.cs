/*
 * G2 units + G1 stand for the WebSocketOsEngine cancel-vs-complete teardown fix.
 * Units U8/U4/U5/U6 and stand S1 close the coverage gaps required by the test-stand plan.
 * Exit code 0 = the phase behaved as its --expect says (fixed: fix works; unfixed: bug observed).
 */
using OsEngine.Entity.WebSocketOsEngine;
using System;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using OsWebSocket = OsEngine.Entity.WebSocketOsEngine.WebSocket;
using OsWebSocketState = OsEngine.Entity.WebSocketOsEngine.WebSocketState;

internal static class Bug0796G2
{
    private static bool _fixed;
    private static int _fails;
    private static long _unobserved;

    private static long Tc => Environment.TickCount64;

    private static int Main(string[] args)
    {
        string unit = "U8";
        string expect = "fixed";
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--unit") unit = args[i + 1];
            if (args[i] == "--expect") expect = args[i + 1];
        }
        _fixed = expect == "fixed";
        Console.WriteLine("== bug-0796 G2 | unit=" + unit + " expect=" + expect + " ==");

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            Console.WriteLine("CRASH_UNHANDLED: " + (e.ExceptionObject is Exception ex ? ex.ToString() : "unknown"));
            Console.WriteLine("EXITCODE=5");
            Environment.Exit(5);
        };
        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            Interlocked.Increment(ref _unobserved);
            Console.WriteLine("UNOBSERVED_SEEN: " + e.Exception.GetType().Name + ": " + e.Exception.Message);
            e.SetObserved();
        };

        int watchdogMs = unit == "U4" ? 90000 : (unit.StartsWith("S1") ? 90000 : 60000);
        Thread watchdog = new Thread(() =>
        {
            Thread.Sleep(watchdogMs);
            Console.WriteLine("WATCHDOG_TIMEOUT_MS=" + watchdogMs);
            Console.WriteLine("EXITCODE=4");
            Environment.Exit(4);
        });
        watchdog.IsBackground = true;
        watchdog.Start();

        int rc;
        try
        {
            switch (unit)
            {
                case "U8": RunU8(); rc = _fails > 0 ? 1 : 0; break;
                case "U4": RunU4(); rc = _fails > 0 ? 1 : 0; break;
                case "U5": RunU5(); rc = _fails > 0 ? 1 : 0; break;
                case "U6": RunU6(); rc = _fails > 0 ? 1 : 0; break;
                case "S1a1": RunS1(PeerCloseMode.Silent, false, 0, "Close()-from-OnOpen trigger"); rc = _fails > 0 ? 1 : 0; break;
                case "S1a2": RunS1(PeerCloseMode.Silent, true, 0, "OnOpen-throw single-helper trigger"); rc = _fails > 0 ? 1 : 0; break;
                case "S1b": RunS1(PeerCloseMode.RstAfter, true, 0, "RST-instead-of-answer boundary"); rc = _fails > 0 ? 1 : 0; break;
                case "S1c": RunS1(PeerCloseMode.RespondAfter, true, 4000, "close-answer-at-4s boundary"); rc = _fails > 0 ? 1 : 0; break;
                default: Console.WriteLine("HARNESS_ERROR: unknown unit " + unit); rc = 3; break;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("HARNESS_ERROR: " + ex);
            rc = 3;
        }
        Console.WriteLine("UNIT_RESULT=" + unit + " fails=" + _fails + " unobserved=" + Interlocked.Read(ref _unobserved));
        Console.WriteLine("EXITCODE=" + rc);
        return rc;
    }

    private static void RunU8()
    {
        using PeerStub stub = new PeerStub();
        stub.HandshakeDelayMs = 100;
        stub.CloseMode = PeerCloseMode.Silent;
        int nOpen = 0;
        int nErr = 0;
        int nClose = 0;
        long cancelTs = 0;
        OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + stub.Port + "/");
        ws.OnOpen += (s, e) => { nOpen++; cancelTs = Tc; ws.CloseAsync(); };
        ws.OnError += (s, e) => nErr++;
        ws.OnClose += (s, e) => nClose++;
        bool returned = false;
        try { returned = ws.Connect().Wait(10000); } catch (AggregateException) { }
        Console.WriteLine("U8 connect_returned=" + returned + " OnOpen=" + nOpen + " cancel_ts_recorded=" + (cancelTs > 0));

        if (_fixed)
        {
            bool live0 = WaitLive0(stub, 6000, out long ms);
            Console.WriteLine("U8 live0=" + live0 + " teardown_ms=" + ms + " close_frames=" + stub.CloseFrames
                + " live=" + stub.Live + " ReadyState=" + ws.ReadyState + " OnOpen=" + nOpen + " OnError=" + nErr + " OnClose=" + nClose);
            Check(ws.ReadyState == OsWebSocketState.Closed, "U8 ReadyState=Closed");
            Check(stub.CloseFrames >= 1, "U8 close frame on the wire, frames=" + stub.CloseFrames);
            Check(live0, "U8 no zombie, live=0 within 6s (teardown_ms=" + ms + ")");
            Check(nErr == 0, "U8 no extra OnError, got " + nErr);
            Check(nClose == 0, "U8 OnClose=0, got " + nClose);
            DrainUnobserved();
            Check(Interlocked.Read(ref _unobserved) == 0, "U8 0 unobserved exceptions");
        }
        else
        {
            while (Tc - cancelTs < 4200) Thread.Sleep(50);
            Console.WriteLine("U8 base @+4.2s ReadyState=" + ws.ReadyState + " live=" + stub.Live + " close_frames=" + stub.CloseFrames);
            Check(ws.ReadyState == WebSocketState.Open, "U8 base RED_OBSERVED: ReadyState Open in the lie window, the :118 branch closes nothing");
            while (Tc - cancelTs < 7000) Thread.Sleep(50);
            long lateMs = stub.FirstTeardownTs > 0 ? stub.FirstTeardownTs - cancelTs : -1;
            Console.WriteLine("U8 base @+7s ReadyState=" + ws.ReadyState + " live=" + stub.Live + " teardown_ms=" + lateMs + " (engine closed nothing; the .NET close-handshake timeout did)");
            Check(stub.CloseFrames >= 1, "U8 base: a close frame went out only via the caller's Close()");
            Check(lateMs >= 4600, "U8 base RED_OBSERVED: teardown is .NET-timeout-driven, not engine-driven, teardown_ms=" + lateMs);
            Check(stub.Live == 0, "U8 base bookkeeping: the .NET timeout finally dropped the socket by +7s, live=" + stub.Live);
        }
    }

    private static void RunU4()
    {
        if (!_fixed)
        {
            Console.WriteLine("U4 SKIPPED on unfixed phase (fix-only race gate, base criterion is the U8/S1 RED pair)");
            return;
        }
        const int N = 50;
        long maxMs = 0;
        for (int i = 0; i < N; i++)
        {
            using PeerStub stub = new PeerStub();
            stub.HandshakeDelayMs = 20;
            stub.CloseMode = PeerCloseMode.RespondAfter;
            stub.CloseAfterMs = 150;
            int nOpen = 0;
            int nErr = 0;
            int nClose = 0;
            OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + stub.Port + "/");
            ws.OnOpen += (s, e) => { nOpen++; ws.CloseAsync(); };
            ws.OnError += (s, e) => nErr++;
            ws.OnClose += (s, e) => nClose++;
            bool returned = false;
            try { returned = ws.Connect().Wait(8000); } catch (AggregateException) { }
            Check(returned, "U4 it=" + i + " Connect returned, no hang");
            bool live0 = WaitLive0(stub, 6000, out long ms);
            if (ms > maxMs) maxMs = ms;
            Check(live0, "U4 it=" + i + " teardown <=6s (" + ms + "ms)");
            Check(ws.ReadyState == OsWebSocketState.Closed, "U4 it=" + i + " ReadyState=Closed");
            Check(nOpen == 1, "U4 it=" + i + " OnOpen=1, got " + nOpen);
            Check(nClose == 0, "U4 it=" + i + " OnClose=0, got " + nClose);
            Check(nErr == 0, "U4 it=" + i + " OnError=0, got " + nErr);
            if (i % 10 == 9) Console.WriteLine("U4 it=" + i + " ok max_teardown_ms=" + maxMs);
        }
        DrainUnobserved();
        Check(Interlocked.Read(ref _unobserved) == 0, "U4 0 unobserved across " + N + " iterations");
        Console.WriteLine("U4 done iterations=" + N + " max_teardown_ms=" + maxMs);
    }

    private static void RunU5()
    {
        if (!_fixed)
        {
            Console.WriteLine("U5 SKIPPED on unfixed phase (contract test pinned green on fix)");
            return;
        }
        using (PeerStub stub = new PeerStub())
        {
            stub.HandshakeDelayMs = 100;
            stub.CloseMode = PeerCloseMode.Silent;
            int nOpen = 0;
            int nErr = 0;
            int nClose = 0;
            long cancelTs = 0;
            OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + stub.Port + "/");
            ws.OnOpen += (s, e) => { nOpen++; cancelTs = Tc; ws.CloseAsync(); };
            ws.OnError += (s, e) => nErr++;
            ws.OnClose += (s, e) => nClose++;
            try { ws.Connect().Wait(10000); } catch (AggregateException) { }
            while (Tc - cancelTs < 6500) Thread.Sleep(50);
            Console.WriteLine("U5a cancel-branch: OnClose=" + nClose + " OnError=" + nErr + " OnOpen=" + nOpen + " live=" + stub.Live + " close_frames=" + stub.CloseFrames);
            Check(nClose == 0, "U5a OnClose=0 on the cancel branch");
            Check(nErr == 0, "U5a OnError=0 on the cancel branch");
            Check(stub.Live == 0, "U5a socket closed by settle time");
        }
        string errFirst = null;
        using (PeerStub stub = new PeerStub())
        {
            stub.HandshakeDelayMs = 50;
            stub.CloseMode = PeerCloseMode.Silent;
            int nErr = 0;
            int nClose = 0;
            OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + stub.Port + "/");
            ws.OnOpen += (s, e) => throw new InvalidOperationException("U5-ONOPEN-THROW-MARKER");
            ws.OnError += (s, e) => { nErr++; errFirst = errFirst ?? e.Exception.ToString(); };
            ws.OnClose += (s, e) => nClose++;
            bool returned = false;
            try { returned = ws.Connect().Wait(10000); } catch (AggregateException) { }
            bool live0 = WaitLive0(stub, 6500, out long ms);
            Console.WriteLine("U5b OnOpen-throw: connect_returned=" + returned + " OnClose=" + nClose + " OnError=" + nErr
                + " live0=" + live0 + " teardown_ms=" + ms + " close_frames=" + stub.CloseFrames + " ReadyState=" + ws.ReadyState);
            Check(nErr == 1, "U5b OnError exactly 1, got " + nErr);
            Check(errFirst != null && errFirst.Contains("U5-ONOPEN-THROW-MARKER"), "U5b OnError payload carries the original exception");
            Check(nClose == 0, "U5b OnClose=0 on the OnOpen-throw branch");
            Check(live0, "U5b established socket closed after throw on a silent peer (closeCts then Abort)");
            Check(stub.CloseFrames >= 1, "U5b close frame sent from the catch branch");
        }
    }

    private static void RunU6()
    {
        if (!_fixed)
        {
            Console.WriteLine("U6 SKIPPED on unfixed phase (fix-only gate)");
            return;
        }
        using PeerStub stub = new PeerStub();
        stub.HandshakeDelayMs = 200;
        stub.CloseMode = PeerCloseMode.Silent;
        int nOpen = 0;
        int nErr = 0;
        int nClose = 0;
        OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + stub.Port + "/");
        ws.OnOpen += (s, e) => nOpen++;
        ws.OnError += (s, e) => nErr++;
        ws.OnClose += (s, e) => nClose++;
        long startTs = Tc;
        ws.ConnectAsync();
        Thread.Sleep(20);
        ws.CloseAsync();
        while (Tc - startTs < 6000) Thread.Sleep(50);
        DrainUnobserved();
        Console.WriteLine("U6 fire-and-forget: ReadyState=" + ws.ReadyState + " OnOpen=" + nOpen + " OnError=" + nErr + " OnClose=" + nClose + " live=" + stub.Live);
        Check(ws.ReadyState == OsWebSocketState.Closed, "U6 ReadyState=Closed after 6s");
        Check(Interlocked.Read(ref _unobserved) == 0, "U6 0 unobserved exceptions");
        Check(nOpen == 0, "U6 connect cancelled in flight, OnOpen=0");
        Check(stub.Live == 0, "U6 no socket left on the stub, live=" + stub.Live);
    }

    private static void RunS1(PeerCloseMode mode, bool throwTrigger, int closeAfterMs, string label)
    {
        using PeerStub stub = new PeerStub();
        int portProbe = stub.Port;
        (int live, int tw) socketBase = CountLiveSockets(portProbe);
        stub.HandshakeDelayMs = 100;
        stub.CloseMode = mode;
        stub.CloseAfterMs = closeAfterMs;
        int nOpen = 0;
        int nErr = 0;
        int nClose = 0;
        long cancelTs = 0;
        OsWebSocket ws = new OsWebSocket("ws://127.0.0.1:" + portProbe + "/");
        if (throwTrigger)
        {
            ws.OnOpen += (s, e) => { nOpen++; cancelTs = Tc; throw new InvalidOperationException("S1-THROW-TRIGGER"); };
        }
        else
        {
            ws.OnOpen += (s, e) => { nOpen++; cancelTs = Tc; ws.CloseAsync(); };
        }
        ws.OnError += (s, e) => nErr++;
        ws.OnClose += (s, e) => nClose++;
        try { ws.Connect().Wait(10000); } catch (AggregateException) { }

        if (_fixed)
        {
            bool live0 = WaitLive0(stub, 8000, out long ms);
            long delta = stub.FirstTeardownTs - cancelTs;
            (int live, int tw) socketEnd = CountLiveSockets(portProbe);
            Console.WriteLine("S1[" + label + "] live0=" + live0 + " close_frames=" + stub.CloseFrames + " close_frame_ts=" + (stub.FirstCloseFrameTs - cancelTs)
                + " delta_teardown_minus_cancel_ms=" + delta + " ReadyState=" + ws.ReadyState + " OnError=" + nErr + " OnClose=" + nClose);
            Console.WriteLine("S1[" + label + "] sockets base=" + socketBase.live + " end=" + socketEnd.live + " (timewait " + socketBase.tw + "->" + socketEnd.tw + ")");
            Check(live0, "S1 teardown observed within 8s, live=0");
            Check(delta <= 6500, "S1 abort within 6.5s of cancel, delta=" + delta + "ms");
            if (mode == PeerCloseMode.Silent && throwTrigger)
            {
                Check(delta >= 4800, "S1a2 closeCts expired at ~5s on the silent peer, delta=" + delta + "ms");
            }
            if (mode == PeerCloseMode.RstAfter)
            {
                Check(delta <= 1500, "S1b RST boundary closes fast, delta=" + delta + "ms");
            }
            if (mode == PeerCloseMode.RespondAfter)
            {
                Check(delta >= 3900 && delta <= 6500, "S1c 4s answer closes before closeCts fires, delta=" + delta + "ms");
            }
            Check(stub.CloseFrames >= 1, "S1 close frame sent to the peer, frames=" + stub.CloseFrames);
            Check(nClose == 0, "S1 OnClose=0, got " + nClose);
            Check(socketEnd.live == socketBase.live, "S1 socket count returned to baseline, base=" + socketBase.live + " end=" + socketEnd.live);
            DrainUnobserved();
            Check(Interlocked.Read(ref _unobserved) == 0, "S1 0 unobserved exceptions");
        }
        else
        {
            if (!(mode == PeerCloseMode.Silent))
            {
                Console.WriteLine("S1[" + label + "] SKIPPED on unfixed phase (boundary modes gate the fix only; base RED is the silent peer)");
                return;
            }
            while (Tc - cancelTs < 4200) Thread.Sleep(50);
            Console.WriteLine("S1[" + label + "] base @+4.2s ReadyState=" + ws.ReadyState + " live=" + stub.Live + " close_frames=" + stub.CloseFrames);
            Check(ws.ReadyState == WebSocketState.Open, "S1 base RED_OBSERVED: ReadyState Open, engine teardown absent");
            if (throwTrigger)
            {
                while (Tc - cancelTs < 7500) Thread.Sleep(50);
                (int live, int tw) socketEnd = CountLiveSockets(portProbe);
                Console.WriteLine("S1[" + label + "] base @+7.5s live=" + stub.Live + " close_frames=" + stub.CloseFrames + " sockets base=" + socketBase.live + " end=" + socketEnd.live);
                Check(stub.Live == 1, "S1 base RED_OBSERVED: persistent zombie live=1 at +7.5s");
                Check(socketEnd.live >= socketBase.live + 1, "S1 base RED_OBSERVED: live socket counter still shows the zombie, end=" + socketEnd.live + " base=" + socketBase.live);
            }
            else
            {
                while (Tc - cancelTs < 7500) Thread.Sleep(50);
                long lateMs = stub.FirstTeardownTs > 0 ? stub.FirstTeardownTs - cancelTs : -1;
                Console.WriteLine("S1[" + label + "] base @+7.5s live=" + stub.Live + " close_frames=" + stub.CloseFrames + " teardown_ms=" + lateMs + " (only the .NET close-handshake timeout tore it down)");
                Check(lateMs >= 4600, "S1 base RED_OBSERVED: teardown is .NET-timeout-driven, not engine-driven, teardown_ms=" + lateMs);
                Check(stub.CloseFrames >= 1, "S1 base: a close frame went out only via the caller's Close()");
            }
        }
    }

    private static (int live, int timewait) CountLiveSockets(int port)
    {
        int live = 0;
        int timewait = 0;
        if (port == 0) return (0, 0);
        try
        {
            foreach (TcpConnectionInformation c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            {
                if (c.LocalEndPoint.Port != port && c.RemoteEndPoint.Port != port) continue;
                switch (c.State)
                {
                    case TcpState.Established:
                    case TcpState.CloseWait:
                    case TcpState.SynSent:
                    case TcpState.FinWait1:
                    case TcpState.FinWait2:
                    case TcpState.LastAck:
                        live++;
                        break;
                    case TcpState.TimeWait:
                        timewait++;
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("SOCKET_COUNT_ERROR: " + ex.GetType().Name + " " + ex.Message);
        }
        return (live, timewait);
    }

    private static bool WaitLive0(PeerStub stub, int budgetMs, out long ms)
    {
        long start = Tc;
        while (Tc - start < budgetMs)
        {
            if (stub.Live == 0)
            {
                ms = Tc - start;
                return true;
            }
            Thread.Sleep(50);
        }
        ms = Tc - start;
        return stub.Live == 0;
    }

    private static void DrainUnobserved()
    {
        for (int i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Thread.Sleep(200);
    }

    private static void Check(bool ok, string message)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + message);
        if (!ok) _fails++;
    }
}
