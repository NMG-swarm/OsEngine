/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.Collections.Generic;
using System.IO;
using OsEngine.Logging;
using OsEngine.Market;
using OsEngine.OsData;

namespace Bug0904Stands
{
    // Fixtures are produced by the real OsEngine writers running in this process:
    // OsDataSet.Save writes every Settings.txt line through SecurityToLoad.GetSaveStr.
    // The per-security window differs from the set window only via direct field assignment before Save,
    // which reproduces the on-disk byte state of the only baseline-reachable path, a manual Settings.txt edit.

    public static class Fixture
    {
        public static readonly DateTime SetStart = new DateTime(2019, 6, 1);
        public static readonly DateTime SetEnd = new DateTime(2019, 6, 30);
        public static readonly DateTime IndStart = new DateTime(2020, 1, 1);
        public static readonly DateTime IndEnd = new DateTime(2020, 1, 31);
        public static readonly DateTime NewStart = new DateTime(2021, 3, 1);
        public static readonly DateTime NewEnd = new DateTime(2021, 3, 15);
        public static readonly DateTime LegacySetStart = new DateTime(2020, 1, 1);
        public static readonly DateTime LegacySetEnd = new DateTime(2020, 5, 5);

        // The modern blob round-trips dates through InvariantCulture, see SettingsToLoadSecurity.GetSaveStr.
        public const string IndEndInvariant = "01/31/2020";
        public const string NewEndInvariant = "03/15/2021";

        public static readonly string[] SecNames = { "BRG0", "BRG1", "SBER" };

        public static readonly List<string> EngineErrors = new List<string>();

        public static string SettingsPath(string setName)
        {
            return Path.Combine("Data", setName, "Settings.txt");
        }

        public static void PrepareWorkDir(string caseName)
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "work", caseName);

            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }

            Directory.CreateDirectory(dir);
            Directory.SetCurrentDirectory(dir);
            EngineErrors.Clear();
        }

        public static OsDataSet CreateAndSaveSet(string setName, bool firstRowIndividual)
        {
            OsDataSet set = new OsDataSet(setName);
            Hook(set);

            set.BaseSettings.Regime = DataSetState.Off;
            set.BaseSettings.TimeStart = SetStart;
            set.BaseSettings.TimeEnd = SetEnd;
            set.BaseSettings.Source = ServerType.None;
            set.BaseSettings.MarketDepthDepth = 5;

            set.SecuritiesLoad = new List<SecurityToLoad>();

            for (int i = 0; i < SecNames.Length; i++)
            {
                SecurityToLoad record = new SecurityToLoad();
                record.SetName = setName;
                record.SecName = SecNames[i];
                record.SecId = SecNames[i] + "_T";
                record.SecClass = "SPF";
                record.SecExchange = "MOEX";
                record.PriceStep = 1m;
                record.VolumeStep = 1m;
                record.CopySettingsFromParam(set.BaseSettings);
                set.SecuritiesLoad.Add(record);
            }

            if (firstRowIndividual)
            {
                // Manual-edit state: file row window B while the set keeps window A.
                set.SecuritiesLoad[0].SettingsToLoadSecurities.TimeStart = IndStart;
                set.SecuritiesLoad[0].SettingsToLoadSecurities.TimeEnd = IndEnd;
            }

            set.Save();

            return set;
        }

        public static OsDataSet LoadSet(string setName)
        {
            OsDataSet set = new OsDataSet(setName);
            Hook(set);

            return set;
        }

        public static OsDataSet LoadFromFile(string path, string setName)
        {
            OsDataSet set = new OsDataSet("Set_" + setName + "_tmp");
            Hook(set);
            set.LoadSecurityFromFile(path, setName);

            return set;
        }

        public static void Hook(OsDataSet set)
        {
            set.NewLogMessageEvent += OnLog;
        }

        static void OnLog(string message, LogMessageType type)
        {
            if (type == LogMessageType.Error)
            {
                EngineErrors.Add(message);
            }
        }

        public static void ApplyWindowToBase(OsDataSet set, string sourceName)
        {
            set.BaseSettings.TimeStart = NewStart;
            set.BaseSettings.TimeEnd = NewEnd;
            set.BaseSettings.Tf15MinuteIsOn = true;
            set.BaseSettings.SourceName = sourceName;
        }

        public static void CopyToAll(OsDataSet set)
        {
            for (int i = 0; i < set.SecuritiesLoad.Count; i++)
            {
                set.SecuritiesLoad[i].CopySettingsFromParam(set.BaseSettings);
            }
        }

        public static string[] ReadFileLines(string setName)
        {
            return File.ReadAllLines(SettingsPath(setName));
        }

        public static string WindowText(SecurityToLoad record)
        {
            return WindowText(record.SettingsToLoadSecurities);
        }

        public static string WindowText(SettingsToLoadSecurity settings)
        {
            return settings.TimeStart.ToString("yyyy-MM-dd")
                + ".." + settings.TimeEnd.ToString("yyyy-MM-dd");
        }
    }
}
