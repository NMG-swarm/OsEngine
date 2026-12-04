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
    // T4 and the new-record inheritance unit. These checks read SecurityToLoad.TimeWindowFollowsSet (planned F1),
    // therefore this project does not compile on baseline e5c2df9ad: that compile failure is the compile-RED proof.
    // The behavioural reproduction of the same expectation on baseline lives in Bug0904Stands (T1/T5).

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
