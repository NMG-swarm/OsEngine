// bug-0933-analog units for TesterServer.ReadFile (binary QScalp depth loader): its catch swallows
// parse exceptions with no log line, so a corrupt file is rejected in total silence (base tip 35a89cd,
// silent return introduced by 6fa2bac88). TZ U1: catch (Exception error) + one Error SendLogMessage
// naming the file, the path, the exception type and its message, then the same return.
// The oracle asserts the FIXED behaviour, so the base run is RED at T1/T3 by design; T2/T4 are
// characterization guards that pass on both legs and prove the oracle discriminates.
// Fixture corrupt file: raw prefix "QScalp History Data" + version byte 4 + appName string + EOF.
// ReadFileHeader hits EOF on the second ReadString (comment) -> EndOfStreamException (RED-pinned
// by the FirstChance probe below). GREEN prediction, fixed in this text, not asserted today:
// T1 -> exactly 1 Error line with file name, full path, "EndOfStreamException" and a message tail.
// T3 (one corrupt file, start==end, ReadFile called for both boundary roles) -> exactly 2 Error lines,
// one per call, no dedup (multiplicativity ceiling of the fix).
// Log sink = TesterServer.LogMessageEvent (Action<string, LogMessageType>), (text, type) pairs.
// Canon harness: GetUninitializedObject(TesterServer) + reflection LoadMarketDepthFromFolder.
// Local RED stand for the code session; production TesterServer.cs is untouched by this commit.
// Exit: 0 = all checks pass, 1 = any FAIL (expected RED exit on base), 3 = harness error.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using OsEngine.Entity;
using OsEngine.Logging;
using OsEngine.Market.Servers.Tester;
using OsEngine.OsData.BinaryEntity;

namespace Bug0932TesterDepthRejectUnits
{
    internal static class Program
    {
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

        private static readonly List<string> Matrix = new List<string>();

        private static readonly string TempRoot =
            Path.Combine(Path.GetTempPath(), "opencode", "bug-0932");

        private static int _failCount;

        private static int _testFails;

        private static int Main(string[] args)
        {
            string leg = args.Length > 0 ? args[0].Trim().ToUpperInvariant() : "LEG?";

            Console.WriteLine("== bug-0932 tester-depth-reject units | LEG=" + leg + " ==");
            try
            {
                string enginePath = typeof(TesterServer).Assembly.Location;
                string engineSha;
                using (SHA256 sha = SHA256.Create())
                using (FileStream stream = File.OpenRead(enginePath))
                {
                    engineSha = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                }
                Console.WriteLine("OBS  OsEngine.dll sha256 = " + engineSha);
            }
            catch (Exception shaError)
            {
                Console.WriteLine("OBS  OsEngine.dll sha256 unavailable: " + shaError.Message);
            }

            try
            {
                Run("T1", "RED core: valid SINA + truncated SINB binary; base = silent catch 0 lines (FAIL by design), fix = exactly 1 Error line with name+path+EndOfStreamException+message; registries and SINA bounds identical on both legs", T1);
                Run("T2", "BC: two valid QScalp files -> 0 log lines, one security, exact TimeStart/TimeEnd across day boundary; identical on both legs", T2);
                Run("T3", "multiplicativity upper edge: single corrupt file -> ReadFile called twice (start==end), fix = exactly 2 Error lines no dedup; base FAILs with 0", T3);
                Run("T4", "scope boundary: plain text .Quotes.bin -> GetDataStream null early return untouched 0 lines; locked-file open failure still propagates IOException (File.OpenRead outside try)", T4);
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS ERROR: " + error);
                return 3;
            }

            try
            {
                if (Directory.Exists(TempRoot))
                {
                    Directory.Delete(TempRoot, true);
                }
            }
            catch (Exception cleanupError)
            {
                Console.WriteLine("CLEANUP WARNING: " + cleanupError.Message);
            }

            Console.WriteLine();
            Console.WriteLine("== MATRIX (bug-0932 " + leg + ") ==");
            foreach (string row in Matrix)
            {
                Console.WriteLine(row);
            }

            Console.WriteLine("FAILS=" + _failCount);
            return _failCount == 0 ? 0 : 1;
        }

        // ---------- fixtures ----------

        // Fixed folder names keep two runs of the same matrix byte-identical (MATRIX_SHA determinism).
        private static string MakeFolder(string testId)
        {
            string folder = Path.Combine(TempRoot, testId);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
            Directory.CreateDirectory(folder);
            return folder;
        }

        // Valid v4 Quotes file, layout mirrors ReadFileHeader/ReadQuotesFile of TesterServer:
        // prefix, version, appName, comment, Int64 header time, streamCount=1, Quotes stream,
        // security name with 5 colon parts (price step at index 4), then delta frames.
        // Frame 1: +0ms from header time, levels [+100000/+5 ask, +10/-3 bid].
        // Frame 2: +5500ms, level [0/+7 ask]. EOF ends the growing-frame loop.
        private static void WriteValidQuotes(string path, DateTime headerTime, string securityName)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (DataBinaryWriter w = new DataBinaryWriter(ms))
                {
                    w.Write(Encoding.UTF8.GetBytes("QScalp History Data"));
                    w.Write((byte)4);
                    w.Write("TesterUnits");
                    w.Write("");
                    w.Write(headerTime.Ticks);
                    w.Write((byte)1);
                    w.Write((byte)0x10); // StreamType.Quotes
                    w.Write(securityName);

                    w.WriteGrowing(0);
                    Leb128.WriteLeb128(w, 2);
                    Leb128.WriteLeb128(w, 100000);
                    Leb128.WriteLeb128(w, 5);
                    Leb128.WriteLeb128(w, 10);
                    Leb128.WriteLeb128(w, -3);

                    w.WriteGrowing(5500);
                    Leb128.WriteLeb128(w, 1);
                    Leb128.WriteLeb128(w, 0);
                    Leb128.WriteLeb128(w, 7);

                    w.Flush();
                    File.WriteAllBytes(path, ms.ToArray());
                }
            }
        }

        // Truncated file: valid prefix and version and appName, then EOF inside the comment ReadString.
        private static void WriteTruncatedQuotes(string path)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (DataBinaryWriter w = new DataBinaryWriter(ms))
                {
                    w.Write(Encoding.UTF8.GetBytes("QScalp History Data"));
                    w.Write((byte)4);
                    w.Write("TesterUnits");
                    w.Flush();
                    File.WriteAllBytes(path, ms.ToArray());
                }
            }
        }

        // Deterministic constant frames: day1 10:00:00.000, second frame 10:00:05.500.
        private static readonly DateTime Day1 = new DateTime(2026, 1, 1, 10, 0, 0);

        private static readonly DateTime Day2 = new DateTime(2026, 1, 2, 10, 0, 0);

        private static readonly DateTime Day1End = new DateTime(2026, 1, 1, 10, 0, 5, 500);

        private static readonly DateTime Day2End = new DateTime(2026, 1, 2, 10, 0, 5, 500);

        // ---------- helpers ----------

        private static TesterServer NewUninitializedServer(List<LogEntry> sink)
        {
            TesterServer server = (TesterServer)RuntimeHelpers.GetUninitializedObject(typeof(TesterServer));
            server.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                sink.Add(new LogEntry(message, type));
            };
            return server;
        }

        private static void InvokeLoad(TesterServer server, string folder)
        {
            MethodInfo load = typeof(TesterServer).GetMethod(
                "LoadMarketDepthFromFolder", BindingFlags.Instance | BindingFlags.NonPublic);
            if (load == null)
            {
                throw new InvalidOperationException("LoadMarketDepthFromFolder not found on TesterServer");
            }
            load.Invoke(server, new object[] { folder });
        }

        private static Exception InvokeReadFileAndCapture(TesterServer server, string file, SecurityTester securityTester, out SecurityTester updated)
        {
            MethodInfo read = typeof(TesterServer).GetMethod(
                "ReadFile", BindingFlags.Instance | BindingFlags.NonPublic);
            if (read == null)
            {
                throw new InvalidOperationException("ReadFile not found on TesterServer");
            }
            object[] argv = new object[] { file, securityTester };
            try
            {
                read.Invoke(server, argv);
                updated = (SecurityTester)argv[1];
                return null;
            }
            catch (TargetInvocationException tie)
            {
                updated = (SecurityTester)argv[1];
                return tie.InnerException;
            }
        }

        private static SecurityTester BareSecurityTester(string name)
        {
            SecurityTester tester = new SecurityTester();
            tester.Security = new Security();
            tester.Security.Name = name;
            tester.Security.Lot = 1;
            tester.Security.NameClass = "TestClass";
            tester.Security.PriceStep = 1;
            tester.Security.PriceStepCost = 1;
            tester.Security.VolumeStep = 1;
            return tester;
        }

        // Rejection-line marker independent of localization: Error type + the corrupt file name inside
        private static bool IsRejectLine(LogEntry entry, string corruptFileName)
        {
            return entry.Type == LogMessageType.Error && entry.Text.Contains(corruptFileName);
        }

        private static int RejectCount(List<LogEntry> sink, string corruptFileName)
        {
            int count = 0;
            foreach (LogEntry entry in sink)
            {
                if (IsRejectLine(entry, corruptFileName))
                {
                    count++;
                }
            }
            return count;
        }

        private static int ErrorCount(List<LogEntry> sink)
        {
            int count = 0;
            foreach (LogEntry entry in sink)
            {
                if (entry.Type == LogMessageType.Error)
                {
                    count++;
                }
            }
            return count;
        }

        private static void DumpSink(List<LogEntry> sink)
        {
            Console.WriteLine("  sink lines: " + sink.Count);
            foreach (LogEntry entry in sink)
            {
                string single = entry.Text.Replace("\r", "\\r").Replace("\n", "\\n");
                if (single.Length > 220)
                {
                    single = single.Substring(0, 220) + "...";
                }
                Console.WriteLine("  [" + entry.Type + "] " + single);
            }
        }

        private static string SecuritiesNames(TesterServer server)
        {
            if (server.SecuritiesTester == null)
            {
                return "<null>";
            }
            List<string> names = new List<string>();
            foreach (SecurityTester tester in server.SecuritiesTester)
            {
                names.Add(tester.Security.Name);
            }
            return string.Join(",", names);
        }

        private static SecurityTester FindSecurity(TesterServer server, string name)
        {
            foreach (SecurityTester tester in server.SecuritiesTester)
            {
                if (tester.Security.Name == name)
                {
                    return tester;
                }
            }
            return null;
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

        private static void Observe(string label, string value)
        {
            Console.WriteLine("  OBS  " + label + " = " + value);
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
            Matrix.Add(id + " " + verdict + " " + _testFails);
        }

        // ---------- tests ----------

        // T1 (RED core): folder = valid SINA.2026-01-01 + truncated SINB.2026-01-02 (endFile boundary).
        // Base: silent catch -> 0 lines about SINB (this FAIL is the RED evidence).
        // Fix: exactly 1 Error line naming the file, path, EndOfStreamException, message; return kept,
        // so registries and SINA bounds are identical on both legs.
        private static void T1()
        {
            string folder = MakeFolder("t1");
            string validFile = Path.Combine(folder, "SINA.2026-01-01.Quotes.bin");
            string corruptFile = Path.Combine(folder, "SINB.2026-01-02.Quotes.bin");
            WriteValidQuotes(validFile, Day1, "SINA:MOEX:SPAA:0:1");
            WriteTruncatedQuotes(corruptFile);

            // Fixture self-check: independent reader over the corrupt bytes proves the throw site.
            try
            {
                using (BinaryReader br = new BinaryReader(new MemoryStream(File.ReadAllBytes(corruptFile))))
                {
                    br.ReadBytes(Encoding.UTF8.GetByteCount("QScalp History Data"));
                    Check(br.ReadByte() == 4, "fixture: version byte 4", "read");
                    br.ReadString();
                    br.ReadString();
                    Check(false, "fixture: EOF inside comment ReadString must throw", "no exception");
                }
            }
            catch (EndOfStreamException eof)
            {
                Observe("fixture throw", eof.GetType().FullName);
            }

            // Engine path probe: FirstChance pins the actual exception type inside ReadFile's catch.
            List<string> thrown = new List<string>();
            EventHandler<FirstChanceExceptionEventArgs> hook = delegate (object s, FirstChanceExceptionEventArgs e)
            {
                thrown.Add(e.Exception.GetType().Name);
            };
            AppDomain.CurrentDomain.FirstChanceException += hook;
            List<LogEntry> probeSink = new List<LogEntry>();
            TesterServer probeServer = NewUninitializedServer(probeSink);
            SecurityTester probed;
            Exception escaped = InvokeReadFileAndCapture(probeServer, corruptFile, BareSecurityTester("SINB"), out probed);
            AppDomain.CurrentDomain.FirstChanceException -= hook;
            Observe("probe escaped exception", escaped == null ? "none (swallowed by catch)" : escaped.GetType().FullName);
            Observe("probe first-chance types", thrown.Count == 0 ? "<none>" : string.Join(",", thrown.ToArray()));
            Check(thrown.Contains("EndOfStreamException"),
                "RED pin: catch receives EndOfStreamException on the truncated header (GREEN line must name this type)",
                string.Join(",", thrown.ToArray()));

            List<LogEntry> sink = new List<LogEntry>();
            TesterServer server = NewUninitializedServer(sink);
            InvokeLoad(server, folder);
            DumpSink(sink);

            int reject = RejectCount(sink, "SINB.2026-01-02.Quotes.bin");
            Observe("reject-lines(SINB)", reject.ToString());
            Observe("sink-total", sink.Count.ToString());
            Observe("securities", SecuritiesNames(server));

            Check(reject == 1 && ErrorCount(sink) == 1,
                "exactly 1 Error line for the truncated file, no other Error lines (0 on base = RED)",
                "reject=" + reject + " errors=" + ErrorCount(sink));
            Check(SecuritiesNames(server) == "SINA,SINB",
                "both papers survive with the silent rejection outcome unchanged (both legs)", SecuritiesNames(server));

            SecurityTester sina = FindSecurity(server, "SINA");
            Check(sina != null && sina.TimeStart == Day1 && sina.TimeEnd == Day1End,
                "valid SINA loaded with exact bounds (both legs)", sina == null ? "<null>" : sina.TimeStart.ToString("s") + ".." + sina.TimeEnd.ToString("s"));
            SecurityTester sinb = FindSecurity(server, "SINB");
            Check(sinb != null && sinb.TimeStart == DateTime.MinValue && sinb.TimeEnd == DateTime.MinValue,
                "rejected SINB keeps unset boundaries, return semantics kept (both legs)",
                sinb == null ? "<null>" : sinb.TimeStart.ToString("s") + ".." + sinb.TimeEnd.ToString("s"));
            Check(server.TimeMin == Day1 && server.TimeMax == Day1End,
                "period summary uses only the valid paper (both legs)",
                server.TimeMin.ToString("s") + ".." + server.TimeMax.ToString("s"));

            foreach (LogEntry entry in sink)
            {
                if (!IsRejectLine(entry, "SINB.2026-01-02.Quotes.bin"))
                {
                    continue;
                }
                Check(entry.Text.Contains(corruptFile), "reject line contains the full path (GREEN gate)", "path");
                Check(entry.Text.Contains("EndOfStreamException"), "reject line names the exception type (GREEN gate)", "type");
                int idx = entry.Text.IndexOf("EndOfStreamException", StringComparison.Ordinal);
                Check(idx >= 0 && idx + "EndOfStreamException".Length < entry.Text.TrimEnd().Length,
                    "reject line carries a non-empty exception message tail after the type (GREEN gate)", "tail");
                Check(!entry.Text.Contains("\n") && !entry.Text.Contains("\r"),
                    "reject line is one physical line (GREEN gate)", "line shape");
            }
        }

        // T2 (BC): only valid files, two days of the same paper. 0 lines and exact merged bounds on
        // both legs: the fix adds nothing on the happy path, the silent happy path is preserved.
        private static void T2()
        {
            string folder = MakeFolder("t2");
            WriteValidQuotes(Path.Combine(folder, "SINA.2026-01-01.Quotes.bin"), Day1, "SINA:MOEX:SPAA:0:1");
            WriteValidQuotes(Path.Combine(folder, "SINA.2026-01-02.Quotes.bin"), Day2, "SINA:MOEX:SPAA:0:1");

            List<LogEntry> sink = new List<LogEntry>();
            TesterServer server = NewUninitializedServer(sink);
            InvokeLoad(server, folder);
            DumpSink(sink);

            Observe("securities", SecuritiesNames(server));
            Observe("TimeMin", server.TimeMin.ToString("s"));
            Observe("TimeMax", server.TimeMax.ToString("s"));
            Check(sink.Count == 0, "valid folder produces zero log lines (both legs)", sink.Count.ToString());
            Check(SecuritiesNames(server) == "SINA", "one merged paper", SecuritiesNames(server));
            SecurityTester sina = FindSecurity(server, "SINA");
            Check(sina != null && sina.TimeStart == Day1 && sina.TimeEnd == Day2End,
                "merged bounds exact: first frame of day1 to last frame of day2",
                sina == null ? "<null>" : sina.TimeStart.ToString("s") + ".." + sina.TimeEnd.ToString("s"));
            Check(server.TimeMin == Day1 && server.TimeMax == Day2End,
                "server period equals merged bounds", server.TimeMin.ToString("s") + ".." + server.TimeMax.ToString("s"));
        }

        // T3 (multiplicativity upper edge): one corrupt file in the folder -> startFile == endFile,
        // LoadMarketDepthFromFolder calls ReadFile twice (boundary loop start + end).
        // Base: 0 lines (RED FAIL). Fix: exactly 2 Error lines, one per call, no dedup (TZ: multiplicativity
        // ceiling; reload repeats the pair, that is correct per 2418 PR-notes precedent).
        private static void T3()
        {
            string folder = MakeFolder("t3");
            WriteTruncatedQuotes(Path.Combine(folder, "SINB.2026-01-02.Quotes.bin"));

            List<LogEntry> sink = new List<LogEntry>();
            TesterServer server = NewUninitializedServer(sink);
            InvokeLoad(server, folder);
            DumpSink(sink);

            int reject = RejectCount(sink, "SINB.2026-01-02.Quotes.bin");
            Observe("reject-lines(SINB)", reject.ToString());
            Observe("securities", SecuritiesNames(server));
            Check(reject == 2 && ErrorCount(sink) == 2,
                "exactly 2 Error lines for the double ReadFile call, no dedup (0 on base = RED)",
                "reject=" + reject + " errors=" + ErrorCount(sink));
            Check(SecuritiesNames(server) == "SINB",
                "single rejected paper still registered (both legs)", SecuritiesNames(server));
            SecurityTester sinb = FindSecurity(server, "SINB");
            Check(sinb != null && sinb.TimeStart == DateTime.MinValue && sinb.TimeEnd == DateTime.MinValue,
                "paper keeps unset boundaries (both legs)",
                sinb == null ? "<null>" : sinb.TimeStart.ToString("s") + ".." + sinb.TimeEnd.ToString("s"));
            Check(server.TimeMin == DateTime.MinValue && server.TimeMax == DateTime.MinValue,
                "period summary stays empty for an all-rejected folder (both legs)",
                server.TimeMin.ToString("s") + ".." + server.TimeMax.ToString("s"));
        }

        // T4 (scope boundary): plain text .Quotes.bin passes the name/date gate, GetDataStream returns
        // null (no raw prefix, gzip/deflate decode of text fails or mismatches) -> silent return at the
        // null-stream gate, a path the fix does not touch: 0 lines on both legs. The locked-file probe
        // pins that File.OpenRead stays outside the try: the open failure still propagates unchanged.
        private static void T4()
        {
            string folder = MakeFolder("t4");
            File.WriteAllText(Path.Combine(folder, "X.2026-01-01.Quotes.bin"),
                "This folder entry is a plain text note, not a QScalp binary file." + Environment.NewLine);

            List<LogEntry> sink = new List<LogEntry>();
            TesterServer server = NewUninitializedServer(sink);
            InvokeLoad(server, folder);
            DumpSink(sink);

            Observe("securities", SecuritiesNames(server));
            Check(sink.Count == 0, "text file yields zero log lines on the untouched early-return path (both legs)", sink.Count.ToString());
            Check(SecuritiesNames(server) == "X",
                "paper still registered after the prefix null-return (both legs)", SecuritiesNames(server));

            string lockedFile = Path.Combine(folder, "LOCK.2026-01-03.Quotes.bin");
            WriteValidQuotes(lockedFile, Day1, "LOCK:MOEX:SPAA:0:1");
            Exception escaped;
            using (FileStream hold = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                SecurityTester probed;
                escaped = InvokeReadFileAndCapture(server, lockedFile, BareSecurityTester("LOCK"), out probed);
            }
            Observe("locked-file escaped exception", escaped == null ? "none" : escaped.GetType().FullName);
            Check(escaped is IOException,
                "locked file still throws out of ReadFile: File.OpenRead stays outside the catch (both legs)",
                escaped == null ? "none" : escaped.GetType().FullName);
        }
    }
}
