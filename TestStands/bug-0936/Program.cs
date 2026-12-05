// bug-0936 RED units: ServerTickStorage positional LastSaveIndex vs AServer trade-memory trim.
// Local test-stand harness, never goes to PR. Absolute local paths are allowed by task.
// Runs the RED-pinned OsEngine.dll (sha in RED-PIN.txt). Every case drives the real
// TickSaverSpaceInOneFile thread; the production cycle is a 15s sleep at the top of the loop.
// Memory gate (owner ban on memory-exhaustion runs): the process aborts itself above 1.4 GB
// working set, the runner caps 1.5 GB, the biggest seeded file is 300000 lines.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market.Servers;

namespace Bug0936TickSaverUnits
{
    // Concrete AServer host: AServer declares no abstract members; UO-instantiated, fields injected.
    public sealed class Bug0936Host : AServer
    {
    }

    internal static class Program
    {
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static long PeakWorkingSet;
        static volatile bool MemAbort;
        static string Profile = "red";

        [STAThread]
        static int Main(string[] args)
        {
            Profile = args.Length > 0 && args[0] == "green" ? "green" : "red";
            string resultPath = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "result-main.json");
            try
            {
                return Run(resultPath);
            }
            catch (Exception e)
            {
                Console.WriteLine("HARNESS_ERROR " + e);
                return 3;
            }
        }

        static int Run(string resultPath)
        {
            string baseDir = Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "runred", "data");
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            Directory.CreateDirectory(baseDir);
            Directory.SetCurrentDirectory(baseDir);

            new System.Windows.Application();
            FieldInfo worked = FindMainWindow(typeof(ServerTickStorage).Assembly)
                .GetField("ProccesIsWorked", BindingFlags.Public | BindingFlags.Static);
            worked.SetValue(null, true);

            Thread mem = new Thread(MemoryMonitor);
            mem.IsBackground = true;
            mem.Start();

            Case[] cases =
            {
                new Case("A",  24), // mech A: LoadTick seed 300k + trim slot-swap -> gate :173 freezes file
                new Case("B",  24), // mech B: write after trim shift -> holes T400..T699
                new Case("C",  24), // full re-trim: Count < watermark -> all fresh content lost
                new Case("R7", 24), // file older than DaysToLoad + live -> full tail repeat
                new Case("R8", 24), // older-than-window file with trailing blank line -> cold start
                new Case("D",  24), // recent tail eaten by skip :290-294 -> cold start
                new Case("E",  36), // empty file + one-trade backlog: file must not be created
                new Case("X",  64), // trim slot-swap race during saver access -> AOORE in catch :208
                new Case("G1", 50), // guard: no trim, 3 cycles, each line exactly once, hold-back kept
                new Case("G2", 24), // guard: microsecond generator across seed monotone by 10
                new Case("B1", 64), // regression anchor: hold-back inside the watermark second must be written later
                new Case("U2", 40), // gap U2-SEED: raw IQFeed line, same-Time tie, future watermark freezes appends
                new Case("W", 40), // gap WARN: watermark ahead of stuck memory -> one Warning per cycle
                new Case("OOO", 40), // gap OOO-C: older-than-watermark memory must never be appended
                new Case("CTOR", 20), // gap CTOR-SMOKE: the constructor owns the save state before any injection
            };
            foreach (Case c in cases) c.Dir = Path.Combine(baseDir, "Data", c.Id + "Trades");
            foreach (Case c in cases)
            {
                c.Worker = new Thread(() => RunCase(c));
                c.Worker.IsBackground = true;
                c.Worker.Start();
            }
            foreach (Case c in cases) c.Worker.Join();

            MemAbort = true;
            mem.Join(2000);
            worked.SetValue(null, false);

            foreach (Case c in cases)
            {
                Console.WriteLine("ROW " + c.Id + " " + c.Status + " " + c.Detail);
                foreach (string o in c.Obs) Console.WriteLine("OBS " + c.Id + " " + o);
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("{\"profile\":\"" + Profile + "\",\"peak_working_set_mb\":" + (PeakWorkingSet / 1048576)
                + ",\"wall_s\":" + (int)Clock.Elapsed.TotalSeconds + ",\"cases\":{");
            bool first = true;
            foreach (Case c in cases)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("\"" + c.Id + "\":{\"status\":\"" + c.Status + "\",\"detail\":\"" + Esc(c.Detail) + "\"}");
            }
            sb.Append("}}");
            File.WriteAllText(resultPath, sb.ToString());
            Console.WriteLine("PEAK_WS_MB=" + (PeakWorkingSet / 1048576));
            return 0;
        }

        static Type FindMainWindow(Assembly asm)
        {
            Type direct = asm.GetType("OsEngine.MainWindow");
            if (direct != null && direct.GetField("ProccesIsWorked", BindingFlags.Public | BindingFlags.Static) != null) return direct;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (Type t in types)
            {
                if (t.Name == "MainWindow" && t.GetField("ProccesIsWorked", BindingFlags.Public | BindingFlags.Static) != null) return t;
            }
            throw new InvalidOperationException("MainWindow.ProccesIsWorked not found");
        }

        static void MemoryMonitor()
        {
            Process pr = Process.GetCurrentProcess();
            while (!MemAbort)
            {
                pr.Refresh();
                long ws = pr.WorkingSet64;
                if (ws > PeakWorkingSet) PeakWorkingSet = ws;
                if (ws > 1400L * 1048576L)
                {
                    MemAbort = true;
                    Console.WriteLine("MEM_GATE_ABORT ws_mb=" + (ws / 1048576));
                    return;
                }
                Thread.Sleep(500);
            }
        }

        class Case
        {
            public Case(string id, int deadlineSec) { Id = id; Deadline = deadlineSec; }
            public string Id;
            public int Deadline;
            public string Dir;
            public Thread Worker;
            public string Status = "ERROR";
            public string Detail = "not-run";
            public readonly List<string> Obs = new List<string>();
            public readonly List<string> Errors = new List<string>();
            public long ErrorCount;
            public long WarnCount;
            public long WarnWatermark;
            public readonly List<string> Warns = new List<string>();
            public ServerTickStorage Storage;
            public Bug0936Host Host;
            public volatile bool StopX;
        }

        // scheduled harness action at an absolute wall-clock offset from case-thread start
        class Sched
        {
            public Sched(double at, Action a) { At = at; A = a; }
            public double At;
            public Action A;
        }

        static void RunCase(Case c)
        {
            if (c.Id == "CTOR") { CtorSmoke(c); return; }
            double t0 = 0;
            try
            {
                Directory.CreateDirectory(c.Dir);
                string sym = c.Id + "SYM";
                string file = Path.Combine(c.Dir, sym + ".txt");
                List<Trade> preset = BuildPreset(c, sym, file);

                c.Storage = (ServerTickStorage)UO(typeof(ServerTickStorage));
                c.Host = (Bug0936Host)UO(typeof(Bug0936Host));
                SetF(c.Host, "IsDeleted", false);
                FieldInfo scs = F(typeof(AServer), "_serverConnectStatus");
                scs.SetValue(c.Host, Enum.Parse(scs.FieldType, "Connect"));
                SetF(c.Host, "_allTrades", new List<Trade>[] { new List<Trade>() });

                SetF(c.Storage, "_server", c.Host);
                SetF(c.Storage, "NeedToSave", true);
                // backslash matters: LoadTick derives the security name by Split('\\')[2]
                SetF(c.Storage, "_pathName", "Data\\" + c.Id + "Trades");
                SetF(c.Storage, "_securities", new List<Security> { new Security { Name = sym } });
                SetF(c.Storage, "DaysToLoad", c.Id == "R7" || c.Id == "R8" || c.Id == "D" ? 3 : 365);
                // reflection-built storage skips the constructor, the harness provides the saver state
                List<TradeSaveInfo> injected = new List<TradeSaveInfo>();
                SetF(c.Storage, "_tradeSaveInfo", injected);

                typeof(ServerTickStorage).GetEvent("LogMessageEvent").AddEventHandler(c.Storage,
                    new Action<string, LogMessageType>(delegate (string msg, LogMessageType tp)
                    {
                        if (tp == LogMessageType.Error)
                        {
                            lock (c.Errors)
                            {
                                c.ErrorCount++;
                                if (c.Errors.Count < 40) c.Errors.Add(msg);
                            }
                            return;
                        }
                        if (tp != LogMessageType.Warning) return;
                        lock (c.Warns)
                        {
                            c.WarnCount++;
                            if (msg.Contains("watermark")) c.WarnWatermark++;
                            if (c.Warns.Count < 40) c.Warns.Add(msg);
                        }
                    }));

                MethodInfo saver = typeof(ServerTickStorage).GetMethod("TickSaverSpaceInOneFile", BindingFlags.NonPublic | BindingFlags.Instance);
                Thread th = new Thread((ThreadStart)saver.CreateDelegate(typeof(ThreadStart), c.Storage));
                th.IsBackground = true;
                th.CurrentCulture = new CultureInfo("ru-RU");
                t0 = Clock.Elapsed.TotalSeconds;
                th.Start();

                // builds that assign _tradeSaveInfo in the thread body swap the injected reference right after start
                double initDeadline = Clock.Elapsed.TotalSeconds + 0.4;
                while (ReferenceEquals(GetF<List<TradeSaveInfo>>(c.Storage, "_tradeSaveInfo"), injected)
                    && Clock.Elapsed.TotalSeconds < initDeadline) Thread.Sleep(5);
                if (GetF<List<TradeSaveInfo>>(c.Storage, "_tradeSaveInfo") == null) { Verdict(c, "ERROR", "saver state lost"); return; }

                double tl0 = Clock.Elapsed.TotalSeconds;
                c.Storage.LoadTick();
                c.Obs.Add("loadtick_s=" + (Clock.Elapsed.TotalSeconds - tl0).ToString("0.0", CultureInfo.InvariantCulture));
                List<TradeSaveInfo> seeds = GetF<List<TradeSaveInfo>>(c.Storage, "_tradeSaveInfo");
                c.Obs.Add("seeds=" + seeds.Count + (seeds.Count > 0 ? " lastSaveIndex=" + seeds[0].LastSaveIndex : ""));
                if (Clock.Elapsed.TotalSeconds > t0 + 13) { Verdict(c, "ERROR", "LoadTick exceeded wake budget"); return; }

                List<Trade>[] arr = GetF<List<Trade>[]>(c.Host, "_allTrades");
                List<Sched> sched;
                switch (c.Id)
                {
                    case "A": sched = SetupA(c, arr, preset, t0); break;
                    case "B": sched = SetupB(c, arr, t0); break;
                    case "C": sched = SetupC(c, arr, t0); break;
                    case "R7": sched = SetupTail(c, arr, preset, t0); break;
                    case "R8": sched = SetupTail(c, arr, preset, t0); break;
                    case "D": sched = SetupTail(c, arr, preset, t0); break;
                    case "E": sched = SetupE(c, arr, file, t0); break;
                    case "G1": sched = SetupPlain(c, arr, t0); break;
                    case "G2": sched = SetupG2(c, arr, preset, t0); break;
                    case "B1": sched = SetupB1(c, arr, t0); break;
                    case "X": sched = SetupX(c, arr, file, t0); break;
                    case "U2": sched = SetupU2(c, arr, t0); break;
                    case "W": sched = SetupOldMemory(c, arr, t0); break;
                    case "OOO": sched = SetupOldMemory(c, arr, t0); break;
                    default: sched = new List<Sched>(); break;
                }

                Thread schedThread = null;
                if (sched.Count > 0)
                {
                    List<Sched> acts = sched;
                    schedThread = new Thread(() =>
                    {
                        foreach (Sched s in acts)
                        {
                            while (Clock.Elapsed.TotalSeconds < s.At && !MemAbort) Thread.Sleep(20);
                            s.A();
                        }
                    });
                    schedThread.IsBackground = true;
                    schedThread.Start();
                }

                while (Clock.Elapsed.TotalSeconds < t0 + c.Deadline && !MemAbort) Thread.Sleep(200);
                if (schedThread != null) schedThread.Join(6000);
                if (MemAbort) { Verdict(c, "ERROR", "memory abort"); return; }

                switch (c.Id)
                {
                    case "A": EvalFreeze(c, file, 300000, "live tail of 150 trades never written"); break;
                    case "B": EvalHoles(c, file); break;
                    case "C": EvalFreeze(c, file, 400, "50 newest trades lost after full re-trim"); break;
                    case "R7": EvalRepeat(c, file, 50); break;
                    case "R8": EvalRepeat(c, file, 50); break;
                    case "D": EvalRepeat(c, file, 80); break;
                    case "E": EvalE(c, file); break;
                    case "X": EvalX(c, file); break;
                    case "G1": EvalG1(c, file); break;
                    case "G2": EvalG2(c, file); break;
                    case "B1": EvalB1(c, file); break;
                    case "U2": EvalU2(c, file); break;
                    case "W": EvalW(c, file); break;
                    case "OOO": EvalOoo(c, file); break;
                }
            }
            catch (Exception e)
            {
                Verdict(c, "ERROR", "harness " + e.GetType().Name + ": " + e.Message);
            }
        }

        // ---------------- presets (seed files written before LoadTick) ----------------

        static List<Trade> BuildPreset(Case c, string sym, string file)
        {
            List<Trade> tail = new List<Trade>();
            switch (c.Id)
            {
                case "A": // 300k lines inside DaysToLoad=365; tail objects kept for the slot-swap
                {
                    DateTime dt = new DateTime(2026, 5, 1, 9, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 300000; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            if (i >= 299900) tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "B":
                case "C": // 400 saved lines inside the window -> LoadTick seed 400
                {
                    DateTime dt = new DateTime(2026, 12, 1, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 400; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "R7": // 50 lines older than DaysToLoad=3
                {
                    DateTime dt = new DateTime(2026, 11, 25, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 50; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "R8": // same as R7 plus a trailing blank line
                {
                    DateTime dt = new DateTime(2026, 11, 25, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 50; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                        w.WriteLine("");
                    }
                    break;
                }
                case "D": // first 40 lines older than the window, last 40 inside it
                {
                    DateTime oldDt = new DateTime(2026, 11, 25, 10, 0, 0);
                    DateTime recDt = new DateTime(2026, 12, 4, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            Trade t = Mk(sym, oldDt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                        for (int i = 40; i < 80; i++)
                        {
                            Trade t = Mk(sym, recDt.AddMinutes(i - 40), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "E": // empty file
                {
                    File.WriteAllBytes(file, new byte[0]);
                    break;
                }
                case "G2": // 40 saved lines, last one has second=59
                {
                    DateTime dt = new DateTime(2026, 12, 4, 10, 0, 59);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "U2": // 5 normal + a raw IQFeed line (parser leaves micro=0) + a same-Time tie at 2030 + 5 normal tail
                {
                    DateTime dt = new DateTime(2026, 12, 1, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                        w.WriteLine("20261203,101500,100050.5,100,101,C");
                        DateTime tie = new DateTime(2030, 6, 1);
                        w.WriteLine(Mk(sym, tie, 5, 100).GetSaveString());
                        w.WriteLine(Mk(sym, tie, 6, 200).GetSaveString());
                        DateTime tailDt = new DateTime(2026, 12, 2, 10, 0, 0);
                        for (int i = 7; i < 12; i++)
                        {
                            Trade t = Mk(sym, tailDt.AddMinutes(i - 7), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
                case "W":
                case "OOO": // 40 ascending lines inside the window -> watermark 2026-12-01 10:39:00 micro=5
                {
                    DateTime dt = new DateTime(2026, 12, 1, 10, 0, 0);
                    using (StreamWriter w = new StreamWriter(file, false))
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            Trade t = Mk(sym, dt.AddMinutes(i), i, 5);
                            tail.Add(t);
                            w.WriteLine(t.GetSaveString());
                        }
                    }
                    break;
                }
            }
            return tail;
        }

        // ---------------- setups ----------------

        static List<Sched> SetupA(Case c, List<Trade>[] arr, List<Trade> preset, double t0)
        {
            // AServer.cs :1854-1866 swaps the slot for the trimmed tail, then live trades arrive.
            // Watermark 300000 exceeds any post-trim Count -> gate :173 blocks the ticker forever.
            DateTime live = new DateTime(2026, 12, 5, 12, 0, 0);
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                List<Trade> list = new List<Trade>(preset.GetRange(preset.Count - 100, 100));
                for (int i = 0; i < 50; i++) list.Add(Mk(c.Id + "SYM", live.AddSeconds(i), 300000 + i, 5));
                arr[0] = list;
                c.Obs.Add("alltrades=" + list.Count + " seed=300000");
            }));
            return sched;
        }

        static List<Sched> SetupB(Case c, List<Trade>[] arr, double t0)
        {
            // memory holds 500; head-300 removed as the GetRange trim keeps the tail; 400 live arrive
            DateTime baseDt = new DateTime(2026, 12, 1, 10, 0, 0);
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                List<Trade> list = new List<Trade>();
                for (int i = 0; i < 500; i++) list.Add(Mk(c.Id + "SYM", baseDt.AddMinutes(i), i, 5));
                list.RemoveRange(0, 300);
                for (int i = 500; i < 900; i++) list.Add(Mk(c.Id + "SYM", baseDt.AddDays(1).AddMinutes(i), i, 5));
                arr[0] = list;
                c.Obs.Add("alltrades=" + list.Count + " seed=400");
            }));
            return sched;
        }

        static List<Sched> SetupC(Case c, List<Trade>[] arr, double t0)
        {
            DateTime baseDt = new DateTime(2026, 12, 1, 10, 0, 0);
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                List<Trade> list = new List<Trade>();
                for (int i = 0; i < 500; i++) list.Add(Mk(c.Id + "SYM", baseDt.AddMinutes(i), i, 5));
                list.RemoveRange(0, 450);
                arr[0] = list;
                c.Obs.Add("alltrades=" + list.Count + " seed=400");
            }));
            return sched;
        }

        static List<Sched> SetupTail(Case c, List<Trade>[] arr, List<Trade> preset, double t0)
        {
            // memory pre-seeded with the file tail (as if kept), then live trades arrive
            DateTime liveDt = new DateTime(2026, 12, 5, 12, 0, 0);
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                List<Trade> list = new List<Trade>(preset);
                for (int i = 0; i < 10; i++) list.Add(Mk(c.Id + "SYM", liveDt.AddSeconds(i), 1000 + i, 5));
                arr[0] = list;
                c.Obs.Add("alltrades=" + list.Count);
            }));
            return sched;
        }

        static List<Sched> SetupE(Case c, List<Trade>[] arr, string file, double t0)
        {
            DateTime dt = new DateTime(2026, 12, 5, 12, 0, 0);
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                arr[0] = new List<Trade> { Mk(c.Id + "SYM", dt, 7, 5) }; // one trade: hold-back keeps the scan empty
                c.Obs.Add("alltrades=1 empty_file");
            }));
            // after cycle 1 (wake ~15s) delete the seeded empty file: only a new writer can re-create it
            sched.Add(new Sched(t0 + 17.2, () =>
            {
                if (File.Exists(file)) { File.Delete(file); c.Obs.Add("file_deleted"); }
                else c.Obs.Add("file_absent_after_cycle1");
            }));
            return sched;
        }

        static List<Sched> SetupPlain(Case c, List<Trade>[] arr, double t0)
        {
            DateTime baseDt = new DateTime(2026, 12, 4, 10, 0, 0);
            List<Trade> list = new List<Trade>();
            for (int i = 0; i < 100; i++) list.Add(Mk(c.Id + "SYM", baseDt.AddMinutes(i), i, 5));
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () => { arr[0] = list; c.Obs.Add("alltrades=100"); }));
            // between cycle 2 and cycle 3: adding only in the saver quiet window keeps the guard deterministic
            sched.Add(new Sched(t0 + 31.5, () =>
            {
                for (int i = 100; i < 103; i++) list.Add(Mk(c.Id + "SYM", baseDt.AddMinutes(i), i, 5));
                c.Obs.Add("added3@" + (int)Clock.Elapsed.TotalSeconds);
            }));
            return sched;
        }

        static List<Sched> SetupG2(Case c, List<Trade>[] arr, List<Trade> preset, double t0)
        {
            DateTime liveDt = new DateTime(2026, 12, 5, 12, 0, 10); // one second (second=10 != seed second=59)
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () =>
            {
                List<Trade> list = new List<Trade>(preset);
                for (int i = 40; i < 80; i++) list.Add(Mk(c.Id + "SYM", liveDt, i, 0)); // MicroSeconds=0 -> generator
                arr[0] = list;
                c.Obs.Add("alltrades=" + list.Count + " seed=40");
            }));
            return sched;
        }

        static List<Sched> SetupB1(Case c, List<Trade>[] arr, double t0)
        {
            // cold start: the last same-second trade (id7) is held back with MicroSeconds=0, later live trades must flush it
            DateTime secondA = new DateTime(2026, 12, 5, 12, 0, 0);
            List<Sched> sched = new List<Sched>();
            List<Trade> list = new List<Trade>();
            for (int i = 0; i < 8; i++) list.Add(Mk(c.Id + "SYM", secondA, i, 0));
            sched.Add(new Sched(t0 + 2, () =>
            {
                arr[0] = list;
                c.Obs.Add("alltrades=8 same-second micro0");
            }));
            sched.Add(new Sched(t0 + 18, () => { list.Add(Mk(c.Id + "SYM", secondA.AddMinutes(1), 8, 0)); c.Obs.Add("add8"); }));
            sched.Add(new Sched(t0 + 34, () => { list.Add(Mk(c.Id + "SYM", secondA.AddMinutes(2), 9, 0)); c.Obs.Add("add9"); }));
            sched.Add(new Sched(t0 + 50, () => { list.Add(Mk(c.Id + "SYM", secondA.AddMinutes(3), 10, 0)); c.Obs.Add("add10"); }));
            return sched;
        }

        static List<Sched> SetupX(Case c, List<Trade>[] arr, string file, double t0)
        {
            // Many tickers x (gate :173 read -> seed :178 read) gaps per wake pass turn the
            // single ns-gap race of the finding into a bulk, per-wake-deterministic exposure.
            const int Slots = 32;
            const int Per = 4000;
            DateTime baseDt = new DateTime(2026, 12, 4, 10, 0, 0);
            List<Trade>[] fulls = new List<Trade>[Slots];
            List<Trade>[] smalls = new List<Trade>[Slots];
            List<Security> secs = new List<Security>();
            for (int s = 0; s < Slots; s++)
            {
                string symN = c.Id + "S" + s;
                List<Trade> full = new List<Trade>();
                for (int i = 0; i < Per; i++) full.Add(Mk(symN, baseDt.AddMinutes(i), s * Per + i, 5));
                fulls[s] = full;
                smalls[s] = full.GetRange(full.Count - 101, 100); // the view AServer.cs :1861 builds
                secs.Add(new Security { Name = symN });
            }
            List<Trade>[] arrX = new List<Trade>[Slots];
            for (int s = 0; s < Slots; s++) arrX[s] = fulls[s];
            SetF(c.Host, "_allTrades", arrX);
            // watermark inside every small list's range but below full.Count: gate passes on full,
            // the very next seed read throws on small
            SetF(c.Storage, "_securities", secs);
            List<TradeSaveInfo> seedList = GetF<List<TradeSaveInfo>>(c.Storage, "_tradeSaveInfo");
            for (int s = 0; s < Slots; s++)
            {
                TradeSaveInfo tsi = new TradeSaveInfo();
                tsi.NameSecurity = c.Id + "S" + s;
                tsi.LastSaveIndex = 150;
                seedList.Add(tsi);
            }
            c.Obs.Add("slots=" + Slots + " per=" + Per + " lsi=150");

            long swaps = 0;
            Thread hammer = new Thread(() =>
            {
                // production slot-swap :1863 hammered over all slots while the saver walks them
                while (!c.StopX && !MemAbort)
                {
                    if (Clock.Elapsed.TotalSeconds >= t0 + 14.9)
                    {
                        for (int s = 0; s < Slots; s++)
                        {
                            arrX[s] = smalls[s];
                            arrX[s] = fulls[s];
                            swaps++;
                        }
                    }
                    else Thread.Sleep(5);
                }
                for (int s = 0; s < Slots; s++) arrX[s] = fulls[s];
                c.Obs.Add("swaps=" + swaps);
            });
            hammer.IsBackground = true;
            hammer.Start();

            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 60.0, () => { c.StopX = true; hammer.Join(3000); }));
            return sched;
        }

        // ---------------- evaluations ----------------

        static void EvalFreeze(Case c, string file, int baseline, string what)
        {
            int lines = ReadRows(file).Count;
            c.Obs.Add("file_lines=" + lines + " baseline=" + baseline + " errors=" + c.ErrorCount);
            if (lines <= baseline) Verdict(c, "FAIL", "0 new lines: " + what);
            else Verdict(c, "PASS", (lines - baseline) + " new lines written");
        }

        static void EvalHoles(Case c, string file)
        {
            List<string> rows = ReadRows(file);
            HashSet<int> seen = new HashSet<int>(rows.Select(Idx));
            int first = -1, last = -1, holes = 0;
            for (int i = 0; i < 900; i++)
            {
                if (seen.Contains(i)) continue;
                holes++;
                if (first < 0) first = i;
                last = i;
            }
            int dups = DupCount(rows);
            c.Obs.Add("file_lines=" + rows.Count + " holes=" + holes + " first=" + first + " last=" + last + " dups=" + dups);
            // RED loses T400..T699 (300) and holds back the last trade T899 (by design) -> 301 absent
            if (holes == 301 && first == 400 && last == 899 && dups == 0)
                Verdict(c, "FAIL", "300 holes T400..T699 lost by trim shift, last held, 0 dups");
            else if (holes == 1 && first == 899 && dups == 0) Verdict(c, "PASS", "all saved, last held");
            else if (holes == 0 && dups == 0) Verdict(c, "PASS", "no holes, no dups");
            else Verdict(c, "FAIL", holes + " holes, " + dups + " dups");
        }

        static void EvalRepeat(Case c, string file, int presetCount)
        {
            List<string> rows = ReadRows(file);
            int dups = DupCount(rows);
            c.Obs.Add("file_lines=" + rows.Count + " dups=" + dups + " errors=" + c.ErrorCount);
            if (dups >= presetCount) Verdict(c, "FAIL", dups + " duplicate lines: cold start re-wrote the whole tail");
            else if (dups == 0) Verdict(c, "PASS", "no duplicates");
            else Verdict(c, "FAIL", dups + " duplicates");
        }

        static void EvalE(Case c, string file)
        {
            bool exists = File.Exists(file);
            long len = exists ? new FileInfo(file).Length : -1;
            bool deleted = c.Obs.Contains("file_deleted");
            c.Obs.Add("exists_after_cycle2=" + exists + " size=" + len + " errors=" + c.ErrorCount);
            if (deleted && exists) Verdict(c, "FAIL", "empty scan re-created the file (size " + len + ")");
            else if (deleted) Verdict(c, "PASS", "file stays absent on empty scan");
            else Verdict(c, "ERROR", "cycle-1 checkpoint missed");
        }

        static void EvalX(Case c, string file)
        {
            long cnt;
            string aoore;
            lock (c.Errors)
            {
                cnt = c.ErrorCount;
                aoore = c.Errors.FirstOrDefault(m => m.Contains("ArgumentOutOfRangeException"));
            }
            if (Profile == "green")
            { // README GREEN oracle: the hammer ran and the fixed saver logged no error events at all
                long swaps = 0;
                foreach (string o in c.Obs)
                {
                    if (o.StartsWith("swaps=")) swaps = long.Parse(o.Substring(6), CultureInfo.InvariantCulture);
                }
                c.Obs.Add("errors=" + cnt + " swaps=" + swaps);
                if (swaps > 0 && cnt == 0) Verdict(c, "PASS", "hammer ran, zero error events");
                else Verdict(c, "FAIL", "errors=" + cnt + " swaps=" + swaps + " aoore=" + (aoore == null ? "none" : "present"));
                return;
            }
            if (aoore == null)
            {
                c.Obs.Add("errors=" + cnt + " first=" + (c.Errors.Count > 0 ? Head(c.Errors[0]) : "none"));
                Verdict(c, "ERROR", "no AOORE in any window (" + cnt + " other errors)");
                return;
            }
            string site = AooreSite(aoore);
            int fileLines;
            try { fileLines = ReadRows(file).Count; }
            // the throw at the write loop leaks the cycle's StreamWriter: the lock itself is evidence
            catch (IOException) { fileLines = -1; c.Obs.Add("file_locked_by_leaked_writer"); }
            c.Obs.Add("errors=" + cnt + " site=" + site + " file_lines=" + fileLines);
            // stack line varies between seed-read and write-loop sites; only the OBS line carries it
            Verdict(c, "FAIL", "AOORE spam caught by saver catch :208 (site in OBS)");
        }

        static void EvalG1(Case c, string file)
        {
            List<string> rows = ReadRows(file);
            int dups = DupCount(rows);
            c.Obs.Add("file_lines=" + rows.Count + " dups=" + dups);
            if (rows.Count == 102 && dups == 0) Verdict(c, "PASS", "102 lines, every line once, last held");
            else Verdict(c, "FAIL", rows.Count + " lines, " + dups + " dups");
        }

        static void EvalG2(Case c, string file)
        {
            List<string> rows = ReadRows(file);
            List<int> micros = rows.Skip(40).Select(r => int.Parse(r.Split(',')[5], CultureInfo.InvariantCulture)).ToList();
            bool mono = micros.Count == 39 && micros[0] == 10;
            for (int i = 1; mono && i < micros.Count; i++) if (micros[i] != micros[i - 1] + 10) mono = false;
            int dups = DupCount(rows);
            c.Obs.Add("file_lines=" + rows.Count + " micro_first=" + (micros.Count > 0 ? micros[0] : -1)
                + " micro_last=" + (micros.Count > 0 ? micros[micros.Count - 1] : -1) + " dups=" + dups);
            if (mono && dups == 0) Verdict(c, "PASS", "microsteps 10..390 monotone, no dups");
            else Verdict(c, "FAIL", "micro order broken or " + dups + " dups");
        }

        static void EvalB1(Case c, string file)
        {
            List<string> rows = ReadRows(file);
            HashSet<int> seen = new HashSet<int>(rows.Select(Idx));
            int missing = 0, first = -1;
            for (int id = 0; id < 10; id++)
            {
                if (seen.Contains(id)) continue;
                missing++;
                if (first < 0) first = id;
            }
            int dups = DupCount(rows);
            c.Obs.Add("file_lines=" + rows.Count + " missing0_9=" + missing + " first_missing=" + first + " dups=" + dups + " errors=" + c.ErrorCount);
            // id10 is the current hold-back by design; wake t0+60 must have flushed ids 0..9
            if (missing == 0 && dups == 0) Verdict(c, "PASS", "hold-back flushed by a later cycle, ids 0..9 present once");
            else Verdict(c, "FAIL", missing + " of ids 0..9 missing (first=" + first + "), dups=" + dups);
        }

        // ---------------- gap cases ----------------

        static List<Sched> SetupU2(Case c, List<Trade>[] arr, double t0)
        {
            // memory stays empty: the oracle is the seeded watermark plus the untouched 13-line file
            c.Obs.Add("alltrades=0 memory_empty");
            return new List<Sched>();
        }

        static List<Sched> SetupOldMemory(Case c, List<Trade>[] arr, double t0)
        {
            // memory sits below the file watermark: the saver must warn about it and never append it
            List<Trade> list = new List<Trade>();
            DateTime dt = new DateTime(2026, 11, 30, 8, 0, 0);
            for (int i = 0; i < 20; i++) list.Add(Mk(c.Id + "SYM", dt.AddMinutes(i), i, 5));
            List<Sched> sched = new List<Sched>();
            sched.Add(new Sched(t0 + 2, () => { arr[0] = list; c.Obs.Add("alltrades=20 older-than-watermark"); }));
            return sched;
        }

        // seed watermark as the engine stored it; RED builds lack LastSaveMicroSeconds and read micro=-1
        static string SeedOf(Case c, out int micro)
        {
            micro = -1;
            List<TradeSaveInfo> seeds = GetF<List<TradeSaveInfo>>(c.Storage, "_tradeSaveInfo");
            if (seeds == null || seeds.Count == 0) return "none";
            DateTime t = seeds[0].LastSaveObjectTime;
            try { micro = (int)F(typeof(TradeSaveInfo), "LastSaveMicroSeconds").GetValue(seeds[0]); }
            catch (InvalidOperationException) { }
            return t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        static void EvalU2(Case c, string file)
        {
            int micro;
            string seed = SeedOf(c, out micro);
            int lines = ReadRows(file).Count;
            c.Obs.Add("seed=" + seed + " micro=" + micro + " file_lines=" + lines
                + " warns=" + c.WarnWatermark + " errors=" + c.ErrorCount);
            if (seed == "2030-06-01 00:00:00" && micro == 200 && lines == 13 && c.ErrorCount == 0)
                Verdict(c, "PASS", "forward-max seed, tie micro 200 from later line, no midnight pull-back, future watermark froze appends");
            else Verdict(c, "FAIL", "seed=" + seed + " micro=" + micro + " lines=" + lines + " errors=" + c.ErrorCount);
        }

        static void EvalW(Case c, string file)
        {
            int micro;
            string seed = SeedOf(c, out micro);
            int lines = ReadRows(file).Count;
            c.Obs.Add("warns=" + c.WarnWatermark + " file_lines=" + lines + " watermark=" + seed + ":" + micro
                + " errors=" + c.ErrorCount);
            // two wakes inside the 40s deadline, one watermark Warning each
            if (c.WarnWatermark == 2 && lines == 40 && seed == "2026-12-01 10:39:00" && micro == 5 && c.ErrorCount == 0)
                Verdict(c, "PASS", "exactly one watermark Warning per cycle (2/2), zero append, watermark unchanged");
            else Verdict(c, "FAIL", "warns=" + c.WarnWatermark + " lines=" + lines + " watermark=" + seed + ":" + micro + " errors=" + c.ErrorCount);
        }

        static void EvalOoo(Case c, string file)
        {
            int micro;
            string seed = SeedOf(c, out micro);
            int lines = ReadRows(file).Count;
            c.Obs.Add("file_lines=" + lines + " watermark=" + seed + ":" + micro + " errors=" + c.ErrorCount);
            if (lines == 40 && seed == "2026-12-01 10:39:00" && micro == 5 && c.ErrorCount == 0)
                Verdict(c, "PASS", "older-than-watermark memory not appended, watermark unchanged");
            else Verdict(c, "FAIL", "lines=" + lines + " watermark=" + seed + ":" + micro + " errors=" + c.ErrorCount);
        }

        // CTOR-SMOKE: real constructor must own the save state before any harness injection
        static void CtorSmoke(Case c)
        {
            Bug0936Host host = (Bug0936Host)UO(typeof(Bug0936Host));
            SetF(host, "IsDeleted", false);
            // production always sets a realization before creating the storage; ServerNameUnique dereferences it
            SetF(host, "_serverRealization", UO(typeof(OsEngine.Market.Servers.BybitData.BybitDataServerRealization)));
            ServerTickStorage st;
            try { st = new ServerTickStorage(host); }
            catch (Exception e)
            {
                c.Obs.Add("ctor_throw_site=" + AooreSite(e.ToString()));
                Verdict(c, "ERROR", "constructor threw " + e.GetType().Name + ": " + Head(e.Message));
                return;
            }
            List<TradeSaveInfo> state = null;
            string readErr = "";
            try { state = GetF<List<TradeSaveInfo>>(st, "_tradeSaveInfo"); }
            catch (Exception re) { readErr = re.GetType().Name; }
            SetF(host, "IsDeleted", true);
            c.Obs.Add("state=" + (state == null ? "null" : state.Count.ToString()));
            if (state != null && state.Count == 0) { Verdict(c, "PASS", "_tradeSaveInfo non-null and empty right after constructor"); return; }
            if (state == null) { Verdict(c, "FAIL", "_tradeSaveInfo null right after constructor (read_err=" + readErr + ")"); return; }
            Verdict(c, "FAIL", "constructor pre-seeded " + state.Count + " entries");
        }

        // ---------------- helpers ----------------

        static void Verdict(Case c, string status, string detail) { c.Status = status; c.Detail = detail; }

        static Trade Mk(string sym, DateTime time, int idx, int micro)
        {
            return new Trade
            {
                SecurityNameCode = sym,
                Time = time,
                Price = 1000m + idx,
                Volume = 1m,
                Side = Side.Buy,
                MicroSeconds = micro,
            };
        }

        static object UO(Type t) { return RuntimeHelpers.GetUninitializedObject(t); }

        static FieldInfo F(Type t, string name)
        {
            while (t != null)
            {
                FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
                t = t.BaseType;
            }
            throw new InvalidOperationException("field not found: " + name);
        }

        static void SetF(object o, string name, object v) { F(o.GetType(), name).SetValue(o, v); }

        static T GetF<T>(object o, string name) { return (T)F(o.GetType(), name).GetValue(o); }

        static List<string> ReadRows(string file)
        {
            if (!File.Exists(file)) return new List<string>();
            return File.ReadAllLines(file).Where(l => l.Trim().Length > 0).ToList();
        }

        static int Idx(string row)
        {
            return (int)(decimal.Parse(row.Split(',')[2], CultureInfo.InvariantCulture) - 1000m);
        }

        static int DupCount(List<string> rows)
        {
            HashSet<int> seen = new HashSet<int>();
            int d = 0;
            foreach (string r in rows) if (!seen.Add(Idx(r))) d++;
            return d;
        }

        static string AooreSite(string msg)
        {
            foreach (string l in msg.Split('\n'))
            {
                string t = l.Trim();
                if (t.StartsWith("at OsEngine")) return t.TrimEnd('\r');
            }
            return "unknown";
        }

        static string Head(string s)
        {
            string t = s.Split('\n')[0];
            return t.Length > 80 ? t.Substring(0, 80) : t;
        }

        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }
    }
}
