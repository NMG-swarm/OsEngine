/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using OsEngine.OsData;

namespace Bug0904Stands
{
    // Behavioural stands for the per-security time window preservation (T1, T2, T3, T5 and the OdtS gaps G1, G2, G3).
    // They touch no new API and compile against baseline e5c2df9ad; on baseline T1/T2/T5/G1/G2/G3 must FAIL (RED pin),
    // T3 is the BC guard and must PASS on both pins. The flag-derivation cases live in Bug0904Flags.

    public static class Program
    {
        static int _checks;
        static int _failed;

        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Console.WriteLine("[CRASH] " + (e.ExceptionObject as Exception)?.ToString());
                Environment.Exit(8);
            };

            string mode = "all";
            string shaPrefix = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--sha" && i + 1 < args.Length)
                {
                    shaPrefix = args[++i].ToLowerInvariant();
                }
                else
                {
                    mode = args[i].ToLowerInvariant();
                }
            }

            if (shaPrefix == null || shaPrefix.Length < 8)
            {
                Console.WriteLine("usage: Bug0904Stands <t1|t2|t3|t5|g1|g2|g3|all> --sha <sha256-prefix of seeded OsEngine.dll>");
                return 2;
            }

            string actual = Sha256Of(typeof(OsDataSet).Assembly.Location);
            Console.WriteLine("OsEngine.dll sha256 = " + actual);

            if (!actual.StartsWith(shaPrefix))
            {
                Console.WriteLine("[GATE] seeded dll does not match the pinned sha, refusing to run");
                return 9;
            }

            Console.WriteLine("CWD = " + Directory.GetCurrentDirectory());

            if (mode == "all" || mode == "t1")
            {
                CaseT1();
            }

            if (mode == "all" || mode == "t2")
            {
                CaseT2();
            }

            if (mode == "all" || mode == "t3")
            {
                CaseT3();
            }

            if (mode == "all" || mode == "t5")
            {
                CaseT5();
            }

            if (mode == "all" || mode == "g1")
            {
                CaseG1();
            }

            if (mode == "all" || mode == "g2")
            {
                CaseG2();
            }

            if (mode == "all" || mode == "g3")
            {
                CaseG3();
            }

            Console.WriteLine($"SUMMARY checks={_checks} failed={_failed}");
            Console.WriteLine(_failed == 0 ? "RESULT GREEN" : "RESULT RED");

            return _failed == 0 ? 0 : 1;
        }

        // T1: individual row (window B) must keep its window after the set-settings apply (window C);
        // following rows and TF flags must still receive the set values. RED on baseline for the individual row.
        static void CaseT1()
        {
            Console.WriteLine("== T1 individual window survives set apply ==");
            Fixture.PrepareWorkDir("t1");
            const string setName = "Set_BUG0904T1";

            OsDataSet created = Fixture.CreateAndSaveSet(setName, true);

            Check(created.SecuritiesLoad.Count == 3, "T1.0", "fixture saved 3 rows", "rows=" + created.SecuritiesLoad.Count);

            OsDataSet set = Fixture.LoadSet(setName);
            Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                "T1.0b", "set reloads with 3 rows", "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

            Console.WriteLine("  loaded windows: BRG0=" + Fixture.WindowText(set.SecuritiesLoad[0])
                + " BRG1=" + Fixture.WindowText(set.SecuritiesLoad[1])
                + " SBER=" + Fixture.WindowText(set.SecuritiesLoad[2]));

            Fixture.ApplyWindowToBase(set, "MOEX-C");
            Fixture.CopyToAll(set);

            Check(set.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.IndStart
                && set.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                "T1.1", "BRG0 keeps window B", "got " + Fixture.WindowText(set.SecuritiesLoad[0]));

            Check(set.SecuritiesLoad[1].SettingsToLoadSecurities.TimeStart == Fixture.NewStart
                && set.SecuritiesLoad[1].SettingsToLoadSecurities.TimeEnd == Fixture.NewEnd,
                "T1.2", "BRG1 follows window C", "got " + Fixture.WindowText(set.SecuritiesLoad[1]));

            Check(set.SecuritiesLoad[2].SettingsToLoadSecurities.TimeStart == Fixture.NewStart
                && set.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.NewEnd,
                "T1.3", "SBER follows window C", "got " + Fixture.WindowText(set.SecuritiesLoad[2]));

            Check(set.SecuritiesLoad[0].SettingsToLoadSecurities.Tf15MinuteIsOn
                && set.SecuritiesLoad[1].SettingsToLoadSecurities.Tf15MinuteIsOn
                && set.SecuritiesLoad[2].SettingsToLoadSecurities.Tf15MinuteIsOn,
                "T1.4", "TF flag mass apply reaches every row", "Tf15Minute per row");

            Check(set.SecuritiesLoad[0].SettingsToLoadSecurities.SourceName == "MOEX-C"
                && set.SecuritiesLoad[2].SettingsToLoadSecurities.SourceName == "MOEX-C",
                "T1.5", "source name mass apply reaches every row", "SourceName per row");

            Check(Fixture.EngineErrors.Count == 0, "T1.9", "no engine error logs", Join(Fixture.EngineErrors));
        }

        // T2: persistence. After the apply and Save the file and a fresh Load must still carry window B
        // for the individual row. RED on baseline.
        static void CaseT2()
        {
            Console.WriteLine("== T2 persistence of the individual window ==");
            Fixture.PrepareWorkDir("t2");
            const string setName = "Set_BUG0904T2";

            Fixture.CreateAndSaveSet(setName, true);

            OsDataSet set = Fixture.LoadSet(setName);
            Fixture.ApplyWindowToBase(set, "MOEX-C");
            Fixture.CopyToAll(set);
            set.Save();

            string raw = File.ReadAllText(Fixture.SettingsPath(setName));

            Check(raw.Contains(Fixture.IndEndInvariant), "T2.1", "Settings.txt keeps B for BRG0 line",
                "expected substring " + Fixture.IndEndInvariant);

            Check(set.SecuritiesLoad[0].GetSaveStr().Contains(Fixture.IndEndInvariant),
                "T2.2", "BRG0 GetSaveStr keeps window B", "expected substring " + Fixture.IndEndInvariant);

            OsDataSet reloaded = Fixture.LoadSet(setName);
            Check(reloaded.SecuritiesLoad != null && reloaded.SecuritiesLoad.Count == 3,
                "T2.3", "file reloads with 3 rows", "rows=" + (reloaded.SecuritiesLoad == null ? -1 : reloaded.SecuritiesLoad.Count));

            Check(reloaded.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                "T2.4", "reloaded BRG0 window end is B", "got " + Fixture.WindowText(reloaded.SecuritiesLoad[0]));

            Check(Fixture.EngineErrors.Count == 0, "T2.9", "no engine error logs", Join(Fixture.EngineErrors));
        }

        // T3: BC guard. Rows equal to the set window inherit it after the apply; a legacy-format file
        // written by the reproduced 1f7203f8 writer loads and its window equals the set window.
        // This case must PASS on baseline and on the fix.
        static void CaseT3()
        {
            Console.WriteLine("== T3 BC guard: following rows and legacy file ==");
            Fixture.PrepareWorkDir("t3");
            const string setName = "Set_BUG0904T3";

            Fixture.CreateAndSaveSet(setName, false);
            OsDataSet set = Fixture.LoadSet(setName);

            Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                "T3.0", "all-following set reloads with 3 rows", "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

            Fixture.ApplyWindowToBase(set, "MOEX-C");
            Fixture.CopyToAll(set);

            bool allNew = true;
            for (int i = 0; i < set.SecuritiesLoad.Count; i++)
            {
                if (set.SecuritiesLoad[i].SettingsToLoadSecurities.TimeStart != Fixture.NewStart
                    || set.SecuritiesLoad[i].SettingsToLoadSecurities.TimeEnd != Fixture.NewEnd)
                {
                    allNew = false;
                }
            }

            Check(allNew, "T3.1", "every following row got window C", "windows per row");

            // T3b: legacy file from the reproduced old writer must be readable and its row window must equal the set window.
            string legacyDir = Path.Combine(Directory.GetCurrentDirectory(), "legacy");
            Directory.CreateDirectory(legacyDir);
            string legacyPath = Path.Combine(legacyDir, "Settings.txt");

            LegacyBlob legacyBase = new LegacyBlob();
            legacyBase.TimeStart = Fixture.LegacySetStart;
            legacyBase.TimeEnd = Fixture.LegacySetEnd;

            LegacySecurityLine legacyRow = new LegacySecurityLine();
            legacyRow.SecName = "BRG2";
            legacyRow.SecId = "BRG2_T";
            legacyRow.SecClass = "SPF";
            legacyRow.SecExchange = "MOEX";
            legacyRow.SetName = "Set_BUG0904LEG";
            legacyRow.SettingsToLoadSecurities.TimeStart = Fixture.LegacySetStart;
            legacyRow.SettingsToLoadSecurities.TimeEnd = Fixture.LegacySetEnd;

            LegacySettingsFile.Write(legacyPath, legacyBase, legacyRow);

            Fixture.PrepareWorkDir("t3b");
            Directory.CreateDirectory(Path.Combine("Data", "Set_BUG0904LEG"));
            File.Copy(legacyPath, Fixture.SettingsPath("Set_BUG0904LEG"));

            OsDataSet legacySet = Fixture.LoadSet("Set_BUG0904LEG");
            Check(legacySet.SecuritiesLoad != null && legacySet.SecuritiesLoad.Count == 1,
                "T3.2", "legacy file loads one row", "rows=" + (legacySet.SecuritiesLoad == null ? -1 : legacySet.SecuritiesLoad.Count));

            if (legacySet.SecuritiesLoad != null && legacySet.SecuritiesLoad.Count == 1)
            {
                Check(legacySet.SecuritiesLoad[0].SecName == "BRG2", "T3.3", "legacy row name parsed",
                    "got " + legacySet.SecuritiesLoad[0].SecName);

                Check(legacySet.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == legacySet.BaseSettings.TimeStart
                    && legacySet.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == legacySet.BaseSettings.TimeEnd,
                    "T3.4", "legacy row window equals the set window",
                    "row=" + Fixture.WindowText(legacySet.SecuritiesLoad[0])
                    + " set=" + Fixture.WindowText(legacySet.BaseSettings));
            }

            Check(Fixture.EngineErrors.Count == 0, "T3.9", "no engine error logs", Join(Fixture.EngineErrors));
        }

        // T5: headless replica of the OK button path, the body of OsDataSetUi.SaveSettings (:499-555)
        // replayed on a real OsDataSet. File-level acceptance A1: after the apply and Save the individual
        // line still carries B while the following lines carry C. RED on baseline.
        static void CaseT5()
        {
            Console.WriteLine("== T5 SaveSettings body replica on file level ==");
            Fixture.PrepareWorkDir("t5");
            const string setName = "Set_BUG0904T5";

            Fixture.CreateAndSaveSet(setName, true);
            OsDataSet set = Fixture.LoadSet(setName);

            // Constants below replace the WPF pickers, checkboxes and combo of the original method.
            set.BaseSettings.Regime = OsEngine.OsData.DataSetState.Off;
            set.BaseSettings.Tf1SecondIsOn = false;
            set.BaseSettings.Tf2SecondIsOn = false;
            set.BaseSettings.Tf5SecondIsOn = false;
            set.BaseSettings.Tf10SecondIsOn = false;
            set.BaseSettings.Tf15SecondIsOn = false;
            set.BaseSettings.Tf15MinuteIsOn = true;
            set.BaseSettings.Tf20SecondIsOn = false;
            set.BaseSettings.Tf30SecondIsOn = true;
            set.BaseSettings.Tf1MinuteIsOn = false;
            set.BaseSettings.Tf2MinuteIsOn = false;
            set.BaseSettings.Tf5MinuteIsOn = true;
            set.BaseSettings.Tf10MinuteIsOn = false;
            set.BaseSettings.Tf30MinuteIsOn = false;
            set.BaseSettings.Tf1HourIsOn = false;
            set.BaseSettings.Tf2HourIsOn = false;
            set.BaseSettings.Tf4HourIsOn = false;
            set.BaseSettings.TfTickIsOn = false;
            set.BaseSettings.TfDayIsOn = false;
            set.BaseSettings.TfMarketDepthIsOn = false;
            set.BaseSettings.MarketDepthDepth = 5;
            set.BaseSettings.TfMarketDepthHistIsOn = false;
            set.BaseSettings.Source = OsEngine.Market.ServerType.None;
            set.BaseSettings.SourceName = "MOEX-C";
            set.BaseSettings.TimeStart = Fixture.NewStart;
            set.BaseSettings.TimeEnd = Fixture.NewEnd;
            set.BaseSettings.NeedToUpdate = false;

            for (int i = 0; i < set.SecuritiesLoad.Count; i++)
            {
                set.SecuritiesLoad[i].CopySettingsFromParam(set.BaseSettings);
            }

            set.Save();

            string[] lines = Fixture.ReadFileLines(setName);
            Check(lines.Length == 4, "T5.0", "file has base line plus 3 rows", "lines=" + lines.Length);

            Check(lines[1].Contains(Fixture.IndEndInvariant), "T5.1", "BRG0 line in file keeps window B",
                "expected substring " + Fixture.IndEndInvariant);
            Check(lines[2].Contains(Fixture.NewEndInvariant), "T5.2", "BRG1 line in file got window C",
                "expected substring " + Fixture.NewEndInvariant);
            Check(lines[3].Contains(Fixture.NewEndInvariant), "T5.3", "SBER line in file got window C",
                "expected substring " + Fixture.NewEndInvariant);

            OsDataSet reloaded = Fixture.LoadSet(setName);
            Check(reloaded.SecuritiesLoad != null
                && reloaded.SecuritiesLoad.Count == 3
                && reloaded.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                "T5.4", "after OK-path save reloaded BRG0 keeps B",
                reloaded.SecuritiesLoad == null ? "no rows" : "got " + Fixture.WindowText(reloaded.SecuritiesLoad[0]));

            Check(Fixture.EngineErrors.Count == 0, "T5.9", "no engine error logs", Join(Fixture.EngineErrors));
        }

        // G1 (OdtS plan-20261205-003): asymmetric windows (one field equal to the set, one different) must keep
        // BOTH fields through the apply cycle, a set of only-individual rows must freeze entirely, mirrors,
        // an empty SecuritiesLoad and a second apply (idempotency) included. RED on baseline for every keeps-check.
        static void CaseG1()
        {
            Console.WriteLine("== G1 asymmetric windows keep both fields and freeze mode ==");
            Fixture.PrepareWorkDir("g1");

            try
            {
                const string setName = "Set_G1";
                Fixture.CreateSetRows(setName, new string[] { "S1", "S2", "S3" },
                    new DateTime[] { Fixture.NewStart, Fixture.G1S2Start, Fixture.G1S3Start },
                    new DateTime[] { Fixture.G1S1End, Fixture.NewEnd, Fixture.G1S3End });

                OsDataSet set = Fixture.LoadSet(setName);
                Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                    "G1.0", "Set_G1 loads 3 rows", "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

                Fixture.ApplyWindowToBase(set, "MOEX-G1");
                Fixture.CopyToAll(set);

                Check(set.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.G1S1End,
                    "G1.1", "S1 keeps its own End while Start equals the set", "got " + Fixture.WindowText(set.SecuritiesLoad[0]));

                Check(set.SecuritiesLoad[1].SettingsToLoadSecurities.TimeStart == Fixture.G1S2Start,
                    "G1.2", "S2 keeps its own Start while End equals the set", "got " + Fixture.WindowText(set.SecuritiesLoad[1]));

                Check(set.SecuritiesLoad[2].SettingsToLoadSecurities.TimeStart == Fixture.G1S3Start
                    && set.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.G1S3End,
                    "G1.3", "S3 keeps both different fields", "got " + Fixture.WindowText(set.SecuritiesLoad[2]));

                set.Save();
                string[] lines = Fixture.ReadFileLines(setName);
                Check(lines.Length == 4 && lines[1].Contains(Fixture.G1S1EndInvariant),
                    "G1.4", "file row S1 keeps End", "file rows=" + lines.Length);
                Check(lines.Length > 2 && lines[2].Contains(Fixture.G1S2StartInvariant),
                    "G1.5", "file row S2 keeps Start", "file row S2");
                Check(lines.Length > 3 && lines[3].Contains(Fixture.G1S3EndInvariant),
                    "G1.6", "file row S3 keeps End", "file row S3");

                OsDataSet reloaded = Fixture.LoadSet(setName);
                Check(reloaded.SecuritiesLoad != null && reloaded.SecuritiesLoad.Count == 3
                    && reloaded.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.G1S1End
                    && reloaded.SecuritiesLoad[1].SettingsToLoadSecurities.TimeStart == Fixture.G1S2Start
                    && reloaded.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.G1S3End,
                    "G1.7", "reload after apply cycle keeps all three asymmetric windows", "per-row windows");

                // Idempotency: a second apply over the reloaded set changes nothing further.
                Fixture.ApplyWindowToBase(reloaded, "MOEX-G1B");
                Fixture.CopyToAll(reloaded);
                reloaded.Save();
                string[] lines2 = Fixture.ReadFileLines(setName);
                Check(lines2[1].Contains(Fixture.G1S1EndInvariant)
                    && lines2[2].Contains(Fixture.G1S2StartInvariant)
                    && lines2[3].Contains(Fixture.G1S3EndInvariant),
                    "G1.8", "second apply cycle is idempotent for asymmetric rows", "file rows after apply-2");

                // Mirror set: swapped asymmetry shapes with fresh values.
                const string mirrorName = "Set_G1M";
                Fixture.CreateSetRows(mirrorName, new string[] { "M1", "M2" },
                    new DateTime[] { Fixture.G1M1Start, Fixture.NewStart },
                    new DateTime[] { Fixture.NewEnd, Fixture.G1M2End });

                OsDataSet mirror = Fixture.LoadSet(mirrorName);
                Fixture.ApplyWindowToBase(mirror, "MOEX-G1M");
                Fixture.CopyToAll(mirror);
                mirror.Save();
                string[] mLines = Fixture.ReadFileLines(mirrorName);
                Check(mirror.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.G1M1Start
                    && mirror.SecuritiesLoad[1].SettingsToLoadSecurities.TimeEnd == Fixture.G1M2End
                    && mLines[1].Contains(Fixture.G1M1StartInvariant)
                    && mLines[2].Contains(Fixture.G1M2EndInvariant),
                    "G1.M", "mirror S1/S2 shapes keep both fields in memory and file", "mirror windows");

                // Freeze mode: every row individual, the base window moves, no row window may change.
                const string freezeName = "Set_G1F";
                Fixture.CreateSetRows(freezeName, new string[] { "F1", "F2", "F3" },
                    new DateTime[] { Fixture.G1F1Start, Fixture.G1F2Start, Fixture.G1S3Start },
                    new DateTime[] { Fixture.G1F1End, Fixture.G1F2End, Fixture.G1S3End });

                OsDataSet freeze = Fixture.LoadSet(freezeName);
                Fixture.SetBaseWindow(freeze, Fixture.G3DStart, Fixture.G3DEnd, "MOEX-G1F");
                Fixture.CopyToAll(freeze);

                Check(freeze.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.G1F1Start
                    && freeze.SecuritiesLoad[1].SettingsToLoadSecurities.TimeEnd == Fixture.G1F2End
                    && freeze.SecuritiesLoad[2].SettingsToLoadSecurities.TimeStart == Fixture.G1S3Start,
                    "G1.F1", "all-individual apply changes no window in memory", "windows per row");

                freeze.Save();
                string[] fLines = Fixture.ReadFileLines(freezeName);
                Check(fLines[1].Contains(Fixture.G1F1EndInvariant)
                    && fLines[3].Contains(Fixture.G1S3EndInvariant),
                    "G1.F2", "all-individual apply changes no window in file", "file rows after frozen apply");

                OsDataSet freeze2 = Fixture.LoadSet(freezeName);
                Check(freeze2.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.G1F1End,
                    "G1.F3", "reload after frozen apply keeps F1 window", "got " + Fixture.WindowText(freeze2.SecuritiesLoad[0]));

                // Empty SecuritiesLoad: base-only file survives the apply cycle.
                const string emptyName = "Set_G1E";
                OsDataSet empty = new OsDataSet(emptyName);
                Fixture.Hook(empty);
                empty.BaseSettings.Regime = OsEngine.OsData.DataSetState.Off;
                empty.BaseSettings.TimeStart = Fixture.NewStart;
                empty.BaseSettings.TimeEnd = Fixture.NewEnd;
                empty.BaseSettings.Source = OsEngine.Market.ServerType.None;
                empty.SecuritiesLoad = new System.Collections.Generic.List<SecurityToLoad>();
                empty.Save();
                Check(Fixture.ReadFileLines(emptyName).Length == 1, "G1.E1", "empty set file has the base line only", "lines");

                OsDataSet empty2 = Fixture.LoadSet(emptyName);
                Fixture.SetBaseWindow(empty2, Fixture.G3DStart, Fixture.G3DEnd, "MOEX-G1E");
                Fixture.CopyToAll(empty2);
                empty2.Save();
                OsDataSet empty3 = Fixture.LoadSet(emptyName);
                Check(empty3.SecuritiesLoad != null && empty3.SecuritiesLoad.Count == 0,
                    "G1.E2", "empty set survives apply, save and reload", "rows=" + (empty3.SecuritiesLoad == null ? -1 : empty3.SecuritiesLoad.Count));

                Check(Fixture.EngineErrors.Count == 0, "G1.9", "no engine error logs", Join(Fixture.EngineErrors));
            }
            finally
            {
                Fixture.CleanupData();
            }
        }

        // G2 (OdtS plan-20261205-003): a legacy file (reproduced 1f7203f8 writer) with an individual window must
        // survive the apply cycle; the FC-1 dotted-date fixture records the actual parse as constants (probe run
        // 05.12 on ru-RU host: dotted dates fail the invariant try through day 31 and parse culture-correct);
        // a garbage saveArray[6] row must die loudly through the load error path without killing the process.
        static void CaseG2()
        {
            Console.WriteLine("== G2 legacy individual window and FC-1 dotted dates ==");
            Fixture.PrepareWorkDir("g2");

            try
            {
                const string pairName = "Set_G2A";
                Fixture.BuildLegacySet(pairName, Fixture.G2ASetStart, Fixture.G2ASetEnd,
                    "BRG0", Fixture.G2ARowStart, Fixture.G2ARowEnd);

                OsDataSet pair = Fixture.LoadSet(pairName);
                Check(pair.SecuritiesLoad != null && pair.SecuritiesLoad.Count == 1,
                    "G2.A0", "legacy pair loads one row", "rows=" + (pair.SecuritiesLoad == null ? -1 : pair.SecuritiesLoad.Count));

                Check(pair.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.G2ARowStart
                    && pair.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.G2ARowEnd,
                    "G2.A1", "dotted legacy dates parse to the written culture values (culture catch branch)",
                    "row=" + Fixture.WindowText(pair.SecuritiesLoad[0]));

                OsDataSet pairRe = Fixture.ApplyBaseAndReload(pairName, Fixture.NewStart, Fixture.NewEnd, "MOEX-G2A");
                Check(pairRe.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.G2ARowStart
                    && pairRe.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.G2ARowEnd,
                    "G2.A2", "legacy individual window survives apply cycle", "got " + Fixture.WindowText(pairRe.SecuritiesLoad[0]));

                string[] pairLines = Fixture.ReadFileLines(pairName);
                Check(pairLines[1].Contains(Fixture.IndEndInvariant),
                    "G2.A3", "file keeps the legacy individual End after apply and Save", "file row after apply");

                const string fc1Name = "Set_G2B";
                Fixture.BuildLegacySet(fc1Name, Fixture.G2BSetStart, Fixture.G2BSetEnd,
                    "BRG1", Fixture.G2BRowStart, Fixture.G2BRowEnd);

                OsDataSet fc1 = Fixture.LoadSet(fc1Name);
                Console.WriteLine("  FC1 actual set=" + Fixture.WindowText(fc1.BaseSettings)
                    + " row=" + Fixture.WindowText(fc1.SecuritiesLoad[0]));

                Check(fc1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.Fc1RowStartActual
                    && fc1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.Fc1RowEndActual,
                    "G2.B1", "FC-1 row parses to the pinned actual constants",
                    "actual row=" + Fixture.WindowText(fc1.SecuritiesLoad[0])
                    + " pinned=" + Fixture.Fc1RowStartActual.ToString("yyyy-MM-dd") + ".." + Fixture.Fc1RowEndActual.ToString("yyyy-MM-dd"));

                Check(fc1.BaseSettings.TimeStart == Fixture.Fc1SetStartActual
                    && fc1.BaseSettings.TimeEnd == Fixture.Fc1SetEndActual,
                    "G2.B2", "FC-1 set parses to the pinned actual constants",
                    "actual set=" + Fixture.WindowText(fc1.BaseSettings));

                OsDataSet fc1Re = Fixture.ApplyBaseAndReload(fc1Name, Fixture.NewStart, Fixture.NewEnd, "MOEX-G2B");
                Check(fc1Re.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.Fc1RowStartActual
                    && fc1Re.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.Fc1RowEndActual,
                    "G2.B3", "FC-1 individual window survives apply cycle", "got " + Fixture.WindowText(fc1Re.SecuritiesLoad[0]));

                const string junkName = "Set_G2X";
                Fixture.CreateAndSaveSet(junkName, false);
                Fixture.AppendGarbageRowLine(junkName);
                int errorsBefore = Fixture.EngineErrors.Count;

                // LoadSecurityFromFile runs post-construction, so the error hook sees the parser failure.
                OsDataSet junk = Fixture.LoadFromFile(Fixture.SettingsPath(junkName), "G2X");

                Check(Fixture.EngineErrors.Count > errorsBefore,
                    "G2.X1", "garbage saveArray[6] row logs an engine error", "errors=" + Fixture.EngineErrors.Count);

                int intact = 0;
                if (junk.SecuritiesLoad != null)
                {
                    for (int i = 0; i < junk.SecuritiesLoad.Count; i++)
                    {
                        for (int n = 0; n < Fixture.SecNames.Length; n++)
                        {
                            if (junk.SecuritiesLoad[i].SecName == Fixture.SecNames[n])
                            {
                                intact++;
                            }
                        }
                    }
                }

                Check(intact == 3 && junk.SecuritiesLoad != null && junk.SecuritiesLoad.Count == 4,
                    "G2.X2", "the three good rows survive, the garbage row only reaches its identity fields",
                    "intact=" + intact + " rows=" + (junk.SecuritiesLoad == null ? -1 : junk.SecuritiesLoad.Count));

                Check(Fixture.EngineErrors.Count == errorsBefore + 1, "G2.9",
                    "exactly one error log for the whole case, A and B segments silent",
                    "errors=" + Fixture.EngineErrors.Count);
            }
            finally
            {
                Fixture.CleanupData();
            }
        }

        // G3 (OdtS plan-20261205-003): apply, Save and reload for three cycles with a different base window each
        // cycle: the individual row never moves, following rows track the current base, no flip-flop. RED on baseline.
        static void CaseG3()
        {
            Console.WriteLine("== G3 three apply cycles with moving base windows ==");
            Fixture.PrepareWorkDir("g3");

            try
            {
                const string setName = "Set_G3";
                Fixture.CreateAndSaveSet(setName, true);

                OsDataSet cycle1 = Fixture.ApplyBaseAndReload(setName, Fixture.NewStart, Fixture.NewEnd, "MOEX-C");
                Check(cycle1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.IndStart
                    && cycle1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                    "G3.1", "cycle 1 individual row keeps B after reload", "got " + Fixture.WindowText(cycle1.SecuritiesLoad[0]));
                Check(cycle1.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.NewEnd,
                    "G3.2", "cycle 1 following row got C", "got " + Fixture.WindowText(cycle1.SecuritiesLoad[2]));
                Check(Fixture.ReadFileLines(setName)[1].Contains(Fixture.IndEndInvariant),
                    "G3.3", "cycle 1 file keeps B for the individual line", "file line 1");

                OsDataSet cycle2 = Fixture.ApplyBaseAndReload(setName, Fixture.G3DStart, Fixture.G3DEnd, "MOEX-D");
                Check(cycle2.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.IndStart
                    && cycle2.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                    "G3.4", "cycle 2 individual row still keeps B, no flip to C", "got " + Fixture.WindowText(cycle2.SecuritiesLoad[0]));
                Check(cycle2.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.G3DEnd,
                    "G3.5", "cycle 2 following row moved from C to D", "got " + Fixture.WindowText(cycle2.SecuritiesLoad[2]));
                string[] l2 = Fixture.ReadFileLines(setName);
                Check(l2[1].Contains(Fixture.IndEndInvariant) && l2[2].Contains(Fixture.G3DEndInvariant),
                    "G3.6", "cycle 2 file: individual B and following D", "file lines");

                OsDataSet cycle3 = Fixture.ApplyBaseAndReload(setName, Fixture.G3EStart, Fixture.G3EEnd, "MOEX-E");
                Check(cycle3.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart == Fixture.IndStart
                    && cycle3.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd == Fixture.IndEnd,
                    "G3.7", "cycle 3 individual row still keeps B", "got " + Fixture.WindowText(cycle3.SecuritiesLoad[0]));
                Check(cycle3.SecuritiesLoad[2].SettingsToLoadSecurities.TimeEnd == Fixture.G3EEnd,
                    "G3.8", "cycle 3 following row moved from D to E", "got " + Fixture.WindowText(cycle3.SecuritiesLoad[2]));
                Check(Fixture.ReadFileLines(setName)[2].Contains(Fixture.G3EEndInvariant),
                    "G3.9", "cycle 3 file carries E for following lines", "file line 2");

                Check(Fixture.EngineErrors.Count == 0, "G3.99", "no engine error logs", Join(Fixture.EngineErrors));
            }
            finally
            {
                Fixture.CleanupData();
            }
        }

        static void Check(bool condition, string id, string description, string detail)
        {
            _checks++;

            if (condition)
            {
                Console.WriteLine("[PASS] " + id + " " + description);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + id + " " + description + " | " + detail);
            }
        }

        static string Join(System.Collections.Generic.List<string> lines)
        {
            StringBuilder sb = new StringBuilder();

            for (int i = 0; i < lines.Count && i < 5; i++)
            {
                sb.Append(lines[i].Replace("\n", " ").Replace("\r", " "));
                sb.Append(" || ");
            }

            return sb.ToString();
        }

        static string Sha256Of(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();

                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }

                return sb.ToString();
            }
        }
    }
}
