/*
 * Your rights to use code governed by this license https://github.com/AlexWan/OsEngine/blob/master/LICENSE
 * Ваши права на использование кода регулируются данной лицензией http://o-s-a.net/doc/license_simple_engine.pdf
*/

using System;
using System.IO;

namespace Bug0904Stands
{
    // Verbatim writer reproduction from OsEngine commit 1f7203f8c0c2c7a386374917bd3f79c4948692fd
    // ("ОсДата обновлена до второй версии."), SettingsToLoad.GetSaveStr and SettingsToLoadSecurity.GetSaveStr.
    // It emits the 7-field line format that SecurityToLoad.Load :1041 detects via saveArray[6].Contains("False").
    // Dates are concatenated with the plain ToString() exactly like the old code, so culture behaviour is identical.
    // Do not "modernize": the legacy fixture must byte-match what that old build wrote.

    public sealed class LegacyBlob
    {
        public LegacyBlob()
        {
            Regime = "Off";
            Tf5MinuteIsOn = true;
            Tf30MinuteIsOn = true;
            Source = "None";
            TimeStart = new DateTime(2020, 1, 1);
            TimeEnd = new DateTime(2020, 5, 5);
            MarketDepthDepth = 5;
            NeadToUpdate = false;
            NeadToLoadDataInServers = false;
        }

        public string Regime;
        public bool Tf1SecondIsOn;
        public bool Tf2SecondIsOn;
        public bool Tf5SecondIsOn;
        public bool Tf10SecondIsOn;
        public bool Tf15SecondIsOn;
        public bool Tf20SecondIsOn;
        public bool Tf30SecondIsOn;
        public bool Tf1MinuteIsOn;
        public bool Tf2MinuteIsOn;
        public bool Tf5MinuteIsOn;
        public bool Tf10MinuteIsOn;
        public bool Tf15MinuteIsOn;
        public bool Tf30MinuteIsOn;
        public bool Tf1HourIsOn;
        public bool Tf2HourIsOn;
        public bool Tf4HourIsOn;
        public bool TfTickIsOn;
        public bool TfMarketDepthIsOn;
        public string Source;
        public DateTime TimeStart;
        public DateTime TimeEnd;
        public int MarketDepthDepth;
        public bool NeadToUpdate;
        public bool NeadToLoadDataInServers;

        public string GetSaveStr()
        {
            string result = "";

            result += Regime + "%";

            result += Tf1SecondIsOn + "%";
            result += Tf2SecondIsOn + "%";
            result += Tf5SecondIsOn + "%";
            result += Tf10SecondIsOn + "%";
            result += Tf15SecondIsOn + "%";
            result += Tf20SecondIsOn + "%";
            result += Tf30SecondIsOn + "%";

            result += Tf1MinuteIsOn + "%";
            result += Tf2MinuteIsOn + "%";
            result += Tf5MinuteIsOn + "%";
            result += Tf10MinuteIsOn + "%";
            result += Tf15MinuteIsOn + "%";
            result += Tf30MinuteIsOn + "%";
            result += Tf1HourIsOn + "%";
            result += Tf2HourIsOn + "%";
            result += Tf4HourIsOn + "%";
            result += TfTickIsOn + "%";
            result += TfMarketDepthIsOn + "%";

            result += Source + "%";
            result += TimeStart + "%";
            result += TimeEnd + "%";
            result += MarketDepthDepth + "%";
            result += NeadToUpdate + "%";
            result += NeadToLoadDataInServers + "%";

            return result;
        }
    }

    public sealed class LegacySecurityLine
    {
        public string SecName = "";
        public string SecId = "";
        public string SecClass = "";
        public bool IsCollapsed = false;
        public string SecExchange = "";
        public string SetName = "";
        public LegacyBlob SettingsToLoadSecurities = new LegacyBlob();

        public string GetSaveStr()
        {
            string result = SecName + "~";
            result += SecId + "~";
            result += SecClass + "~";
            result += IsCollapsed + "~";
            result += SecExchange + "~";
            result += SetName + "~";
            result += SettingsToLoadSecurities.GetSaveStr();

            return result;
        }
    }

    public static class LegacySettingsFile
    {
        public static void Write(string path, LegacyBlob baseBlob, params LegacySecurityLine[] securities)
        {
            using (StreamWriter writer = new StreamWriter(path, false))
            {
                writer.WriteLine(baseBlob.GetSaveStr());

                for (int i = 0; i < securities.Length; i++)
                {
                    writer.WriteLine(securities[i].GetSaveStr());
                }
            }
        }
    }
}
