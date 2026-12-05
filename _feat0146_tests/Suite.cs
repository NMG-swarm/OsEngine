/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using OsEngine.Entity;
using OsEngine.OsData;

namespace Feat0146Tests
{
    /// <summary>
    /// FEATURE-0146 acceptance suite (model layer). New members (ApplyTimeWindowToAllSecurities,
    /// SetOwnTimeWindow, FollowSetTimeWindow) are probed via reflection so that this assembly
    /// compiles against both the unfixed base and the fixed build: at RED every new-member test
    /// fails with MEMBER_ABSENT (substantive), characterization tests pass on the base and prove
    /// the BUG-0904 semantics the feature must not regress.
    /// </summary>
    internal static class Suite
    {
        // Fixed windows. No sub-second components: they survive the InvariantCulture save/load roundtrip.
        private static readonly DateTime W1F = new DateTime(2024, 1, 1);
        private static readonly DateTime W1T = new DateTime(2024, 6, 30);
        private static readonly DateTime W2F = new DateTime(2025, 1, 1);
        private static readonly DateTime W2T = new DateTime(2025, 3, 31);
        private static readonly DateTime W3F = new DateTime(2023, 6, 1);
        private static readonly DateTime W3T = new DateTime(2023, 12, 31);
        private static readonly DateTime OW1F = new DateTime(2022, 3, 1);
        private static readonly DateTime OW1T = new DateTime(2022, 4, 1);
        private static readonly DateTime OW2F = new DateTime(2022, 6, 1);
        private static readonly DateTime OW2T = new DateTime(2022, 7, 1);
        private static readonly DateTime OW3F = new DateTime(2021, 2, 1);
        private static readonly DateTime OW3T = new DateTime(2021, 5, 1);

        private static int _failed;
        private static int _total;

        public static int Run(string[] args)
        {
            string root = Path.Combine(Path.GetTempPath(), "feat0146_run");

            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS_ERROR cleanup: " + error.Message);
            }

            Directory.CreateDirectory(root);
            Directory.SetCurrentDirectory(root);
            Directory.CreateDirectory("Engine");
            Directory.CreateDirectory(Path.Combine("Engine", "Log"));
            Directory.CreateDirectory("Data");

            Test("T1_AppliedAll_WindowsFlagsAndClearedCount", T1);
            Test("T2_AppliedAll_PersistedToFile", T2);
            Test("T3_SetOwnTimeWindow_RowAndLoaderSync", T3);
            Test("T4_SetOwnTimeWindow_SurvivesReload", T4);
            Test("T5_FollowSetTimeWindow_ReturnsToSetWindow", T5);
            Test("T6_RegAccept_OverridesSurviveFollowingUpdates", T6);
            Test("T7_RegPaths_UpdaterAndUpdateSetAndBenchmarkSemantics", T7);
            Test("T8_CompatPreFeatureFileReloadsWithDerivedFlags", T8);
            Test("T9_AddSecurities_StartsFollowingNoInheritedOverride", T9);
            Test("T10_SaveReload_RoundtripKeepsWindowsAndFlags", T10);

            Console.WriteLine("VERDICT FAIL=" + _failed + " TOTAL=" + _total);
            return _failed;
        }

        #region Tests

        // A-APPLY-ALL (model core): mass apply sets every row to the set window,
        // flips TimeWindowFollowsSet to true and returns the count of cleared overrides.
        private static void T1()
        {
            Fixture f = Fixture.Create("Set_T1",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T),
                Fixture.RowSpec("CCC", OW2F, OW2T));

            AssertEqual(false, f.Row("AAA").TimeWindowFollowsSet, "fixture sanity: AAA loaded as override");
            AssertEqual(true, f.Row("BBB").TimeWindowFollowsSet, "fixture sanity: BBB loaded as following");

            MethodInfo apply = Member(typeof(OsDataSet), "ApplyTimeWindowToAllSecurities", Type.EmptyTypes);

            if (apply.ReturnType != typeof(int))
            {
                throw new AssertFail("ApplyTimeWindowToAllSecurities must return int (cleared override count), got " + apply.ReturnType.Name);
            }

            int cleared = (int)apply.Invoke(f.Set, null);

            AssertEqual(2, cleared, "cleared override count (AAA and CCC were overrides)");

            AssertWindow(f.Row("AAA"), W1F, W1T, "AAA after apply-all");
            AssertWindow(f.Row("CCC"), W1F, W1T, "CCC after apply-all");

            AssertEqual(true, f.Row("BBB").TimeWindowFollowsSet, "BBB flag after apply-all");
        }

        // A-APPLY-ALL (persistence): the mass apply saves the set; re-parsed Settings.txt
        // carries the set window in every row line.
        private static void T2()
        {
            Fixture f = Fixture.Create("Set_T2",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            MethodInfo apply = Member(typeof(OsDataSet), "ApplyTimeWindowToAllSecurities", Type.EmptyTypes);
            apply.Invoke(f.Set, null);

            string[] lines = File.ReadAllLines(f.SettingsPath);

            if (lines.Length < 3)
            {
                throw new AssertFail("Settings.txt must contain base + 2 row lines, found " + lines.Length);
            }

            SettingsToLoadSecurity savedBase = new SettingsToLoadSecurity();
            savedBase.Load(lines[0]);
            AssertWindowOf(savedBase, W1F, W1T, "saved set window");

            SecurityToLoad reparsed = new SecurityToLoad();
            reparsed.Load(lines[1]);
            AssertWindowOf(reparsed.SettingsToLoadSecurities, W1F, W1T, "saved row AAA window");

            Fixture reloaded = f.Reload();
            AssertWindow(reloaded.Row("AAA"), W1F, W1T, "reloaded row AAA");
            AssertEqual(true, reloaded.Row("AAA").TimeWindowFollowsSet, "reloaded AAA flag true after apply-all");
        }

        // A-EDIT-APPLY: SetOwnTimeWindow writes the own window, flips the flag to false and
        // resynchronizes loaders through the existing ActivateLoaders path (pies rebuilt, Activate).
        private static void T3()
        {
            Fixture f = Fixture.Create("Set_T3",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            MethodInfo own = Member(typeof(SecurityToLoad), "SetOwnTimeWindow",
                new[] { typeof(DateTime), typeof(DateTime) });

            own.Invoke(f.Row("BBB"), new object[] { OW3F, OW3T });

            AssertWindowOnly(f.Row("BBB"), OW3F, OW3T, "BBB after SetOwnTimeWindow");
            AssertEqual(false, f.Row("BBB").TimeWindowFollowsSet, "BBB flag false after SetOwnTimeWindow");

            if (f.Row("BBB").SecLoaders.Count == 0)
            {
                throw new AssertFail("BBB must keep its loaders after SetOwnTimeWindow");
            }

            for (int i = 0; i < f.Row("BBB").SecLoaders.Count; i++)
            {
                SecurityTfLoader loader = f.Row("BBB").SecLoaders[i];
                AssertEqual(OW3F, loader.TimeStart, "BBB loader TimeStart synced");
                AssertEqual(OW3T, loader.TimeEnd, "BBB loader TimeEnd synced");
                AssertEqual(SecurityLoadStatus.Activate, loader.Status, "BBB loader reactivated");

                if (loader.DataPies.Count <= 0)
                {
                    throw new AssertFail("BBB loader DataPies must be rebuilt (count > 0)");
                }
            }

            // the other override row must stay untouched by a per-security edit of BBB
            for (int i = 0; i < f.Row("AAA").SecLoaders.Count; i++)
            {
                AssertEqual(OW1F, f.Row("AAA").SecLoaders[i].TimeStart, "AAA loader untouched");
            }
        }

        // A-EDIT-APPLY (persistence): after Save + reload the own window survives and the flag
        // is derived false (window differs from set window).
        private static void T4()
        {
            Fixture f = Fixture.Create("Set_T4",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            MethodInfo own = Member(typeof(SecurityToLoad), "SetOwnTimeWindow",
                new[] { typeof(DateTime), typeof(DateTime) });

            own.Invoke(f.Row("BBB"), new object[] { OW3F, OW3T });
            f.Set.Save();

            Fixture reloaded = f.Reload();

            AssertWindowOnly(reloaded.Row("BBB"), OW3F, OW3T, "reloaded BBB keeps own window");
            AssertEqual(false, reloaded.Row("BBB").TimeWindowFollowsSet, "reloaded BBB flag false");
            AssertWindowOnly(reloaded.Row("AAA"), OW1F, OW1T, "reloaded AAA keeps own window");
        }

        // A-EDIT-FOLLOW: FollowSetTimeWindow returns the row to the set window, flag true;
        // after reload the derived flag is true and a following Accept updates the row again.
        private static void T5()
        {
            Fixture f = Fixture.Create("Set_T5",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            MethodInfo own = Member(typeof(SecurityToLoad), "SetOwnTimeWindow",
                new[] { typeof(DateTime), typeof(DateTime) });

            MethodInfo follow = Member(typeof(SecurityToLoad), "FollowSetTimeWindow",
                new[] { typeof(DateTime), typeof(DateTime) });

            own.Invoke(f.Row("BBB"), new object[] { OW3F, OW3T });
            follow.Invoke(f.Row("BBB"), new object[] { W1F, W1T });

            AssertWindow(f.Row("BBB"), W1F, W1T, "BBB after FollowSetTimeWindow");
            AssertEqual(true, f.Row("BBB").TimeWindowFollowsSet, "BBB flag true after follow");

            for (int i = 0; i < f.Row("BBB").SecLoaders.Count; i++)
            {
                AssertEqual(W1F, f.Row("BBB").SecLoaders[i].TimeStart, "BBB loader back to set window");
                AssertEqual(SecurityLoadStatus.Activate, f.Row("BBB").SecLoaders[i].Status, "BBB loader reactivated");
            }

            f.Set.Save();
            Fixture reloaded = f.Reload();
            AssertEqual(true, reloaded.Row("BBB").TimeWindowFollowsSet, "reloaded BBB flag true after follow");

            // a regular Accept now must update the row window (following semantics restored)
            reloaded.Set.BaseSettings.TimeStart = W2F;
            reloaded.Set.BaseSettings.TimeEnd = W2T;
            reloaded.Row("BBB").CopySettingsFromParam(reloaded.Set.BaseSettings);
            AssertWindow(reloaded.Row("BBB"), W2F, W2T, "BBB updated by next regular Accept");
        }

        // A-REG-APPLY (characterization, PASS at base and at fix): regular Accept keeps
        // override rows and updates following rows (BUG-0904 semantics, OsDataSetUi.SaveSettings loop).
        private static void T6()
        {
            Fixture f = Fixture.Create("Set_T6",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T),
                Fixture.RowSpec("CCC", W1F, W1T));

            f.Set.BaseSettings.TimeStart = W2F;
            f.Set.BaseSettings.TimeEnd = W2T;

            for (int i = 0; i < f.Set.SecuritiesLoad.Count; i++)
            {
                f.Set.SecuritiesLoad[i].CopySettingsFromParam(f.Set.BaseSettings);
            }

            AssertWindowOnly(f.Row("AAA"), OW1F, OW1T, "AAA override survived Accept");
            AssertEqual(false, f.Row("AAA").TimeWindowFollowsSet, "AAA flag still false");
            AssertEqual(OW1F, f.Row("AAA").SecLoaders[0].TimeStart, "AAA loader window untouched by Accept");

            AssertWindow(f.Row("BBB"), W2F, W2T, "BBB following updated by Accept");
            AssertWindow(f.Row("CCC"), W2F, W2T, "CCC following updated by Accept");
            AssertEqual(SecurityLoadStatus.Activate, f.Row("BBB").SecLoaders[0].Status, "BBB loader reactivated by Accept");
        }

        // A-REG-PATHS (characterization): Updater cycle (OsDataSet.cs:840/877),
        // OsDataMaster.UpdateSetSettings (:389-402) and Benchmark (:223) all route through
        // CopySettingsFromParam; the mass paths spare overrides and new records start following.
        private static void T7()
        {
            Fixture f = Fixture.Create("Set_T7",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            // round A: Updater start-branch body (OsDataSet.cs:838-844)
            f.Set.BaseSettings.TimeStart = W2F;
            f.Set.BaseSettings.TimeEnd = W2T;

            for (int i = 0; i < f.Set.SecuritiesLoad.Count; i++)
            {
                f.Set.SecuritiesLoad[i].CopySettingsFromParam(f.Set.BaseSettings);
            }

            f.Set.Save();
            Fixture roundA = f.Reload();
            AssertWindow(roundA.Row("BBB"), W2F, W2T, "Updater round: following updated");
            AssertWindowOnly(roundA.Row("AAA"), OW1F, OW1T, "Updater round: override spared");

            // round B: OsDataMaster.UpdateSetSettings body (:389-402): updateAction + per-row copy + Save
            roundA.Set.BaseSettings.TimeStart = W3F;
            roundA.Set.BaseSettings.TimeEnd = W3T;

            for (int i = 0; i < roundA.Set.SecuritiesLoad.Count; i++)
            {
                roundA.Set.SecuritiesLoad[i].CopySettingsFromParam(roundA.Set.BaseSettings);
            }

            roundA.Set.Save();
            Fixture roundB = f.Reload();
            AssertWindow(roundB.Row("BBB"), W3F, W3T, "UpdateSetSettings round: following updated");
            AssertWindowOnly(roundB.Row("AAA"), OW1F, OW1T, "UpdateSetSettings round: override spared");

            // round C: Benchmark (:223): fresh record gets the benchmark param window, following by default
            SettingsToLoadSecurity benchParam = new SettingsToLoadSecurity();
            benchParam.TimeStart = OW2F;
            benchParam.TimeEnd = OW2T;

            SecurityToLoad benchRecord = new SecurityToLoad();
            benchRecord.SetName = f.Name;
            benchRecord.SecName = "BENCH";
            benchRecord.SecId = "BENCH";
            benchRecord.CopySettingsFromParam(benchParam);

            AssertEqual(true, benchRecord.TimeWindowFollowsSet, "Benchmark record starts following");
            AssertWindow(benchRecord, OW2F, OW2T, "Benchmark record takes param window");
        }

        // A-COMPAT-RELOAD (characterization): a set file as saved before the feature loads
        // unchanged; flags derive from window equality (BUG-0904 derivation preserved).
        private static void T8()
        {
            Fixture f = Fixture.Create("Set_T8",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            AssertWindowOnly(f.Row("AAA"), OW1F, OW1T, "pre-feature override row loaded intact");
            AssertEqual(false, f.Row("AAA").TimeWindowFollowsSet, "override derives flag false");
            AssertEqual(true, f.Row("BBB").TimeWindowFollowsSet, "equal-window row derives flag true");

            f.Set.Save();
            Fixture reloaded = f.Reload();
            AssertWindowOnly(reloaded.Row("AAA"), OW1F, OW1T, "override survives save roundtrip");
            AssertEqual(false, reloaded.Row("AAA").TimeWindowFollowsSet, "flag false survives roundtrip");
            AssertEqual(true, reloaded.Row("BBB").TimeWindowFollowsSet, "following survives roundtrip");
        }

        // A-REG-NEWSEC (characterization): securities added via AddSecurities after a mass apply
        // start with the set window and flag true; a neighbour's override is not inherited.
        private static void T9()
        {
            Fixture f = Fixture.Create("Set_T9",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            List<Security> incoming = new List<Security>
            {
                new Security { Name = "GAZP", NameId = "GAZP", NameClass = "SPXCF", Exchange = "FPS", PriceStep = 0.01m, VolumeStep = 1m }
            };

            int added = f.Set.AddSecurities(incoming);

            AssertEqual(1, added, "AddSecurities added one row");

            SecurityToLoad fresh = f.Row("GAZP");

            AssertWindow(fresh, W1F, W1T, "new security starts with the set window (not neighbour override)");
            AssertEqual(true, fresh.TimeWindowFollowsSet, "new security starts following");
            AssertEqual(W1F, fresh.SecLoaders[0].TimeStart, "new security loaders use set window");

            AssertWindowOnly(f.Row("AAA"), OW1F, OW1T, "existing override untouched by add");
        }

        // Side-effect guard: plain Save must not perturb windows or derived flags.
        private static void T10()
        {
            Fixture f = Fixture.Create("Set_T10",
                Fixture.RowSpec("AAA", OW1F, OW1T),
                Fixture.RowSpec("BBB", W1F, W1T));

            f.Set.Save();
            Fixture reloaded = f.Reload();

            AssertWindowOnly(reloaded.Row("AAA"), OW1F, OW1T, "AAA window kept by plain Save");
            AssertEqual(false, reloaded.Row("AAA").TimeWindowFollowsSet, "AAA flag kept by plain Save");
            AssertWindow(reloaded.Row("BBB"), W1F, W1T, "BBB window kept by plain Save");
            AssertEqual(true, reloaded.Row("BBB").TimeWindowFollowsSet, "BBB flag kept by plain Save");
        }

        #endregion

        #region Harness

        private sealed class AssertFail : Exception
        {
            public AssertFail(string message) : base(message) { }
        }

        private sealed class AbsentMember : Exception
        {
            public AbsentMember(string message) : base(message) { }
        }

        private static void Test(string id, Action body)
        {
            _total++;

            try
            {
                body();
                Console.WriteLine("RESULT: " + id + " PASS");
            }
            catch (AbsentMember error)
            {
                _failed++;
                Console.WriteLine("RESULT: " + id + " FAIL MEMBER_ABSENT " + error.Message);
            }
            catch (AssertFail error)
            {
                _failed++;
                Console.WriteLine("RESULT: " + id + " FAIL " + error.Message);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                _failed++;
                Console.WriteLine("RESULT: " + id + " FAIL INVOKED_THREW " + error.InnerException.Message);
            }
            catch (Exception error)
            {
                _failed++;
                Console.WriteLine("RESULT: " + id + " FAIL HARNESS_ERROR " + error);
            }
        }

        private static MethodInfo Member(Type type, string name, Type[] signature)
        {
            MethodInfo found = type.GetMethod(name,
                BindingFlags.Public | BindingFlags.Instance, null, signature, null);

            if (found == null)
            {
                throw new AbsentMember(type.Name + "." + name + " is not present on the OsEngine under test");
            }

            return found;
        }

        private static void AssertEqual<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new AssertFail(what + ": expected [" + expected + "], actual [" + actual + "]");
            }
        }

        private static void AssertWindow(SecurityToLoad row, DateTime from, DateTime to, string what)
        {
            AssertWindowOnly(row, from, to, what);
            AssertEqual(true, row.TimeWindowFollowsSet, what + ": flag TimeWindowFollowsSet true");
        }

        private static void AssertWindowOnly(SecurityToLoad row, DateTime from, DateTime to, string what)
        {
            AssertWindowOf(row.SettingsToLoadSecurities, from, to, what);
        }

        private static void AssertWindowOf(SettingsToLoadSecurity settings, DateTime from, DateTime to, string what)
        {
            AssertEqual(from, settings.TimeStart, what + ": TimeStart");
            AssertEqual(to, settings.TimeEnd, what + ": TimeEnd");
        }

        /// <summary>
        /// On-disk set fixture: Settings.txt written with the current format, then loaded
        /// via the real OsDataSet pipeline so that BUG-0904 flag derivation applies.
        /// </summary>
        private sealed class Fixture
        {
            public static (string Name, DateTime From, DateTime To) RowSpec(string name, DateTime from, DateTime to)
            {
                return (name, from, to);
            }

            public OsDataSet Set;
            public string Name;

            public string SettingsPath { get { return "Data\\" + Name + "\\Settings.txt"; } }

            public static Fixture Create(string setName, params (string Name, DateTime From, DateTime To)[] rows)
            {
                Directory.CreateDirectory("Data\\" + setName);

                List<string> lines = new List<string>();

                SettingsToLoadSecurity baseSettings = new SettingsToLoadSecurity();
                baseSettings.TimeStart = W1F;
                baseSettings.TimeEnd = W1T;
                lines.Add(baseSettings.GetSaveStr());

                for (int i = 0; i < rows.Length; i++)
                {
                    lines.Add(MakeRow(setName, rows[i].Name, rows[i].From, rows[i].To).GetSaveStr());
                }

                File.WriteAllLines("Data\\" + setName + "\\Settings.txt", lines);

                Fixture fixture = new Fixture { Name = setName };
                fixture.Set = LoadSet(setName);
                return fixture;
            }

            public Fixture Reload()
            {
                Set = LoadSet(Name);
                return this;
            }

            public SecurityToLoad Row(string secName)
            {
                return Set.SecuritiesLoad.Find(delegate (SecurityToLoad row) { return row.SecName == secName; });
            }

            private static OsDataSet LoadSet(string setName)
            {
                OsDataSet set = new OsDataSet(setName);
                // Capture engine log messages: they are data, and this keeps SendNewLogMessage
                // from routing into ServerMaster static logging without a running terminal.
                set.NewLogMessageEvent += delegate (string message, OsEngine.Logging.LogMessageType type) { };
                return set;
            }

            private static SecurityToLoad MakeRow(string setName, string secName, DateTime from, DateTime to)
            {
                SecurityToLoad row = new SecurityToLoad();
                row.SetName = setName;
                row.SecName = secName;
                row.SecId = secName;
                row.SecClass = "SPXCF";
                row.SecExchange = "FPS";
                row.PriceStep = 0.01m;
                row.VolumeStep = 1m;
                row.SettingsToLoadSecurities.TimeStart = from;
                row.SettingsToLoadSecurities.TimeEnd = to;
                return row;
            }
        }

        #endregion
    }
}
