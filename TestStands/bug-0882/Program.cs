// bug-0882 RED units: axis bounds overflow sites left outside PR 2402 (RED stage, tests-only).
// Mechanism (BUG-0863): double axis bounds outside decimal representability overflow the
// WinForms.DataVisualization (double)->decimal cast on the next paint/recompose, outside engine try/catch.
// Corpus (predictions from Artifacts/Tasks/bug-0882/tz-bug-0882.md, not observed behavior):
//   T0      AxisBoundsGuard.TryFiniteBounds contract re-run (threshold 7.9e28, order).
//   R1-C    ChartClusterPainter.ResizeYAxis empty window leak: firstPos==lastPos via fractional
//           ScaleView.Size + clamp; sentinel pair must leak to AxisX2 (pre-seed must not survive).
//   R1-Cb   pass1: empty-window inverted leak persists and all probed channels stay silent (min>max
//           short-circuits FillLabels - fact). pass2: ordered 2^96/100 pair via the same :1517
//           assignment leaks identically; X2 cast channels are skipped on base, so the op_Explicit
//           crash anchor stays with R2/R3 (same dll, same mechanism, Y/Y2 frames).
//   R2-Ja   legacy JournalUi PaintProfitOnChart sites :1508/:1531: nullLine pins minYval=0, so the
//           fixture sets equity max M with padded = 1.05*M < dm (op_Add survives); (double) lands on
//           2^96 and both profit areas get it; no inline Error. (Reviewer-example dm-1.4e13/+1e13
//           aborts at :1498 op_Add because chartHeigh = max-0 > dm/1.05 - probe-verified deviation.)
//   R2-Jv   PaintValuesVolume site :1995: Convert.ToDouble(v+v*0.05m) == 2^96 assigned, no Error;
//           deferred recast throws. Clean single-site anchor.
//   R2-Jb   PaintDrawDown site :2258/2264-65: double padding assigns axisMin=-8.319e28; dd% :2316
//           op overflow is out-of-scope noise with exactly one Error; deferred recast throws.
//   R3-O    OptimizerUi PaintSeriesResultsChart :4491: metric dm-1 assigns AxisY.Maximum=2^96
//           (SuppressExceptions on the chart does not cover recompose); deferred recast throws.
//   R3-R    OptimizerReportUi :1304 mirror of R3-O.
//   R4-*    canonical boundary snapshots on valid fixtures for all 10 sites (bit-identical BC line).
//   R5      flat cluster window of one real price assigned silently, zero Error, both modes.
//   U8      reject-branch taxonomy: one Error per painter call (sentinel, flat>bound, flat-0,
//           negative-flat probe), non-zoom pass, equity reject on all 4 areas, volume Interval
//           untouched on reject. Flat<=0 is a declared behavior change: base assigned silently,
//           the fix logs one Error.
// MATRIX self-assert: the canon digest must equal the active mode pin; mismatch fails the run.
// Exit: 0 = matrix matched the active mode, 1 = row mismatch, 3 = harness infrastructure error.

using OsEngine.Charts;
using OsEngine.Charts.ClusterChart;
using OsEngine.Charts.CandleChart;
using OsEngine.Entity;
using OsEngine.Journal;
using OsEngine.Logging;
using OsEngine.OsOptimizer;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Forms.DataVisualization.Charting;
using System.Windows.Forms.Integration;
using Dgv = System.Windows.Forms.DataGridView;

namespace Bug0882RedUnits
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            TestSuite.GreenRun = args.Length > 0 && args[0] == "green";
            Thread sta = new Thread(() => Environment.ExitCode = TestSuite.Execute());
            sta.SetApartmentState(ApartmentState.STA);
            sta.IsBackground = false;
            sta.Start();
            sta.Join();
            return Environment.ExitCode;
        }
    }

    internal static class TestSuite
    {
        internal static bool GreenRun;

        internal static int _failures;
        internal static readonly StringBuilder Canon = new StringBuilder();

        // FirstChance overflow watch, armed only inside library probes (0863 RG5 pattern).
        internal static volatile bool ProbeWindow;
        internal static readonly List<Exception> ProbeOverflows = new List<Exception>();

        // every OverflowException seen by the process, probes included (discrimination evidence)
        internal static int OverflowTotal;

        // G1: the canon digest of each mode is pinned; a drift is a hard failure, not a report detail.
        // red re-pin 2026-12-05: U8/T0/DD0/CLUSTER taxonomy rows added over the immutable RED commit 055c061f
        internal const string ExpectedMatrixRed = "b5a721432059c0dcb0a94dd69608e2e71a300df49669804e718bce2bc25e3797";
        // green re-pin 2026-12-05: supersedes 90f86868f6702fed19e63c2a271de4f1f931c3cdcd3d5f32b3a40f434cd43818 (pre-U8 harness)
        internal const string ExpectedMatrixGreen = "a7f92c94d854cd0e26174ff0ef16b3553666f292523e00cbc1a8d6cfb08fdfe8";

        // probe-verified numeric anchors (Artifacts/Tasks/bug-0882/probe/b0882probe.cs)
        internal static readonly Decimal Dm = Decimal.MaxValue; // 79228162514264337593543950335
        internal static readonly double D2Pow96 = (double)Decimal.MaxValue; // exactly 2^96, recast throws

        internal const Decimal VolNearMax = 75455392870727939612899000300m; // v*1.05 = dm-1e12+20 in throw window
        internal const Decimal EqP1 = 75455392870727939612899000300m;       // equity max M; nullLine pins min=0; padded=1.05M fits decimal
        internal const Decimal EqP2 = 0m;
        internal const Decimal DdProfit = -79228162514254337593543950335m; // -(dm-1e13)

        internal static int Execute()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Console.WriteLine("FATAL unhandled: " + e.ExceptionObject);
                Environment.ExitCode = 3;
                Environment.Exit(3);
            };
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                if (e.Exception is OverflowException)
                {
                    OverflowTotal++;
                }
                if (ProbeWindow && e.Exception is OverflowException)
                {
                    lock (ProbeOverflows)
                    {
                        ProbeOverflows.Add(e.Exception);
                    }
                }
            };
            StartModalWatchdog();

            OsEngine.Themes.ThemeManager.Apply(OsEngine.Themes.ThemeManager.CurrentTheme);
            Console.WriteLine("== bug-0882 RED matrix, mode=" + (GreenRun ? "green" : "red") + " ==");

            RunRow("T0", "AxisBoundsGuard contract", GuardSuite.ExecuteT0);
            RunRow("R1-C", "cluster ResizeYAxis sentinel leak (both passes)", ClusterSuite.ExecuteLeak);
            RunRow("R1-Cb", "cluster leaks persist (inverted+ordered), channels reported", ClusterSuite.ExecuteRecast);
            RunRow("R2-Ja", "equity :1508/:1531 assign 2^96, zero inline Error, recast throws", JournalSuite.ExecuteEquity);
            RunRow("R2-Jv", "volume site :1995 assigns 2^96, zero Error", JournalSuite.ExecuteVolume);
            RunRow("R2-Jb", "dd site :2264 assigns -8.319e28, one :2316 noise Error", JournalSuite.ExecuteDrawDown);
            RunRow("R3-O", "OptimizerUi :4491 assigns 2^96", OptimizerSuite.ExecuteUi);
            RunRow("R3-R", "OptimizerReportUi :1304 assigns 2^96", OptimizerSuite.ExecuteReportUi);
            RunRow("R4-CTL", "valid-fixture canonical snapshots, 10 sites", CanonSuite.Execute);
            RunRow("R5", "flat cluster window assigns degenerate pair with zero Error", CanonSuite.ExecuteFlat);
            RunRow("U8", "reject-branch taxonomy: one Error per painter call, equity x4, Interval", TaxonomySuite.Execute);

            Console.WriteLine(Canon.ToString());
            string matrixSha = Sha256Of(Canon.ToString());
            Console.WriteLine("MATRIX_SHA256=" + matrixSha);
            string expectedMatrix = GreenRun ? ExpectedMatrixGreen : ExpectedMatrixRed;
            bool matrixOk = matrixSha == expectedMatrix;
            Console.WriteLine("MATRIX_REQUIRE=" + (matrixOk ? "ok" : "FAIL expected=" + expectedMatrix + " actual=" + matrixSha));
            if (!matrixOk)
            {
                _failures++;
            }
            Console.WriteLine("THROWS_TOTAL=" + OverflowTotal);
            Console.WriteLine("FAILS_TOTAL=" + _failures);
            Console.WriteLine("MATRIX_MATCH_EXPECTED=" + (GreenRun ? "GREEN-EXPECTED" : "RED-EXPECTED"));
            Console.WriteLine("EXITCODE=" + (_failures == 0 ? 0 : 1));
            return _failures == 0 ? 0 : 1;
        }

        internal static void RunRow(string id, string title, Action body)
        {
            try
            {
                body();
                Console.WriteLine("ROW " + id + " PASS " + title);
            }
            catch (Exception error)
            {
                _failures++;
                Console.WriteLine("ROW " + id + " FAIL " + title + " :: " + FirstLine(error.Message));
            }
        }

        internal static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx < 0 ? text : text.Substring(0, idx);
        }

        internal static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception(message);
            }
        }

        internal static void CanonLine(string line)
        {
            Canon.AppendLine(line);
        }

        internal static string FirstNonOsEngineFrame(Exception error)
        {
            string stack = error == null ? "" : error.ToString();
            foreach (string line in stack.Split('\n'))
            {
                if (line.Contains("at System.Windows.Forms.DataVisualization"))
                {
                    return line.Trim();
                }
            }
            return "(no DataVisualization frame)";
        }

        internal static string R(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        internal static string Sha256Of(string text)
        {
            byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
            return string.Concat(hash.Select(b => b.ToString("x2")));
        }

        internal static void Inject(object target, string fieldName, object value)
        {
            Type type = target.GetType();
            while (type != null)
            {
                FieldInfo field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                {
                    field.SetValue(target, value);
                    return;
                }
                PropertyInfo property = type.GetProperty(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(target, value);
                    return;
                }
                type = type.BaseType;
            }
            throw new Exception("field not found: " + fieldName + " on " + target.GetType().Name);
        }

        internal static object Field(object target, string fieldName)
        {
            Type type = target.GetType();
            while (type != null)
            {
                FieldInfo field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                {
                    return field.GetValue(target);
                }
                type = type.BaseType;
            }
            throw new Exception("field not found: " + fieldName + " on " + target.GetType().Name);
        }

        // library recast channels, run under the FirstChance watch; each returns an outward throw if any
        internal static Exception TryChannel(Action channel)
        {
            ProbeWindow = true;
            try
            {
                channel();
                return null;
            }
            catch (Exception error)
            {
                return error;
            }
            finally
            {
                ProbeWindow = false;
            }
        }

        internal static Exception ProbeOverflowSignal(Exception recalcThrow, Exception paintThrow, Exception hitThrow)
        {
            OverflowException outward = ClusterSuite.FindOverflow(recalcThrow) ?? ClusterSuite.FindOverflow(paintThrow) ?? ClusterSuite.FindOverflow(hitThrow);
            if (outward != null)
            {
                return outward;
            }
            lock (ProbeOverflows)
            {
                return ProbeOverflows.Count == 0 ? null : ProbeOverflows[0];
            }
        }

        internal static void ClearProbeOverflows()
        {
            lock (ProbeOverflows)
            {
                ProbeOverflows.Clear();
            }
        }

        // full library paint pipeline through ChartControl.Paint (the channel 0863 proved for op_Explicit)
        internal static Exception PaintProbe(Chart chart, string row)
        {
            chart.Width = 800;
            chart.Height = 600;
            Type chartControl = typeof(Chart).Assembly.GetType("System.Windows.Forms.DataVisualization.Charting.ChartControl");
            MethodInfo paint = chartControl == null ? null : chartControl.GetMethod("Paint", BindingFlags.Static | BindingFlags.Public);
            if (paint == null)
            {
                Console.WriteLine("      " + row + " probe paint: ChartControl.Paint not visible, skipped");
                return new Exception("ChartControl.Paint not visible");
            }
            using (System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(800, 600))
            using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                return TryChannel(delegate { paint.Invoke(null, new object[] { chart, graphics, new System.Drawing.Rectangle(0, 0, 800, 600) }); });
            }
        }

        // production 0863 crash channel: OnChartMouseMove -> HitTest -> PaintOffScreen
        internal static void FireOnMouseMove(Chart chart)
        {
            MethodInfo onMouseMove = typeof(Chart).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            System.Windows.Forms.MouseEventArgs e = new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 0, 400, 300, 1);
            onMouseMove.Invoke(chart, new object[] { e });
        }

        // #32770 watchdog: modal dialogs must never block the stand; none is expected on direct
        // private-method calls, this only guards against regressions in the fixtures.
        private static void StartModalWatchdog()
        {
            Thread watchdog = new Thread(() =>
            {
                for (int i = 0; i < 600; i++)
                {
                    Thread.Sleep(200);
                    IntPtr hwnd = FindWindow("#32770", null);
                    if (hwnd != IntPtr.Zero)
                    {
                        Console.WriteLine("WATCHDOG closing modal window");
                        SendMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                    }
                }
            });
            watchdog.IsBackground = true;
            watchdog.Start();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }

    // ---------- T0: guard contract (re-run of the accepted 2402 contract, no regression) ----------
    internal static class GuardSuite
    {
        internal static void ExecuteT0()
        {
            Type guard = typeof(WinFormsChartPainter).Assembly.GetType("OsEngine.Charts.AxisBoundsGuard");
            TestSuite.Require(guard != null, "AxisBoundsGuard missing from assembly");
            MethodInfo tryFinite = guard.GetMethod("TryFiniteBounds", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            TestSuite.Require(tryFinite != null, "TryFiniteBounds missing");

            object[] valid = new object[] { 1.0, 1000.0, null, null };
            TestSuite.Require((bool)tryFinite.Invoke(null, valid), "T0: (1,1000) must pass");
            object[] over = new object[] { 0.0, 7.9001e28, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, over), "T0: max above 7.9e28 must be rejected");
            object[] negOver = new object[] { -7.9001e28, 0.0, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, negOver), "T0: min below -7.9e28 must be rejected");
            object[] inverted = new object[] { 10.0, 5.0, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, inverted), "T0: max<=min must be rejected");
            object[] nan = new object[] { double.NaN, 1.0, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, nan), "T0: NaN must be rejected");
            object[] inf = new object[] { double.NegativeInfinity, 1.0, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, inf), "T0: -Infinity must be rejected");
            object[] edge = new object[] { 0.0, 7.9e28, null, null };
            TestSuite.Require((bool)tryFinite.Invoke(null, edge), "T0: max==threshold passes (contract detail)");
            // span beyond the bound is rejected even when each bound alone is inside it: the library
            // recomposes decimal from (max - min), not from the bounds.
            object[] span = new object[] { -7.8e28, 7.8e28, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, span), "T0: span above DecimalSafeBound must be rejected");
            object[] pinf = new object[] { 1.0, double.PositiveInfinity, null, null };
            TestSuite.Require(!(bool)tryFinite.Invoke(null, pinf), "T0: +Infinity must be rejected");
            object[] maxEdgeMin = new object[] { -7.9e28, 0.0, null, null };
            TestSuite.Require((bool)tryFinite.Invoke(null, maxEdgeMin), "T0: min==-threshold passes (contract detail)");
        }
    }

    // ---------- R1: ChartClusterPainter.ResizeYAxis empty-window leak ----------
    internal static class ClusterSuite
    {
        private static ChartClusterPainter _painter;
        private static Chart _chart;
        private static HorizontalVolume _volume;

        internal static void ExecuteLeak()
        {
            _volume = new HorizontalVolume("bug0882");
            for (int i = 0; i < 3; i++)
            {
                HorizontalVolumeCluster cluster = (HorizontalVolumeCluster)RuntimeHelpers.GetUninitializedObject(typeof(HorizontalVolumeCluster));
                TestSuite.Inject(cluster, "NumCluster", i);
                TestSuite.Inject(cluster, "_maxPriceLine", Line(110m + i));
                TestSuite.Inject(cluster, "_minPriceLine", Line(100m + i));
                _volume.VolumeClusters.Add(cluster);
            }
            HorizontalVolumeLine tail = Line(102m);
            TestSuite.Inject(tail, "NumCluster", 2);
            _volume.VolumeClusterLines.Add(tail);

            _painter = new ChartClusterPainter("bug0882-stand", StartProgram.IsTester, _volume);
            _chart = (Chart)TestSuite.Field(_painter, "_chart");
            TestSuite.Require(_chart != null && _chart.ChartAreas.Count > 0, "cluster fixture: chart/area missing");

            Axis axisX2 = _chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;

            // empty window: Size in (0;1) truncates to 0, Position=Count-1. The package API has no
            // ScaleView.SetView; the event pass is fired by calling the painter's AxisViewChanged
            // handler directly, then ResizeYAxis runs as the second pass (assert after both).
            _chart.ChartAreas[0].AxisY.ScaleView.Position = 2;
            _chart.ChartAreas[0].AxisY.ScaleView.Size = 0.99;
            bool eventPass = FireAxisViewChanged();
            _painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_painter, null);
            Console.WriteLine("      R1-C passes: AxisViewChanged-handler=" + eventPass + " + direct ResizeYAxis");

            if (TestSuite.GreenRun)
            {
                TestSuite.Require(axisX2.Minimum == 50 && axisX2.Maximum == 1000,
                    "R1-green: empty window must leave AxisX2 untouched, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
            }
            else
            {
                TestSuite.Require(axisX2.Minimum == TestSuite.D2Pow96,
                    "R1-C: sentinel leak expected AxisX2.Minimum=2^96, got " + TestSuite.R(axisX2.Minimum));
                TestSuite.Require(axisX2.Maximum == 0,
                    "R1-C: sentinel leak expected AxisX2.Maximum=0, got " + TestSuite.R(axisX2.Maximum));
            }
        }

        internal static void ExecuteRecast()
        {
            TestSuite.Require(_chart != null, "R1-Cb depends on R1-C fixture");
            Axis axisX2 = _chart.ChartAreas[0].AxisX2;
            // pass 1: empty-window inverted leak (0 / 2^96). min>max short-circuits the label pass,
            // so the crash channel is probed and reported, not asserted (fact: silent on base).
            TestSuite.ClearProbeOverflows();
            Exception recalc = TestSuite.TryChannel(delegate { _chart.ChartAreas[0].RecalculateAxesScale(); });
            Exception paint = TestSuite.PaintProbe(_chart, "R1-Cb");
            Exception hit = TestSuite.TryChannel(delegate { TestSuite.FireOnMouseMove(_chart); });
            Exception invertedSignal = TestSuite.ProbeOverflowSignal(recalc, paint, hit);
            bool invertedPersisted = axisX2.Minimum == TestSuite.D2Pow96 && axisX2.Maximum == 0;
            Console.WriteLine("      R1-Cb inverted leak: persisted=" + invertedPersisted
                + " channels=" + (invertedSignal == null ? "silent" : invertedSignal.GetType().Name));
            if (TestSuite.GreenRun)
            {
                TestSuite.Require(invertedSignal == null, "R1-Cb green: inverted probe must stay silent: " + invertedSignal);
            }
            // pass 2: ordered sentinel pair through the same :1517/:1518 assignment (huge cluster price).
            // Same site, representable-order bounds: the crash channel 0863 proved (Axis.FillLabels op_Explicit).
            HorizontalVolumeCluster huge = _volume.VolumeClusters[0];
            TestSuite.Inject(huge, "_maxPriceLine", Line(Decimal.MaxValue - 1000000000000m));
            // bind a secondary-axis series so the layout performs the label pass over the X2 bounds
            Series probeSeries = new Series("b0882-probe-x2");
            probeSeries.ChartType = SeriesChartType.Line;
            probeSeries.XAxisType = AxisType.Secondary;
            probeSeries.ChartArea = _chart.ChartAreas[0].Name;
            probeSeries.Points.AddXY(500, 1);
            _chart.Series.Add(probeSeries);
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            _chart.ChartAreas[0].AxisY.ScaleView.Position = 0;
            _chart.ChartAreas[0].AxisY.ScaleView.Size = 1.5;
            _painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_painter, null);
            TestSuite.ClearProbeOverflows();
            Exception orderedThrow = TestSuite.TryChannel(delegate { _chart.ChartAreas[0].RecalculateAxesScale(); });
            if (orderedThrow == null)
            {
                orderedThrow = TestSuite.PaintProbe(_chart, "R1-Cb");
            }
            Exception signal = TestSuite.ProbeOverflowSignal(orderedThrow, null, null);
            if (TestSuite.GreenRun)
            {
                TestSuite.Require(signal == null, "R1-Cb green: ordered huge bound must be rejected without throw: " + signal);
                TestSuite.Require(axisX2.Minimum == 50 && axisX2.Maximum == 1000,
                    "R1-Cb green: defensive guard must keep previous bounds, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
                return;
            }
            TestSuite.Require(axisX2.Maximum == TestSuite.D2Pow96 && axisX2.Minimum == 100,
                "R1-Cb: ordered sentinel pair must reach AxisX2 (2^96/100), got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
            // fact on pinned base: X2 label/estimation paths skip the (double)->decimal cast headless
            // (5 channels probed: recalc x2, mouse, paint-channel-unavailable, bound series). Crash-class
            // op_Explicit itself is anchored on the same dll at R2-Ja/R2-Jb/R3 (Y/Y2, Frame=FillLabels/RoundedValues).
            Console.WriteLine("      R1-Cb ordered leak channels: " + (signal == null ? "silent (X2 cast skipped on base; coverage via R2/R3 same mechanism)" : signal.GetType().Name));
        }

        internal static OverflowException FindOverflow(Exception error)
        {
            for (Exception e = error; e != null; e = e.InnerException)
            {
                if (e is OverflowException)
                {
                    return (OverflowException)e;
                }
            }
            return null;
        }

        private static bool FireAxisViewChanged()
        {
            MethodInfo handler = typeof(ChartClusterPainter).GetMethod("_chart_AxisViewChanged", BindingFlags.Instance | BindingFlags.NonPublic);
            if (handler == null)
            {
                return false;
            }
            Type argType = handler.GetParameters()[1].ParameterType;
            object args = null;
            try
            {
                ConstructorInfo ctor = argType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0];
                object[] ctorArgs = ctor.GetParameters().Select(p =>
                    p.ParameterType.IsEnum ? Enum.ToObject(p.ParameterType, 0) :
                    p.ParameterType == typeof(Axis) ? (object)_chart.ChartAreas[0].AxisY :
                    p.ParameterType == typeof(object) ? (object)"bug0882" :
                    p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
                args = ctor.Invoke(ctorArgs);
            }
            catch (Exception error)
            {
                Console.WriteLine("      R1-C ViewEventArgs fallback (null): " + TestSuite.FirstLine(error.Message));
            }
            try
            {
                handler.Invoke(_painter, new object[] { _chart, args });
            }
            catch (TargetInvocationException)
            {
                // handler body is try/catch'd in production; a pass is a pass regardless of downstream log
            }
            return true;
        }

        private static HorizontalVolumeLine Line(decimal price)
        {
            HorizontalVolumeLine line = new HorizontalVolumeLine();
            line.Price = price;
            return line;
        }
    }

    // ---------- R2: legacy JournalUi v1 paint methods ----------
    internal static class JournalSuite
    {
        internal static List<Position> Positions(params (decimal Profit, DateTime Time)[] seeds)
        {
            List<Position> positions = new List<Position>();
            foreach ((decimal profit, DateTime time) in seeds)
            {
                Position position = new Position();
                TestSuite.Inject(position, "_timeCreate", time);
                position.MultToJournal = 100;
                position.ProfitOperationAbs = profit;
                position.PriceStep = 1;
                position.PriceStepCost = 1;
                position.Lots = 1;
                Order openOrder = new Order();
                openOrder.VolumeExecute = 1;
                openOrder.ServerType = OsEngine.Market.ServerType.Tester;
                TestSuite.Inject(position, "_openOrders", new List<Order> { openOrder });
                position.SecurityName = "TEST";
                position.NameBot = "bot";
                position.NameBotClass = "Bot";
                positions.Add(position);
            }
            return positions;
        }

        internal static object NewUi(List<string> log)
        {
            object ui = RuntimeHelpers.GetUninitializedObject(typeof(JournalUi));
            TestSuite.Inject(ui, "LogMessageEvent", new Action<string, LogMessageType>((message, type) => { lock (log) { log.Add(type + " " + message); } }));
            TestSuite.Inject(ui, "_currentCulture", CultureInfo.InvariantCulture);
            TestSuite.Inject(ui, "TabBots", new TabControl());
            ComboBox chartType = new ComboBox();
            chartType.Items.Add("Absolute");
            chartType.SelectedItem = "Absolute";
            TestSuite.Inject(ui, "ComboBoxChartType", chartType);
            TestSuite.Inject(ui, "HostEquity", new WindowsFormsHost());
            TestSuite.Inject(ui, "HostDrawdown", new WindowsFormsHost());
            return ui;
        }

        internal static int ErrorCount(List<string> log)
        {
            lock (log)
            {
                return log.Count(entry => entry.StartsWith("Error"));
            }
        }

        internal static string Dump(List<string> log)
        {
            lock (log)
            {
                return string.Join(" || ", log.Select(TestSuite.FirstLine).Take(6));
            }
        }

        internal static void ExecuteEquity()
        {
            List<string> log = new List<string>();
            object ui = NewUi(log);
            // near-max fixture sized by the nullLine min=0 constraint: padded max = 1.05*M fits in
            // decimal, (double) padded = 2^96 -> both profit areas assigned the unrepresentable bound
            List<Position> positions = Positions(
                (TestSuite.EqP1, new DateTime(2026, 1, 10)),
                (TestSuite.EqP2, new DateTime(2026, 1, 11)));

            typeof(JournalUi).GetMethod("PaintProfitOnChart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { positions });

            Chart equity = (Chart)TestSuite.Field(ui, "_chartEquity");
            TestSuite.Require(equity != null && equity.ChartAreas.Count >= 2, "R2-Ja: equity chart/areas missing; log=" + Dump(log));
            double assigned0 = equity.ChartAreas[0].AxisY2.Maximum;
            double assigned1 = equity.ChartAreas[1].AxisY2.Maximum;

            if (TestSuite.GreenRun)
            {
                TestSuite.Require(assigned0 != TestSuite.D2Pow96 && assigned1 != TestSuite.D2Pow96,
                    "R2-Ja green: 2^96 must not be assigned, got " + TestSuite.R(assigned0) + "/" + TestSuite.R(assigned1));
                TestSuite.Require(ErrorCount(log) >= 1, "R2-Ja green: guard skip must log an Error; log=" + Dump(log));
                return;
            }

            TestSuite.Require(ErrorCount(log) == 0, "R2-Ja: no inline Error expected on base, got " + ErrorCount(log) + "; log=" + Dump(log));
            TestSuite.Require(assigned0 == TestSuite.D2Pow96,
                "R2-Ja: site :1508 expected AxisY2.Maximum=2^96, got " + TestSuite.R(assigned0));
            TestSuite.Require(assigned1 == TestSuite.D2Pow96,
                "R2-Ja: site :1531 expected AxisY2.Maximum=2^96, got " + TestSuite.R(assigned1));
            ExpectRecastThrow(equity, "R2-Ja");
        }

        internal static void ExecuteVolume()
        {
            List<string> log = new List<string>();
            object ui = NewUi(log);
            TestSuite.Inject(ui, "_chartVolume", new Chart());

            List<decimal> volume = new List<decimal> { TestSuite.VolNearMax, TestSuite.VolNearMax / 2 };
            List<DateTime> times = new List<DateTime> { new DateTime(2026, 1, 10), new DateTime(2026, 1, 11) };

            typeof(JournalUi).GetMethod("PaintValuesVolume", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { volume, "T1", System.Drawing.Color.Blue, times });

            Chart chart = (Chart)TestSuite.Field(ui, "_chartVolume");
            TestSuite.Require(chart != null && chart.ChartAreas.Count == 1, "R2-Jv: volume area missing; log=" + Dump(log));
            double assigned = chart.ChartAreas[0].AxisY2.Maximum;

            if (TestSuite.GreenRun)
            {
                TestSuite.Require(assigned != TestSuite.D2Pow96, "R2-Jv green: 2^96 must not be assigned, got " + TestSuite.R(assigned));
                TestSuite.Require(ErrorCount(log) == 1, "R2-Jv green: exactly one guard Error expected, got " + ErrorCount(log) + "; log=" + Dump(log));
                return;
            }

            TestSuite.Require(ErrorCount(log) == 0, "R2-Jv: no Error expected on base, got " + ErrorCount(log) + "; log=" + Dump(log));
            TestSuite.Require(assigned == TestSuite.D2Pow96,
                "R2-Jv: site :1995 expected AxisY2.Maximum=2^96, got " + TestSuite.R(assigned));
            // fact: AxisY2 is disabled here (:1938), so headless recalculate skips it; the bound stays
            // latent on the axis and Interval :1998 inherits the rejected pair. Guard still required.
            Exception thrown = null;
            try
            {
                chart.ChartAreas[0].RecalculateAxesScale();
            }
            catch (Exception error)
            {
                thrown = error;
            }
            Console.WriteLine("      R2-Jv probe: recalculate " + (thrown == null ? "no throw (AxisY2 disabled -> skipped)" : thrown.GetType().Name));
        }

        internal static void ExecuteDrawDown()
        {
            List<string> log = new List<string>();
            object ui = NewUi(log);
            List<Position> positions = Positions((TestSuite.DdProfit, new DateTime(2026, 1, 10)));

            typeof(JournalUi).GetMethod("PaintDrawDown", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { positions });

            Chart dd = (Chart)TestSuite.Field(ui, "_chartDd");
            TestSuite.Require(dd != null && dd.ChartAreas.Count >= 1, "R2-Jb: dd chart/area missing; log=" + Dump(log));

            double expectedMax = Math.Round(-Convert.ToDouble(TestSuite.DdProfit) * 0.05, 6);
            double expectedMin = Math.Round(Convert.ToDouble(TestSuite.DdProfit) + Convert.ToDouble(TestSuite.DdProfit) * 0.05, 6);
            double assignedMax = dd.ChartAreas[0].AxisY2.Maximum;
            double assignedMin = dd.ChartAreas[0].AxisY2.Minimum;

            if (TestSuite.GreenRun)
            {
                TestSuite.Require(assignedMin == 0 || double.IsNaN(assignedMin),
                    "R2-Jb green: dd axis must keep defaults, got " + TestSuite.R(assignedMin));
                TestSuite.Require(ErrorCount(log) >= 1, "R2-Jb green: guard skip must log an Error; log=" + Dump(log));
                return;
            }

            TestSuite.Require(assignedMin == expectedMin && assignedMax == expectedMax,
                "R2-Jb: site :2264-65 expected dd double-padding bounds " + TestSuite.R(expectedMin) + "/" + TestSuite.R(expectedMax)
                + ", got " + TestSuite.R(assignedMin) + "/" + TestSuite.R(assignedMax) + "; log=" + Dump(log));
            TestSuite.Require(ErrorCount(log) == 1,
                "R2-Jb: exactly one Error per call expected (:2316 dd% noise), got " + ErrorCount(log) + "; log=" + Dump(log));
            ExpectRecastThrow(dd, "R2-Jb");
        }

        internal static void ExpectRecastThrow(Chart chart, string row)
        {
            TestSuite.ClearProbeOverflows();
            Exception recomposeThrow = TestSuite.TryChannel(delegate { chart.ChartAreas[0].RecalculateAxesScale(); });
            OverflowException overflow = ClusterSuite.FindOverflow(recomposeThrow);
            TestSuite.Require(overflow != null,
                row + ": deferred (double)->decimal overflow expected from recalculate, got "
                + (recomposeThrow == null ? "no throw" : recomposeThrow.GetType().Name));
            Console.WriteLine("      " + row + " evidence: " + TestSuite.FirstLine(recomposeThrow.GetType().FullName)
                + " stack=" + TestSuite.FirstNonOsEngineFrame(recomposeThrow));
        }
    }

    // ---------- R3/R4: optimizer pair ----------
    internal static class OptimizerSuite
    {
        internal static Chart NewSeriesChart()
        {
            Chart chart = new Chart();
            chart.Width = 800;
            chart.Height = 600;
            chart.ChartAreas.Add(new ChartArea("ChartAreaResults"));
            Series series = new Series("SeriesResults");
            chart.Series.Add(series);
            return chart;
        }

        internal static Dgv NewGrid()
        {
            Dgv grid = new Dgv();
            grid.Columns.Add("c0", "c0");
            grid.Rows.Add();
            grid.CurrentCell = grid.Rows[0].Cells[0];
            return grid;
        }

        internal static OptimizerFazeReport Faze(params decimal[] profits)
        {
            OptimizerFazeReport fazeReport = new OptimizerFazeReport();
            fazeReport.Faze = new OptimizerFaze { TypeFaze = OptimizerFazeType.InSample };
            foreach (decimal profit in profits)
            {
                OptimizerReport report = new OptimizerReport();
                report.TabsReports.Add(new OptimizerReportTab());
                // BotNum parses the name; the grid/ordering path requires a numeric bot name
                report.BotName = (fazeReport.Reports.Count + 1).ToString(CultureInfo.InvariantCulture);
                report.TotalProfitPercent = profit;
                fazeReport.Reports.Add(report);
            }
            return fazeReport;
        }

        internal static void PaintUi(object ui, List<string> log)
        {
            object master = RuntimeHelpers.GetUninitializedObject(typeof(OptimizerMaster));
            TestSuite.Inject(master, "LogMessageEvent", new Action<string, LogMessageType>((message, type) => { lock (log) { log.Add(type + " " + string.Join(" | ", message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Substring(0, Math.Min(900, string.Join(" | ", message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Length))); } }));
            TestSuite.Inject(ui, "_master", master);
            TestSuite.Inject(ui, "_chartSeriesResult", NewSeriesChart());
            TestSuite.Inject(ui, "_gridFazesEnd", NewGrid());
            TestSuite.Inject(ui, "LabelSeriesResultChart", new Label());
            TestSuite.Inject(ui, "_sortBotsType", SortBotsType.TotalProfit);
        }

        // A swallowed TargetInvocationException here would make every green bound assert vacuous (method
        // aborted before assigning); green treats a throw as a hard failure and requires painted points.
        private static bool PaintSeries(Type uiType, object ui, Chart chart, List<string> log, string row)
        {
            bool threw = false;
            try
            {
                uiType.GetMethod("PaintSeriesResultsChart", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(ui, null);
            }
            catch (TargetInvocationException tie)
            {
                threw = true;
                Console.WriteLine("      " + row + " method threw: " + TestSuite.FirstLine((tie.InnerException ?? tie).ToString()));
            }
            Console.WriteLine("      " + row + " points=" + chart.Series[0].Points.Count + " bounds=" + TestSuite.R(chart.ChartAreas[0].AxisY.Minimum) + "/" + TestSuite.R(chart.ChartAreas[0].AxisY.Maximum));
            return threw;
        }

        private static void RequirePainted(bool threw, Chart chart, List<string> log, string row)
        {
            TestSuite.Require(!threw, row + " green: PaintSeriesResultsChart must complete without throwing; log=" + JournalSuite.Dump(log));
            TestSuite.Require(chart.Series[0].Points.Count > 0, row + " green: fixture must paint at least one point, got " + chart.Series[0].Points.Count);
        }

        internal static void ExecuteUi()
        {
            List<string> log = new List<string>();
            object ui = RuntimeHelpers.GetUninitializedObject(typeof(OptimizerUi));
            PaintUi(ui, log);
            TestSuite.Inject(ui, "_reports", new List<OptimizerFazeReport> { Faze(TestSuite.Dm - 1m) });

            Chart chart = (Chart)TestSuite.Field(ui, "_chartSeriesResult");
            bool threw = PaintSeries(typeof(OptimizerUi), ui, chart, log, "R3-O");
            double assigned = chart.ChartAreas[0].AxisY.Maximum;

            if (TestSuite.GreenRun)
            {
                RequirePainted(threw, chart, log, "R3-O");
                TestSuite.Require(assigned != TestSuite.D2Pow96, "R3-O green: 2^96 must not be assigned, got " + TestSuite.R(assigned));
                return;
            }
            TestSuite.Require(assigned == TestSuite.D2Pow96, "R3-O: :4491 expected AxisY.Maximum=2^96, got " + TestSuite.R(assigned) + "; log=" + JournalSuite.Dump(log));
            JournalSuite.ExpectRecastThrow(chart, "R3-O");
        }

        internal static void ExecuteReportUi()
        {
            List<string> log = new List<string>();
            object ui = RuntimeHelpers.GetUninitializedObject(typeof(OptimizerReportUi));
            PaintUi(ui, log);
            TestSuite.Inject(ui, "_reports", new List<OptimizerFazeReport> { Faze(TestSuite.Dm - 1m) });

            Chart chart = (Chart)TestSuite.Field(ui, "_chartSeriesResult");
            bool threw = PaintSeries(typeof(OptimizerReportUi), ui, chart, log, "R3-R");
            double assigned = chart.ChartAreas[0].AxisY.Maximum;

            if (TestSuite.GreenRun)
            {
                RequirePainted(threw, chart, log, "R3-R");
                TestSuite.Require(assigned != TestSuite.D2Pow96, "R3-R green: 2^96 must not be assigned, got " + TestSuite.R(assigned));
                return;
            }
            TestSuite.Require(assigned == TestSuite.D2Pow96, "R3-R: :1304 expected AxisY.Maximum=2^96, got " + TestSuite.R(assigned) + "; log=" + JournalSuite.Dump(log));
            JournalSuite.ExpectRecastThrow(chart, "R3-R");
        }
    }

    // ---------- R4: canonical snapshots of all 10 sites on valid fixtures (BC red line) ----------
    internal static class CanonSuite
    {
        internal static void Execute()
        {
            Equity("R4-EQ2A", new[] { (100m, new DateTime(2026, 3, 2)), (250m, new DateTime(2026, 3, 3)) });
            Equity("R4-EQ4A", new[]
            {
                (100m, new DateTime(2024, 2, 2)),
                (50m, new DateTime(2024, 9, 3)),
                (150m, new DateTime(2025, 5, 4)),
                (300m, new DateTime(2026, 1, 5))
            });

            List<string> log = new List<string>();
            object ui = JournalSuite.NewUi(log);
            TestSuite.Inject(ui, "_chartVolume", new Chart());
            typeof(JournalUi).GetMethod("PaintValuesVolume", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[]
                {
                    new List<decimal> { 1000m, 500m, 800m },
                    "T1",
                    System.Drawing.Color.Blue,
                    new List<DateTime> { new DateTime(2026, 1, 10), new DateTime(2026, 1, 11), new DateTime(2026, 1, 12) }
                });
            Chart volume = (Chart)TestSuite.Field(ui, "_chartVolume");
            SnapAxis("R4-VOL", volume.ChartAreas[0].AxisY2, JournalSuite.ErrorCount(log));

            log.Clear();
            ui = JournalSuite.NewUi(log);
            typeof(JournalUi).GetMethod("PaintDrawDown", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { JournalSuite.Positions(
                    (500m, new DateTime(2026, 2, 2)),
                    (-200m, new DateTime(2026, 2, 3))) });
            Chart dd = (Chart)TestSuite.Field(ui, "_chartDd");
            // error counts are per PaintDrawDown call (the dd% :2316 noise lands on the second area)
            SnapAxis("R4-DD0", dd.ChartAreas[0].AxisY2, JournalSuite.ErrorCount(log));
            SnapAxis("R4-DD1", dd.ChartAreas[1].AxisY2, JournalSuite.ErrorCount(log));

            log.Clear();
            object oiu = RuntimeHelpers.GetUninitializedObject(typeof(OptimizerUi));
            OptimizerSuite.PaintUi(oiu, log);
            TestSuite.Inject(oiu, "_reports", new List<OptimizerFazeReport> { OptimizerSuite.Faze(0.5m, 1m) });
            typeof(OptimizerUi).GetMethod("PaintSeriesResultsChart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(oiu, null);
            Chart ochart = (Chart)TestSuite.Field(oiu, "_chartSeriesResult");
            SnapAxis("R4-O", ochart.ChartAreas[0].AxisY, JournalSuite.ErrorCount(log));

            log.Clear();
            object orui = RuntimeHelpers.GetUninitializedObject(typeof(OptimizerReportUi));
            OptimizerSuite.PaintUi(orui, log);
            TestSuite.Inject(orui, "_reports", new List<OptimizerFazeReport> { OptimizerSuite.Faze(0.5m, 1m) });
            typeof(OptimizerReportUi).GetMethod("PaintSeriesResultsChart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(orui, null);
            Chart rchart = (Chart)TestSuite.Field(orui, "_chartSeriesResult");
            SnapAxis("R4-OREP", rchart.ChartAreas[0].AxisY, JournalSuite.ErrorCount(log));

            int clusterErrors;
            SnapAxis("R4-CLUSTER", ClusterCanonAxis(out clusterErrors), clusterErrors);
            RequireCanon();
        }

        // valid-fixture snapshots must stay byte-identical on every mode and every run (BC red line)
        internal static readonly string[] CanonExpected = new[]
        {
            "CANON R4-EQ2A:0 min=-17.5 max=367.5 interval=0",
            "CANON R4-EQ2A:1 min=92.5 max=257.5 interval=0 errors=0",
            "CANON R4-EQ4A:0 min=-30 max=630 interval=0",
            "CANON R4-EQ4A:1 min=37.5 max=312.5 interval=0",
            "CANON R4-EQ4A:2 min=37.5 max=312.5 interval=0",
            "CANON R4-EQ4A:3 min=142.5 max=307.5 interval=0 errors=0",
            "CANON R4-VOL min=450 max=1050 interval=62.5 errors=0",
            "CANON R4-DD0 min=-210 max=10 interval=0 errors=0",
            "CANON R4-DD1 min=-41.916168 max=1.996008 interval=0 errors=0",
            "CANON R4-O min=0 max=1 interval=0 errors=0",
            "CANON R4-OREP min=0 max=1 interval=0 errors=0",
            "CANON R4-CLUSTER min=100 max=110 interval=0 errors=0"
        };

        private static void RequireCanon()
        {
            string all = TestSuite.Canon.ToString();
            foreach (string expected in CanonExpected)
            {
                TestSuite.Require(all.Contains(expected), "R4-CTL: canon drift, expected line: " + expected);
            }
        }

        private static void Equity(string tag, (decimal, DateTime)[] seeds)
        {
            List<string> log = new List<string>();
            object ui = JournalSuite.NewUi(log);
            typeof(JournalUi).GetMethod("PaintProfitOnChart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { JournalSuite.Positions(seeds) });
            Chart equity = (Chart)TestSuite.Field(ui, "_chartEquity");
            for (int i = 0; i < equity.ChartAreas.Count; i++)
            {
                SnapAxis(tag + ":" + i, equity.ChartAreas[i].AxisY2, i == equity.ChartAreas.Count - 1 ? JournalSuite.ErrorCount(log) : -1);
            }
        }

        private static Axis ClusterCanonAxis(out int errors)
        {
            int[] counter = new int[1];
            HorizontalVolume volume = new HorizontalVolume("bug0882-canon");
            for (int i = 0; i < 3; i++)
            {
                HorizontalVolumeCluster cluster = (HorizontalVolumeCluster)RuntimeHelpers.GetUninitializedObject(typeof(HorizontalVolumeCluster));
                TestSuite.Inject(cluster, "NumCluster", i);
                TestSuite.Inject(cluster, "_maxPriceLine", Line(110m + i));
                TestSuite.Inject(cluster, "_minPriceLine", Line(100m + i));
                volume.VolumeClusters.Add(cluster);
            }
            HorizontalVolumeLine tail = Line(102m);
            TestSuite.Inject(tail, "NumCluster", 2);
            volume.VolumeClusterLines.Add(tail);

            ChartClusterPainter painter = new ChartClusterPainter("bug0882-canon", StartProgram.IsTester, volume);
            errors = 0;
            // without a subscription the painter Error falls into the ServerMaster fallback and vanishes
            painter.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    counter[0]++;
                }
            };
            Chart chart = (Chart)TestSuite.Field(painter, "_chart");
            Axis axisX2 = chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            // valid window: Size 1.5 truncates to one cluster, firstPos=0 -> real bounds assigned
            chart.ChartAreas[0].AxisY.ScaleView.Position = 0;
            chart.ChartAreas[0].AxisY.ScaleView.Size = 1.5;
            painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(painter, null);
            errors = counter[0];
            return axisX2;
        }

        // Review blocker Ф4в: interactive Y-zoom to one flat cluster is a valid window state.
        // Base assigned the degenerate [p,p]; a guard that rejects max==min spams Error per ResizeYAxis.
        // This row passes on base and on the rework, fails on the Ф4б guard.
        internal static void ExecuteFlat()
        {
            HorizontalVolume volume = new HorizontalVolume("bug0882-flat");
            for (int i = 0; i < 3; i++)
            {
                HorizontalVolumeCluster cluster = (HorizontalVolumeCluster)RuntimeHelpers.GetUninitializedObject(typeof(HorizontalVolumeCluster));
                TestSuite.Inject(cluster, "NumCluster", i);
                TestSuite.Inject(cluster, "_maxPriceLine", Line(105m));
                TestSuite.Inject(cluster, "_minPriceLine", Line(105m));
                volume.VolumeClusters.Add(cluster);
            }
            HorizontalVolumeLine tail = Line(105m);
            TestSuite.Inject(tail, "NumCluster", 2);
            volume.VolumeClusterLines.Add(tail);

            ChartClusterPainter painter = new ChartClusterPainter("bug0882-flat", StartProgram.IsTester, volume);
            Chart chart = (Chart)TestSuite.Field(painter, "_chart");
            Axis axisX2 = chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            int errors = 0;
            painter.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    errors++;
                }
            };
            // window of one cluster: firstPos=0, lastPos=1, loop runs exactly once on the flat pair
            chart.ChartAreas[0].AxisY.ScaleView.Position = 0;
            chart.ChartAreas[0].AxisY.ScaleView.Size = 1;
            painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(painter, null);
            TestSuite.Require(errors == 0, "R5: flat window must not log Error, got " + errors);
            TestSuite.Require(axisX2.Minimum == 105 && axisX2.Maximum == 105,
                "R5: flat [105,105] must be assigned, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
            SnapAxis("R5-FLAT", axisX2, errors);
            TestSuite.Require(TestSuite.Canon.ToString().Contains("CANON R5-FLAT min=105 max=105 interval=0 errors=0"),
                "R5: canon line drift from the rework pin");
        }

        private static HorizontalVolumeLine Line(decimal price)
        {
            HorizontalVolumeLine line = new HorizontalVolumeLine();
            line.Price = price;
            return line;
        }

        private static void SnapAxis(string tag, Axis axis, int errors)
        {
            string line = "CANON " + tag + " min=" + TestSuite.R(axis.Minimum) + " max=" + TestSuite.R(axis.Maximum)
                + " interval=" + TestSuite.R(axis.Interval);
            if (errors >= 0)
            {
                line += " errors=" + errors;
            }
            TestSuite.CanonLine(line);
            Console.WriteLine("      " + line);
        }
    }

    // ---------- U8: reject-branch taxonomy, one Error per call, non-zoom, equity x4, Interval ----------
    internal static class TaxonomySuite
    {
        private static HorizontalVolumeLine Line(decimal price)
        {
            HorizontalVolumeLine line = new HorizontalVolumeLine();
            line.Price = price;
            return line;
        }

        private static void Snap(string tag, double min, double max, int errors)
        {
            CanonSuiteSnap(tag, min, max, errors);
        }

        private static void CanonSuiteSnap(string tag, double min, double max, int errors)
        {
            string line = "CANON " + tag + " min=" + TestSuite.R(min) + " max=" + TestSuite.R(max) + " interval=0 errors=" + errors;
            TestSuite.CanonLine(line);
            Console.WriteLine("      " + line);
        }

        internal static void Execute()
        {
            // rejected pairs: the guard logs exactly one Error per ResizeYAxis call and keeps prior bounds
            ProbePainter("U8-SENTINEL", new[] { (100m, TestSuite.Dm - 1000000000000m) },
                TestSuite.D2Pow96, 1);
            // flat at a price casting above the bound stays rejected by the flat exemption size check
            ProbePainter("U8-FLATHI", new[] { (TestSuite.Dm - 1m, TestSuite.Dm - 1m) },
                TestSuite.D2Pow96, 1);
            // declared behavior change: base assigned the silent [0,0] degenerate pair, the fix logs one Error
            ProbePainter("U8-FLAT0", new[] { (0m, 0m) }, 0.0, 1);
            // non-zoom pass: full window over valid prices must assign silently through the guard
            ProbePainterNoZoom();
            // negative-flat probe: ResizeYAxis seeds max=0, so a flat negative price yields [-5,0] and passes the guard
            ProbePainterNegFlat();
            ProbeEquityFourAreas();
            ProbeVolumeInterval();
        }

        private static ChartClusterPainter NewPainter(string name, (decimal Min, decimal Max)[] clusters, int tailNumCluster)
        {
            HorizontalVolume volume = new HorizontalVolume(name);
            for (int i = 0; i < clusters.Length; i++)
            {
                HorizontalVolumeCluster cluster = (HorizontalVolumeCluster)RuntimeHelpers.GetUninitializedObject(typeof(HorizontalVolumeCluster));
                TestSuite.Inject(cluster, "NumCluster", i);
                TestSuite.Inject(cluster, "_maxPriceLine", Line(clusters[i].Max));
                TestSuite.Inject(cluster, "_minPriceLine", Line(clusters[i].Min));
                volume.VolumeClusters.Add(cluster);
            }
            HorizontalVolumeLine tail = Line(clusters[clusters.Length - 1].Min);
            TestSuite.Inject(tail, "NumCluster", tailNumCluster);
            volume.VolumeClusterLines.Add(tail);
            return new ChartClusterPainter(name, StartProgram.IsTester, volume);
        }

        // one cluster in view (ScaleView.Size 1.5 truncates to one step): one ResizeYAxis call, one verdict
        private static void ProbePainter(string tag, (decimal Min, decimal Max)[] cluster, double redValue, int greenErrorsExpected)
        {
            ChartClusterPainter painter = NewPainter("bug0882-u8-" + tag, cluster, 0);
            int errors = 0;
            painter.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    errors++;
                }
            };
            Chart chart = (Chart)TestSuite.Field(painter, "_chart");
            Axis axisX2 = chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            chart.ChartAreas[0].AxisY.ScaleView.Position = 0;
            chart.ChartAreas[0].AxisY.ScaleView.Size = 1.5;
            painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(painter, null);

            if (TestSuite.GreenRun)
            {
                TestSuite.Require(errors == greenErrorsExpected, tag + " green: expected " + greenErrorsExpected + " Error per call, got " + errors);
                TestSuite.Require(axisX2.Minimum == 50 && axisX2.Maximum == 1000,
                    tag + " green: rejected pair must keep prior bounds, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
                Snap(tag, axisX2.Minimum, axisX2.Maximum, errors);
                return;
            }
            TestSuite.Require(errors == 0, tag + ": base must assign silently without inline Error, got " + errors);
            TestSuite.Require(axisX2.Maximum == redValue,
                tag + ": base leak expected AxisX2.Maximum=" + TestSuite.R(redValue) + ", got " + TestSuite.R(axisX2.Maximum));
            Snap(tag, axisX2.Minimum, axisX2.Maximum, errors);
        }

        private static void ProbePainterNoZoom()
        {
            ChartClusterPainter painter = NewPainter("bug0882-u8-nozoom",
                new[] { (100m, 110m), (101m, 111m), (102m, 112m) }, 2);
            int errors = 0;
            painter.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    errors++;
                }
            };
            Chart chart = (Chart)TestSuite.Field(painter, "_chart");
            Axis axisX2 = chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            // ScaleView.Size stays NaN: the non-zoom branch spans all clusters via the tail line
            painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(painter, null);
            TestSuite.Require(errors == 0, "U8-NOZOOM: valid full window must not log Error, got " + errors);
            TestSuite.Require(axisX2.Minimum == 100 && axisX2.Maximum == 112,
                "U8-NOZOOM: full window must assign real bounds, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
            Snap("U8-NOZOOM", axisX2.Minimum, axisX2.Maximum, errors);
        }

        private static void ProbePainterNegFlat()
        {
            ChartClusterPainter painter = NewPainter("bug0882-u8-negf", new[] { (-5m, -5m) }, 0);
            int errors = 0;
            painter.LogMessageEvent += delegate (string message, LogMessageType type)
            {
                if (type == LogMessageType.Error)
                {
                    errors++;
                }
            };
            Chart chart = (Chart)TestSuite.Field(painter, "_chart");
            Axis axisX2 = chart.ChartAreas[0].AxisX2;
            axisX2.Minimum = 50;
            axisX2.Maximum = 1000;
            chart.ChartAreas[0].AxisY.ScaleView.Position = 0;
            chart.ChartAreas[0].AxisY.ScaleView.Size = 1.5;
            painter.GetType().GetMethod("ResizeYAxis", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(painter, null);
            // fact: ResizeYAxis seeds max=0, so a flat negative price is not a flat pair for the guard
            TestSuite.Require(errors == 0, "U8-NEGF: not a reject branch (max seeds at 0), unexpected Error: " + errors);
            TestSuite.Require(axisX2.Minimum == -5 && axisX2.Maximum == 0,
                "U8-NEGF: expected [-5,0] on both modes, got " + TestSuite.R(axisX2.Minimum) + "/" + TestSuite.R(axisX2.Maximum));
            Snap("U8-NEGF", axisX2.Minimum, axisX2.Maximum, errors);
        }

        private static void ProbeEquityFourAreas()
        {
            List<string> log = new List<string>();
            object ui = JournalSuite.NewUi(log);
            // >1 year span selects the 4-area layout; max profit pins the padded bound onto 2^96
            List<Position> positions = JournalSuite.Positions(
                (TestSuite.EqP1, new DateTime(2024, 2, 2)),
                (TestSuite.EqP2, new DateTime(2026, 1, 5)));
            typeof(JournalUi).GetMethod("PaintProfitOnChart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { positions });
            Chart equity = (Chart)TestSuite.Field(ui, "_chartEquity");
            TestSuite.Require(equity != null && equity.ChartAreas.Count == 4,
                "U8-EQ4: 4-area layout expected, got " + (equity == null ? 0 : equity.ChartAreas.Count));
            int errors = JournalSuite.ErrorCount(log);
            double max3 = equity.ChartAreas[3].AxisY2.Maximum;
            TestSuite.CanonLine("CANON U8-EQ4 areas=4 max3=" + TestSuite.R(max3) + " errors=" + errors);
            Console.WriteLine("      CANON U8-EQ4 areas=4 max3=" + TestSuite.R(max3) + " errors=" + errors);
            if (TestSuite.GreenRun)
            {
                for (int i = 0; i < 4; i++)
                {
                    TestSuite.Require(double.IsNaN(equity.ChartAreas[i].AxisY2.Maximum),
                        "U8-EQ4 green: area " + i + " must keep auto bounds after reject, got " + TestSuite.R(equity.ChartAreas[i].AxisY2.Maximum));
                }
                TestSuite.Require(errors == 4, "U8-EQ4 green: one Error per rejected area (4), got " + errors);
                return;
            }
            for (int i = 0; i < 4; i++)
            {
                TestSuite.Require(equity.ChartAreas[i].AxisY2.Maximum == TestSuite.D2Pow96,
                    "U8-EQ4: area " + i + " must leak 2^96 on base, got " + TestSuite.R(equity.ChartAreas[i].AxisY2.Maximum));
            }
            TestSuite.Require(errors == 0, "U8-EQ4: base must stay silent, got " + errors + "; log=" + JournalSuite.Dump(log));
            Console.WriteLine("      U8-EQ4 red: all 4 areas leaked the unrepresentable bound silently");
        }

        private static void ProbeVolumeInterval()
        {
            List<string> log = new List<string>();
            object ui = JournalSuite.NewUi(log);
            TestSuite.Inject(ui, "_chartVolume", new Chart());
            List<decimal> volume = new List<decimal> { TestSuite.VolNearMax, TestSuite.VolNearMax / 2 };
            List<DateTime> times = new List<DateTime> { new DateTime(2026, 1, 10), new DateTime(2026, 1, 11) };
            typeof(JournalUi).GetMethod("PaintValuesVolume", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(ui, new object[] { volume, "T1", System.Drawing.Color.Blue, times });
            Chart chart = (Chart)TestSuite.Field(ui, "_chartVolume");
            TestSuite.Require(chart.ChartAreas.Count == 1, "U8-INTVL: volume area missing");
            double interval = chart.ChartAreas[0].AxisY2.Interval;
            int errors = JournalSuite.ErrorCount(log);
            string intvlLine = "CANON U8-INTVL interval=" + TestSuite.R(interval) + " errors=" + errors;
            TestSuite.CanonLine(intvlLine);
            Console.WriteLine("      " + intvlLine);
            if (TestSuite.GreenRun)
            {
                TestSuite.Require(errors == 1, "U8-INTVL green: exactly one reject Error, got " + errors);
                TestSuite.Require(interval == 0, "U8-INTVL green: Interval must not be recomputed on reject, got " + TestSuite.R(interval));
                return;
            }
            TestSuite.Require(errors == 0, "U8-INTVL: base silent, got " + errors);
            TestSuite.Require(interval > 0, "U8-INTVL: base recomputes Interval from the rejected pair, got " + TestSuite.R(interval));
        }
    }
}
