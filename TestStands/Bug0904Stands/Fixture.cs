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

        // G1 asymmetric windows against base window C = NewStart..NewEnd.
        public static readonly DateTime G1S1End = new DateTime(2021, 3, 20);
        public static readonly DateTime G1S2Start = new DateTime(2021, 2, 1);
        public static readonly DateTime G1S3Start = new DateTime(2020, 11, 5);
        public static readonly DateTime G1S3End = new DateTime(2020, 12, 5);
        public const string G1S1EndInvariant = "03/20/2021";
        public const string G1S2StartInvariant = "02/01/2021";
        public const string G1S3EndInvariant = "12/05/2020";

        // G1M mirrors the asymmetry of S1/S2 with fresh values: M1 Start differs, M2 End differs.
        public static readonly DateTime G1M1Start = new DateTime(2021, 3, 10);
        public static readonly DateTime G1M2End = new DateTime(2021, 2, 15);
        public const string G1M1StartInvariant = "03/10/2021";
        public const string G1M2EndInvariant = "02/15/2021";

        // G1F freeze mode: every row is individual, so a base move must change no row window at all.
        public static readonly DateTime G1F1Start = new DateTime(2020, 6, 1);
        public static readonly DateTime G1F1End = new DateTime(2020, 6, 30);
        public static readonly DateTime G1F2Start = new DateTime(2019, 11, 11);
        public static readonly DateTime G1F2End = new DateTime(2019, 11, 12);
        public const string G1F1EndInvariant = "06/30/2020";

        // G3 base windows for the apply cycles C -> D -> E.
        public static readonly DateTime G3DStart = new DateTime(2022, 6, 1);
        public static readonly DateTime G3DEnd = new DateTime(2022, 6, 14);
        public static readonly DateTime G3EStart = new DateTime(2023, 1, 2);
        public static readonly DateTime G3EEnd = new DateTime(2023, 7, 4);
        public const string G3DEndInvariant = "06/14/2022";
        public const string G3EEndInvariant = "07/04/2023";

        // G2 legacy pair: the row window differs from the set window by year, so any parse branch keeps it individual.
        public static readonly DateTime G2ASetStart = new DateTime(2019, 6, 1);
        public static readonly DateTime G2ASetEnd = new DateTime(2019, 6, 30);
        public static readonly DateTime G2ARowStart = new DateTime(2020, 1, 1);
        public static readonly DateTime G2ARowEnd = new DateTime(2020, 1, 31);

        // G2 FC-1 asymmetric dates: the legacy writer emits dotted dates, the day 31 of both End values
        // rejects the invariant try and forces the culture catch, making the observed parse a stable fact.
        public static readonly DateTime G2BSetStart = new DateTime(2020, 5, 1);
        public static readonly DateTime G2BSetEnd = new DateTime(2020, 5, 31);
        public static readonly DateTime G2BRowStart = new DateTime(2020, 1, 5);
        public static readonly DateTime G2BRowEnd = new DateTime(2020, 1, 31);

        // Actual parse outcome of the FC-1 dotted dates on this host, pinned by probe: day 31 rejects the
        // invariant try for both dates of a blob, the culture catch re-reads them, ru-RU yields dd.MM correctly.
        public static readonly DateTime Fc1SetStartActual = new DateTime(2020, 5, 1);
        public static readonly DateTime Fc1SetEndActual = new DateTime(2020, 5, 31);
        public static readonly DateTime Fc1RowStartActual = new DateTime(2020, 1, 5);
        public static readonly DateTime Fc1RowEndActual = new DateTime(2020, 1, 31);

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

        // Set with per-row windows assigned as direct fields before Save, the manual-edit byte state.
        public static OsDataSet CreateSetRows(string setName, string[] secNames, DateTime[] starts, DateTime[] ends)
        {
            OsDataSet set = new OsDataSet(setName);
            Hook(set);

            set.BaseSettings.Regime = DataSetState.Off;
            set.BaseSettings.TimeStart = NewStart;
            set.BaseSettings.TimeEnd = NewEnd;
            set.BaseSettings.Source = ServerType.None;
            set.BaseSettings.MarketDepthDepth = 5;

            set.SecuritiesLoad = new List<SecurityToLoad>();

            for (int i = 0; i < secNames.Length; i++)
            {
                SecurityToLoad record = new SecurityToLoad();
                record.SetName = setName;
                record.SecName = secNames[i];
                record.SecId = secNames[i] + "_T";
                record.SecClass = "SPF";
                record.SecExchange = "MOEX";
                record.PriceStep = 1m;
                record.VolumeStep = 1m;
                record.CopySettingsFromParam(set.BaseSettings);
                record.SettingsToLoadSecurities.TimeStart = starts[i];
                record.SettingsToLoadSecurities.TimeEnd = ends[i];
                set.SecuritiesLoad.Add(record);
            }

            set.Save();

            return set;
        }

        // Settings.txt written by the reproduced 1f7203f8 writer: one base line and one security row.
        public static void BuildLegacySet(string setName, DateTime setStart, DateTime setEnd,
            string rowName, DateTime rowStart, DateTime rowEnd)
        {
            Directory.CreateDirectory(Path.Combine("Data", setName));

            LegacyBlob baseBlob = new LegacyBlob();
            baseBlob.TimeStart = setStart;
            baseBlob.TimeEnd = setEnd;

            LegacySecurityLine row = new LegacySecurityLine();
            row.SecName = rowName;
            row.SecId = rowName + "_T";
            row.SecClass = "SPF";
            row.SecExchange = "MOEX";
            row.SetName = setName;
            row.SettingsToLoadSecurities.TimeStart = rowStart;
            row.SettingsToLoadSecurities.TimeEnd = rowEnd;

            LegacySettingsFile.Write(SettingsPath(setName), baseBlob, row);
        }

        // v2-shaped row truncated after the PriceStep slot, so the parser throws on that field.
        public static void AppendGarbageRowLine(string setName)
        {
            using (StreamWriter writer = new StreamWriter(SettingsPath(setName), true))
            {
                writer.WriteLine("ZZZ~ZZZ~ZZZ~False~ZZZ~" + setName + "~garbage");
            }
        }

        public static OsDataSet ApplyBaseAndReload(string setName, DateTime start, DateTime end, string sourceName)
        {
            OsDataSet set = LoadSet(setName);
            SetBaseWindow(set, start, end, sourceName);
            CopyToAll(set);
            set.Save();

            return LoadSet(setName);
        }

        public static void CleanupData()
        {
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "Data");

            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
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
            SetBaseWindow(set, NewStart, NewEnd, sourceName);
        }

        public static void SetBaseWindow(OsDataSet set, DateTime start, DateTime end, string sourceName)
        {
            set.BaseSettings.TimeStart = start;
            set.BaseSettings.TimeEnd = end;
            set.BaseSettings.Tf15MinuteIsOn = true;
            set.BaseSettings.SourceName = sourceName;
        }

        public static void CopyToAll(OsDataSet set)
        {
            if (set.SecuritiesLoad == null)
            {
                return;
            }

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
