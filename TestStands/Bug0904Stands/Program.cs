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
    // Behavioural stands for the per-security time window preservation (T1, T2, T3, T5 of the approved plan).
    // They touch no new API and compile against baseline e5c2df9ad; on baseline T1/T2/T5 must FAIL (RED pin),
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
                Console.WriteLine("usage: Bug0904Stands <t1|t2|t3|t5|all> --sha <sha256-prefix of seeded OsEngine.dll>");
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
