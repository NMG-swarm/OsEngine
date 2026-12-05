/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.IO;
using OsEngine.Market;
using OsEngine.OsData;

namespace Bug0904Flags
{
    // T4, the new-record inheritance unit and the OdtS gap flag units G1f/G2f/G3f. These checks read
    // SecurityToLoad.TimeWindowFollowsSet (planned F1), therefore this project does not compile on baseline
    // e5c2df9ad: that compile failure is the compile-RED proof. It builds and runs green only on the fixed
    // engine. The behavioural reproduction of the same expectations on baseline lives in Bug0904Stands.

    public static class Program
    {
        static int _checks;
        static int _failed;

        public static int Main(string[] args)
        {
            string shaPrefix = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--sha" && i + 1 < args.Length)
                {
                    shaPrefix = args[++i].ToLowerInvariant();
                }
            }

            if (shaPrefix == null || shaPrefix.Length < 8)
            {
                Console.WriteLine("usage: Bug0904Flags --sha <sha256-prefix of the fixed OsEngine.dll>");
                return 2;
            }

            string actual = Sha256Of(typeof(OsDataSet).Assembly.Location);
            Console.WriteLine("OsEngine.dll sha256 = " + actual);

            if (!actual.StartsWith(shaPrefix))
            {
                Console.WriteLine("[GATE] seeded dll does not match the pinned sha, refusing to run");
                return 9;
            }

            CaseU1();
            CaseU2();
            CaseU3();
            CaseG1f();
            CaseG2f();
            CaseG3f();

            Console.WriteLine($"SUMMARY checks={_checks} failed={_failed}");
            Console.WriteLine(_failed == 0 ? "RESULT GREEN" : "RESULT RED");

            return _failed == 0 ? 0 : 1;
        }

        // U1: Load of the mixed file (following, individual, legacy line from the reproduced old writer)
        // must derive flags true / false / true.
        static void CaseU1()
        {
            Console.WriteLine("== U1 derivation on Load ==");
            BuildMixedFixture("t4u1", "Set_BUG0904MIX");

            OsDataSet set = Bug0904Stands.Fixture.LoadSet("Set_BUG0904MIX");
            Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                "U1.0", "mixed file loads 3 rows",
                "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

            Check(set.SecuritiesLoad[0].TimeWindowFollowsSet, "U1.1", "following row derives flag true", "flag");
            Check(!set.SecuritiesLoad[1].TimeWindowFollowsSet, "U1.2", "individual row derives flag false", "flag");
            Check(set.SecuritiesLoad[2].TimeWindowFollowsSet, "U1.3", "legacy row derives flag true", "flag");
            Check(Bug0904Stands.Fixture.EngineErrors.Count == 0, "U1.9", "no engine error logs",
                string.Join(" || ", Bug0904Stands.Fixture.EngineErrors.ToArray()));
        }

        // U2: LoadSecurityFromFile must derive the same flags as Load.
        static void CaseU2()
        {
            Console.WriteLine("== U2 derivation on LoadSecurityFromFile ==");
            BuildMixedFixture("t4u2", "Set_BUG0904MIX");
            string path = Bug0904Stands.Fixture.SettingsPath("Set_BUG0904MIX");

            OsDataSet set = Bug0904Stands.Fixture.LoadFromFile(path, "MIX2");
            Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                "U2.0", "file loads 3 rows through LoadSecurityFromFile",
                "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

            Check(set.SecuritiesLoad[0].TimeWindowFollowsSet, "U2.1", "following row derives flag true", "flag");
            Check(!set.SecuritiesLoad[1].TimeWindowFollowsSet, "U2.2", "individual row derives flag false", "flag");
            Check(set.SecuritiesLoad[2].TimeWindowFollowsSet, "U2.3", "legacy row derives flag true", "flag");
            Check(Bug0904Stands.Fixture.EngineErrors.Count == 0, "U2.9", "no engine error logs",
                string.Join(" || ", Bug0904Stands.Fixture.EngineErrors.ToArray()));
        }

        // U3: a new runtime record inherits the set window, the flag stays true (OdB remark (в)).
        static void CaseU3()
        {
            Console.WriteLine("== U3 new runtime record inherits window ==");
            Bug0904Stands.Fixture.PrepareWorkDir("t4u3");

            OsDataSet set = new OsDataSet("Set_BUG0904NEW");
            Bug0904Stands.Fixture.Hook(set);

            set.BaseSettings.TimeStart = Bug0904Stands.Fixture.NewStart;
            set.BaseSettings.TimeEnd = Bug0904Stands.Fixture.NewEnd;
            set.BaseSettings.Regime = DataSetState.Off;
            set.BaseSettings.Source = ServerType.None;

            SecurityToLoad record = new SecurityToLoad();
            record.SetName = "Set_BUG0904NEW";
            record.SecName = "BRG3";
            record.SecId = "BRG3_T";
            record.SecClass = "SPF";
            record.SecExchange = "MOEX";
            record.CopySettingsFromParam(set.BaseSettings);

            Check(record.TimeWindowFollowsSet, "U3.1", "fresh record keeps flag true", "flag");
            Check(record.SettingsToLoadSecurities.TimeStart == Bug0904Stands.Fixture.NewStart
                && record.SettingsToLoadSecurities.TimeEnd == Bug0904Stands.Fixture.NewEnd,
                "U3.2", "fresh record inherited window C",
                Bug0904Stands.Fixture.WindowText(record));
        }

        // Mixed fixture: line 1 modern following row, line 2 modern individual row, line 3 a legacy-format
        // line appended as the reproduced old writer produced it. Set window equals the legacy dates, so
        // U1.3 asserts the legacy following case of acceptance criterion A5.
        static void BuildMixedFixture(string work, string setName)
        {
            Bug0904Stands.Fixture.PrepareWorkDir(work);

            OsDataSet set = new OsDataSet(setName);
            Bug0904Stands.Fixture.Hook(set);

            set.BaseSettings.Regime = DataSetState.Off;
            set.BaseSettings.TimeStart = Bug0904Stands.Fixture.LegacySetStart;
            set.BaseSettings.TimeEnd = Bug0904Stands.Fixture.LegacySetEnd;
            set.BaseSettings.Source = ServerType.None;
            set.BaseSettings.MarketDepthDepth = 5;
            set.SecuritiesLoad = new System.Collections.Generic.List<SecurityToLoad>();

            string[] names = { "BRG0", "BRG1" };

            for (int i = 0; i < names.Length; i++)
            {
                SecurityToLoad record = new SecurityToLoad();
                record.SetName = setName;
                record.SecName = names[i];
                record.SecId = names[i] + "_T";
                record.SecClass = "SPF";
                record.SecExchange = "MOEX";
                record.PriceStep = 1m;
                record.VolumeStep = 1m;
                record.CopySettingsFromParam(set.BaseSettings);
                set.SecuritiesLoad.Add(record);
            }

            set.SecuritiesLoad[1].SettingsToLoadSecurities.TimeStart = Bug0904Stands.Fixture.IndStart;
            set.SecuritiesLoad[1].SettingsToLoadSecurities.TimeEnd = Bug0904Stands.Fixture.IndEnd;

            set.Save();

            Bug0904Stands.LegacySecurityLine legacyRow = new Bug0904Stands.LegacySecurityLine();
            legacyRow.SecName = "BRG2";
            legacyRow.SecId = "BRG2_T";
            legacyRow.SecClass = "SPF";
            legacyRow.SecExchange = "MOEX";
            legacyRow.SetName = setName;
            legacyRow.SettingsToLoadSecurities.TimeStart = Bug0904Stands.Fixture.LegacySetStart;
            legacyRow.SettingsToLoadSecurities.TimeEnd = Bug0904Stands.Fixture.LegacySetEnd;

            using (StreamWriter writer = new StreamWriter(Bug0904Stands.Fixture.SettingsPath(setName), true))
            {
                writer.WriteLine(legacyRow.GetSaveStr());
            }
        }

        // G1f (OdtS plan-20261205-003): asymmetric rows (one field equal to the set) must derive flag false,
        // so the F3 gate freezes both fields of the whole window, not just the differing one.
        static void CaseG1f()
        {
            Console.WriteLine("== G1f asymmetric rows derive flag false ==");
            Bug0904Stands.Fixture.PrepareWorkDir("g1f");

            try
            {
                Bug0904Stands.Fixture.CreateSetRows("Set_G1", new string[] { "S1", "S2", "S3" },
                    new System.DateTime[] { Bug0904Stands.Fixture.NewStart, Bug0904Stands.Fixture.G1S2Start, Bug0904Stands.Fixture.G1S3Start },
                    new System.DateTime[] { Bug0904Stands.Fixture.G1S1End, Bug0904Stands.Fixture.NewEnd, Bug0904Stands.Fixture.G1S3End });

                OsDataSet set = Bug0904Stands.Fixture.LoadSet("Set_G1");
                Check(set.SecuritiesLoad != null && set.SecuritiesLoad.Count == 3,
                    "G1f.0", "Set_G1 loads 3 rows", "rows=" + (set.SecuritiesLoad == null ? -1 : set.SecuritiesLoad.Count));

                Check(!set.SecuritiesLoad[0].TimeWindowFollowsSet, "G1f.1", "S1 Start-equal End-different derives false", "flag");
                Check(!set.SecuritiesLoad[1].TimeWindowFollowsSet, "G1f.2", "S2 Start-different End-equal derives false", "flag");
                Check(!set.SecuritiesLoad[2].TimeWindowFollowsSet, "G1f.3", "S3 both-different derives false", "flag");

                Bug0904Stands.Fixture.CreateSetRows("Set_G1M", new string[] { "M1", "M2" },
                    new System.DateTime[] { Bug0904Stands.Fixture.G1M1Start, Bug0904Stands.Fixture.NewStart },
                    new System.DateTime[] { Bug0904Stands.Fixture.NewEnd, Bug0904Stands.Fixture.G1M2End });

                OsDataSet mirror = Bug0904Stands.Fixture.LoadSet("Set_G1M");
                Check(!mirror.SecuritiesLoad[0].TimeWindowFollowsSet && !mirror.SecuritiesLoad[1].TimeWindowFollowsSet,
                    "G1f.4", "mirror shapes derive false", "flags");

                Bug0904Stands.Fixture.CreateSetRows("Set_G1F", new string[] { "F1", "F2", "F3" },
                    new System.DateTime[] { Bug0904Stands.Fixture.G1F1Start, Bug0904Stands.Fixture.G1F2Start, Bug0904Stands.Fixture.G1S3Start },
                    new System.DateTime[] { Bug0904Stands.Fixture.G1F1End, Bug0904Stands.Fixture.G1F2End, Bug0904Stands.Fixture.G1S3End });

                OsDataSet freeze = Bug0904Stands.Fixture.LoadSet("Set_G1F");
                bool allFalse = true;
                for (int i = 0; i < freeze.SecuritiesLoad.Count; i++)
                {
                    if (freeze.SecuritiesLoad[i].TimeWindowFollowsSet)
                    {
                        allFalse = false;
                    }
                }

                Check(allFalse, "G1f.5", "all-individual set derives false for every row", "flags per row");
                Check(Bug0904Stands.Fixture.EngineErrors.Count == 0, "G1f.9", "no engine error logs",
                    string.Join(" || ", Bug0904Stands.Fixture.EngineErrors.ToArray()));
            }
            finally
            {
                Bug0904Stands.Fixture.CleanupData();
            }
        }

        // G2f (OdtS plan-20261205-003): a legacy row whose window differs from the set must derive flag false,
        // including the FC-1 dotted-date fixture: under either parse branch the row differs from the set window.
        static void CaseG2f()
        {
            Console.WriteLine("== G2f legacy individual rows derive flag false ==");
            Bug0904Stands.Fixture.PrepareWorkDir("g2f");

            try
            {
                Bug0904Stands.Fixture.BuildLegacySet("Set_G2A", Bug0904Stands.Fixture.G2ASetStart,
                    Bug0904Stands.Fixture.G2ASetEnd, "BRG0", Bug0904Stands.Fixture.G2ARowStart, Bug0904Stands.Fixture.G2ARowEnd);

                OsDataSet pair = Bug0904Stands.Fixture.LoadSet("Set_G2A");
                Check(pair.SecuritiesLoad != null && pair.SecuritiesLoad.Count == 1
                    && !pair.SecuritiesLoad[0].TimeWindowFollowsSet,
                    "G2f.1", "legacy row with window != set derives false",
                    "rows=" + (pair.SecuritiesLoad == null ? -1 : pair.SecuritiesLoad.Count));

                Bug0904Stands.Fixture.BuildLegacySet("Set_G2B", Bug0904Stands.Fixture.G2BSetStart,
                    Bug0904Stands.Fixture.G2BSetEnd, "BRG1", Bug0904Stands.Fixture.G2BRowStart, Bug0904Stands.Fixture.G2BRowEnd);

                OsDataSet fc1 = Bug0904Stands.Fixture.LoadSet("Set_G2B");
                bool differs = fc1.SecuritiesLoad != null && fc1.SecuritiesLoad.Count == 1
                    && (fc1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart != fc1.BaseSettings.TimeStart
                        || fc1.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd != fc1.BaseSettings.TimeEnd);
                string fc1Detail = fc1.SecuritiesLoad == null || fc1.SecuritiesLoad.Count == 0
                    ? "rows=" + (fc1.SecuritiesLoad == null ? -1 : fc1.SecuritiesLoad.Count)
                    : "row=" + Bug0904Stands.Fixture.WindowText(fc1.SecuritiesLoad[0])
                        + " set=" + Bug0904Stands.Fixture.WindowText(fc1.BaseSettings);
                Check(differs, "G2f.2", "FC-1 row stays different from the set under the actual parse", fc1Detail);
                Check(fc1.SecuritiesLoad != null && fc1.SecuritiesLoad.Count == 1
                    && !fc1.SecuritiesLoad[0].TimeWindowFollowsSet,
                    "G2f.3", "FC-1 row derives false", "flag");

                Check(Bug0904Stands.Fixture.EngineErrors.Count == 0, "G2f.9", "no engine error logs",
                    string.Join(" || ", Bug0904Stands.Fixture.EngineErrors.ToArray()));
            }
            finally
            {
                Bug0904Stands.Fixture.CleanupData();
            }
        }

        // G3f (OdtS plan-20261205-003): across apply cycles with moving base windows the derived flags must be
        // identical on every reload: the individual row false, following rows true, no flip-flop.
        static void CaseG3f()
        {
            Console.WriteLine("== G3f flags stable across apply cycles ==");
            Bug0904Stands.Fixture.PrepareWorkDir("g3f");

            try
            {
                Bug0904Stands.Fixture.CreateAndSaveSet("Set_G3", true);

                OsDataSet cycle1 = Bug0904Stands.Fixture.ApplyBaseAndReload("Set_G3",
                    Bug0904Stands.Fixture.NewStart, Bug0904Stands.Fixture.NewEnd, "MOEX-C");
                Check(cycle1.SecuritiesLoad[0].TimeWindowFollowsSet == false
                    && cycle1.SecuritiesLoad[1].TimeWindowFollowsSet && cycle1.SecuritiesLoad[2].TimeWindowFollowsSet,
                    "G3f.1", "cycle 1 flags false/true/true", "flags");

                OsDataSet cycle2 = Bug0904Stands.Fixture.ApplyBaseAndReload("Set_G3",
                    Bug0904Stands.Fixture.G3DStart, Bug0904Stands.Fixture.G3DEnd, "MOEX-D");
                Check(cycle2.SecuritiesLoad[0].TimeWindowFollowsSet == false
                    && cycle2.SecuritiesLoad[1].TimeWindowFollowsSet && cycle2.SecuritiesLoad[2].TimeWindowFollowsSet,
                    "G3f.2", "cycle 2 flags unchanged after base move to D", "flags");

                OsDataSet cycle3 = Bug0904Stands.Fixture.ApplyBaseAndReload("Set_G3",
                    Bug0904Stands.Fixture.G3EStart, Bug0904Stands.Fixture.G3EEnd, "MOEX-E");
                Check(cycle3.SecuritiesLoad[0].TimeWindowFollowsSet == false
                    && cycle3.SecuritiesLoad[1].TimeWindowFollowsSet && cycle3.SecuritiesLoad[2].TimeWindowFollowsSet,
                    "G3f.3", "cycle 3 flags unchanged after base move to E", "flags");

                Check(Bug0904Stands.Fixture.EngineErrors.Count == 0, "G3f.9", "no engine error logs",
                    string.Join(" || ", Bug0904Stands.Fixture.EngineErrors.ToArray()));
            }
            finally
            {
                Bug0904Stands.Fixture.CleanupData();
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

        static string Sha256Of(string path)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            using (FileStream fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] hash = sha.ComputeHash(fs);
                System.Text.StringBuilder sb = new System.Text.StringBuilder();

                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }

                return sb.ToString();
            }
        }
    }
}
