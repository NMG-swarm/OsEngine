using OsEngine.Entity;
using OsEngine.Indicators;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace AdxZeroLengthUnits
{
    // Standalone console matrix, mirrors README.md. Exit code 1 on any FAIL.
    internal static class Program
    {
        private const int ParityBars = 260;

        private const int RecoveryBars = 120;

        private const int ZeroBars = 60;

        private const int ConsumerBars = 30;

        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "run";
            string reportPath = args.Length > 1
                ? args[1]
                : Path.Combine(AppContext.BaseDirectory, "adx-units-report.txt");

            if (mode == "capture-golden")
            {
                string goldenPath = args.Length > 2
                    ? args[2]
                    : Path.Combine(AppContext.BaseDirectory, "AdxLength14Golden.txt");
                CaptureGolden(goldenPath);
                Console.WriteLine("golden captured: " + goldenPath);
                return 0;
            }

            return RunMatrix(reportPath);
        }

        private static int RunMatrix(string reportPath)
        {
            List<string> lines = new List<string>();
            int failed = 0;

            List<string> t1 = Test1();
            List<string> t2 = Test2();
            List<string> t2b = Test2b();
            string goldenPath = Path.Combine(AppContext.BaseDirectory, "AdxLength14Golden.txt");
            List<string> t3 = Test3(goldenPath);
            List<string> t4 = Test4(goldenPath);
            List<string> t5 = Test5();

            lines.AddRange(t1);
            lines.AddRange(t2);
            lines.AddRange(t2b);
            lines.AddRange(t3);
            lines.AddRange(t4);
            lines.AddRange(t5);

            foreach (string line in lines)
            {
                if (line.Contains(" FAIL"))
                {
                    failed++;
                }
                Console.WriteLine(line);
            }

            lines.Add("SUMMARY fail=" + failed);
            File.WriteAllText(reportPath, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));
            Console.WriteLine("report: " + reportPath);
            return failed == 0 ? 0 : 1;
        }

        // T1: length 0 must not throw and must keep the three output series at zero from index 1.
        private static List<string> Test1()
        {
            List<string> lines = new List<string>();
            try
            {
                ADX adx = NewAdx("T1");
                adx._length.ValueInt = 0;
                adx.Process(MakeCandles(ZeroBars));

                List<string> problems = new List<string>();
                for (int i = 1; i < ZeroBars; i++)
                {
                    if (adx.ValuesADX[i] != 0m || adx.ValuesDiPlus[i] != 0m || adx.ValuesDiMinus[i] != 0m)
                    {
                        problems.Add("bar " + i + " adx=" + Ser(adx.ValuesADX[i]) + " di+ " + Ser(adx.ValuesDiPlus[i]) + " di- " + Ser(adx.ValuesDiMinus[i]));
                    }
                }
                foreach (IndicatorDataSeries series in adx.DataSeries)
                {
                    for (int i = 0; i < series.Values.Count; i++)
                    {
                        if (series.Values[i] != 0m)
                        {
                            problems.Add("series " + series.Name + " bar " + i + " value " + Ser(series.Values[i]));
                        }
                    }
                }

                lines.Add(problems.Count == 0
                    ? "T1 PASS length=0: no exception, series zero"
                    : "T1 FAIL length=0: " + problems[0]);
            }
            catch (Exception error)
            {
                lines.Add("T1 FAIL length=0: Process threw " + error.GetType().Name + " (pre-fix RED signature DivideByZeroException)");
            }
            return lines;
        }

        // T2: negative length must not throw, output and smoothing state must stay zero, not garbage.
        private static List<string> Test2()
        {
            List<string> lines = new List<string>();
            try
            {
                ADX adx = NewAdx("T2");
                adx._length.ValueInt = -5;
                adx.Process(MakeCandles(ZeroBars));

                List<string> problems = new List<string>();
                for (int i = 1; i < ZeroBars; i++)
                {
                    if (adx.ValuesADX[i] != 0m || adx.ValuesDiPlus[i] != 0m || adx.ValuesDiMinus[i] != 0m)
                    {
                        problems.Add("output bar " + i);
                    }
                }
                string[] stateNames = new string[] { "_smoothedTR", "_smoothedDMPlus", "_smoothedDMMinus", "_dx", "_adx", "_diPlus", "_diMinus" };
                foreach (string stateName in stateNames)
                {
                    List<decimal> state = GetPrivateSeries(adx, stateName);
                    for (int i = 0; i < state.Count; i++)
                    {
                        if (state[i] != 0m)
                        {
                            problems.Add("internal " + stateName + "[" + i + "]=" + Ser(state[i]));
                            break;
                        }
                    }
                }

                lines.Add(problems.Count == 0
                    ? "T2 PASS length=-5: no exception, output and smoothing state zero"
                    : "T2 FAIL length=-5: garbage " + problems[0]);
            }
            catch (Exception error)
            {
                lines.Add("T2 FAIL length=-5: Process threw " + error.GetType().Name);
            }
            return lines;
        }

        // T2b from the spec list: length 1 is the smallest legal length and must not throw.
        private static List<string> Test2b()
        {
            List<string> lines = new List<string>();
            try
            {
                ADX adx = NewAdx("T2b");
                adx._length.ValueInt = 1;
                adx.Process(MakeCandles(ZeroBars));
                lines.Add(adx.ValuesADX[ZeroBars - 1] >= 0m
                    ? "T2b PASS length=1: no exception"
                    : "T2b FAIL length=1: negative adx " + Ser(adx.ValuesADX[ZeroBars - 1]));
            }
            catch (Exception error)
            {
                lines.Add("T2b FAIL length=1: Process threw " + error.GetType().Name);
            }
            return lines;
        }

        // T3 sentinel: length 14 must stay byte-identical to the captured pre-fix reference.
        private static List<string> Test3(string goldenPath)
        {
            List<string> lines = new List<string>();
            try
            {
                List<string> golden = File.Exists(goldenPath)
                    ? new List<string>(File.ReadAllLines(goldenPath))
                    : null;
                if (golden == null)
                {
                    lines.Add("T3 FAIL golden file missing, capture it on the baseline build first");
                    return lines;
                }

                ADX adx = NewAdx("T3");
                adx.Process(MakeCandles(ParityBars));
                List<List<decimal>> current = new List<List<decimal>>();
                current.Add(adx.ValuesADX);
                current.Add(adx.ValuesDiPlus);
                current.Add(adx.ValuesDiMinus);

                int mismatches = 0;
                string first = "";
                foreach (string row in golden)
                {
                    if (row.StartsWith("#") || row.Length == 0)
                    {
                        continue;
                    }
                    string[] parts = row.Split(';');
                    int bar = int.Parse(parts[0], CultureInfo.InvariantCulture);
                    for (int s = 0; s < 3; s++)
                    {
                        decimal expected = decimal.Parse(parts[1 + s], CultureInfo.InvariantCulture);
                        if (current[s][bar] != expected)
                        {
                            mismatches++;
                            if (first.Length == 0)
                            {
                                first = "bar " + bar + " series " + s + " golden " + Ser(expected) + " actual " + Ser(current[s][bar]);
                            }
                        }
                    }
                }

                lines.Add(mismatches == 0
                    ? "T3 PASS length=14 parity vs golden, bars=" + ParityBars
                    : "T3 FAIL length=14 parity mismatch=" + mismatches + " first: " + first);
            }
            catch (Exception error)
            {
                lines.Add("T3 FAIL length=14 parity threw " + error.GetType().Name + ": " + error.Message);
            }
            return lines;
        }

        // T4 recovery: run with length 0, then set 14 and Reload; result must equal a from-scratch run.
        private static List<string> Test4(string goldenPath)
        {
            List<string> lines = new List<string>();
            try
            {
                ADX scarred = NewAdx("T4");
                scarred._length.ValueInt = 0;
                scarred.Process(MakeCandles(RecoveryBars));

                for (int i = 1; i < RecoveryBars; i++)
                {
                    if (scarred.ValuesADX[i] != 0m)
                    {
                        lines.Add("T4 FAIL stage1 bar " + i + " nonzero " + Ser(scarred.ValuesADX[i]));
                        return lines;
                    }
                }

                scarred._length.ValueInt = 14;
                scarred.Reload();

                ADX fresh = NewAdx("T4f");
                fresh.Process(MakeCandles(RecoveryBars));

                int mismatches = 0;
                string first = "";
                for (int i = 0; i < RecoveryBars; i++)
                {
                    if (scarred.ValuesADX[i] != fresh.ValuesADX[i]
                        || scarred.ValuesDiPlus[i] != fresh.ValuesDiPlus[i]
                        || scarred.ValuesDiMinus[i] != fresh.ValuesDiMinus[i])
                    {
                        mismatches++;
                        if (first.Length == 0)
                        {
                            first = "bar " + i + " recovered " + Ser(scarred.ValuesADX[i]) + " fresh " + Ser(fresh.ValuesADX[i]);
                        }
                    }
                }

                if (mismatches > 0)
                {
                    lines.Add("T4 FAIL recovery parity mismatch=" + mismatches + " first: " + first);
                    return lines;
                }

                if (File.Exists(goldenPath))
                {
                    foreach (string row in File.ReadAllLines(goldenPath))
                    {
                        if (row.StartsWith("#") || row.Length == 0)
                        {
                            continue;
                        }
                        string[] parts = row.Split(';');
                        int bar = int.Parse(parts[0], CultureInfo.InvariantCulture);
                        if (bar >= RecoveryBars)
                        {
                            continue;
                        }
                        if (scarred.ValuesADX[bar] != decimal.Parse(parts[1], CultureInfo.InvariantCulture))
                        {
                            lines.Add("T4 FAIL recovered series differs from golden at bar " + bar);
                            return lines;
                        }
                    }
                }

                lines.Add("T4 PASS recovery: 0->14 Reload equals fresh length=14 run, bars=" + RecoveryBars);
            }
            catch (Exception error)
            {
                lines.Add("T4 FAIL recovery threw " + error.GetType().Name + " (pre-fix RED signature DivideByZeroException)");
            }
            return lines;
        }

        // T5 sentinel: the bundled consumer must treat an all-zero ADX series as no data and skip bars.
        private static List<string> Test5()
        {
            List<string> lines = new List<string>();
            try
            {
                PriceChannelAdaptive pca = new PriceChannelAdaptive();
                pca.Init("PcaUnitsT5", StartProgram.IsTester);
                ((IndicatorParameterInt)pca.Parameters[0]).ValueInt = 10;
                pca.Process(MakeCandles(ConsumerBars));

                List<decimal> adx = pca.IncludeIndicators[0].DataSeries[0].Values;
                List<decimal> up = pca.DataSeries[0].Values;
                List<decimal> length = pca.DataSeries[2].Values;

                List<string> problems = new List<string>();
                int warmupEnd = 2 * 10 - 1;
                for (int i = 0; i < warmupEnd; i++)
                {
                    if (adx[i] != 0m)
                    {
                        problems.Add("adx not warmup-zero at bar " + i + " = " + Ser(adx[i]));
                        break;
                    }
                }
                if (problems.Count == 0 && adx[warmupEnd] == 0m)
                {
                    problems.Add("synthetic data sanity: adx never left warmup");
                }
                for (int i = 0; i < warmupEnd; i++)
                {
                    if (length[i] != 0m || up[i] != 0m)
                    {
                        problems.Add("consumer wrote values at bar " + i + " x=" + Ser(length[i]) + " up=" + Ser(up[i]) + " adx=" + Ser(adx[i]));
                        break;
                    }
                }

                lines.Add(problems.Count == 0
                    ? "T5 PASS consumer: zero adx bars skipped without exception, up written at last bar=" + (up[ConsumerBars - 1] != 0m)
                    : "T5 FAIL consumer: " + problems[0]);
            }
            catch (Exception error)
            {
                lines.Add("T5 FAIL consumer threw " + error.GetType().Name + ": " + error.Message);
            }
            return lines;
        }

        private static ADX NewAdx(string tag)
        {
            ADX indicator = new ADX();
            indicator.Init("AdxUnits" + tag, StartProgram.IsTester);
            return indicator;
        }

        private static void CaptureGolden(string goldenPath)
        {
            ADX adx = NewAdx("G");
            adx.Process(MakeCandles(ParityBars));

            List<string> rows = new List<string>();
            rows.Add("# ADX length=14 reference captured on the pre-fix baseline build");
            for (int i = 0; i < ParityBars; i++)
            {
                rows.Add(string.Join(";",
                    i.ToString(CultureInfo.InvariantCulture),
                    Ser(adx.ValuesADX[i]),
                    Ser(adx.ValuesDiPlus[i]),
                    Ser(adx.ValuesDiMinus[i])));
            }
            File.WriteAllText(goldenPath, string.Join(Environment.NewLine, rows) + Environment.NewLine, new UTF8Encoding(false));
        }

        private static List<decimal> GetPrivateSeries(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
            {
                throw new InvalidOperationException("private field not found: " + fieldName);
            }
            return (List<decimal>)field.GetValue(target);
        }

        private static string Ser(decimal value)
        {
            return value.ToString("G29", CultureInfo.InvariantCulture);
        }

        // Deterministic candles: integer-only arithmetic so every build feeds the engine the same input.
        private static List<Candle> MakeCandles(int count)
        {
            List<Candle> candles = new List<Candle>();
            decimal prev = 10000m;
            DateTime start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            for (int i = 0; i < count; i++)
            {
                long mix = ((long)i * 2654435761L) % 1000000007L + 1L;
                decimal drift = (decimal)(mix % 2001L) / 10m - 100m;
                decimal open = prev;
                decimal close = open + drift;
                if (close < 2000m)
                {
                    close = open + Math.Abs(drift) + 50m;
                }
                decimal high = Math.Max(open, close) + (decimal)(1L + mix % 97L) / 10m;
                decimal low = Math.Min(open, close) - (decimal)(1L + (mix / 7L) % 97L) / 10m;
                if (low <= 0m)
                {
                    low = Math.Min(open, close) / 2m;
                }

                Candle candle = new Candle();
                candle.TimeStart = start.AddMinutes(i);
                candle.Open = open;
                candle.High = high;
                candle.Low = low;
                candle.Close = close;
                candle.Volume = 1000m;
                candles.Add(candle);
                prev = close;
            }

            return candles;
        }
    }
}
