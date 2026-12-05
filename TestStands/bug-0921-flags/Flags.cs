// bug-0913 (BUG-0921) compile-RED carrier: references the runtime tail-gate fields on DataPie.
// On RED base 3a0090d75 every DataPie.LastTailProbeDate / LastTailWarningDate / TailGiveUpWarned / LastProbeNullAt
// use below is a CS1061 'type does not contain member' error - the member-absence RED form for the
// A13 cooldown wording, A14/A15 null-probe policy (review-20261205-005 R2) and Foreman decision K.
// On the fixed build this file compiles and the Main checks below verify member shape only:
// defaults, single physical declaration semantics and non-persistence (Settings_ file stays one int line).
// Local corpus, never goes to PR.
using System;
using System.Globalization;
using System.IO;
using OsEngine.OsData;

namespace Bug0921FieldsFlags
{
    internal static class Flags
    {
        private static int Main()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "b0921-flags-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                int fails = 0;

                DataPie pie = new DataPie(dir);

                pie.LastTailProbeDate = new DateTime(2020, 1, 5);
                pie.LastTailWarningDate = new DateTime(2020, 1, 5);
                pie.LastProbeNullAt = new DateTime(2020, 1, 5, 12, 0, 0);
                pie.TailGiveUpWarned = true;
                Check(ref fails, "write-read LastTailProbeDate", pie.LastTailProbeDate == new DateTime(2020, 1, 5));
                Check(ref fails, "write-read LastTailWarningDate", pie.LastTailWarningDate == new DateTime(2020, 1, 5));
                Check(ref fails, "write-read LastProbeNullAt", pie.LastProbeNullAt == new DateTime(2020, 1, 5, 12, 0, 0));
                Check(ref fails, "write-read TailGiveUpWarned", pie.TailGiveUpWarned);

                DataPie fresh = new DataPie(dir);
                Check(ref fails, "default LastTailProbeDate MinValue", fresh.LastTailProbeDate == DateTime.MinValue);
                Check(ref fails, "default LastTailWarningDate MinValue", fresh.LastTailWarningDate == DateTime.MinValue);
                Check(ref fails, "default LastProbeNullAt MinValue", fresh.LastProbeNullAt == DateTime.MinValue);
                Check(ref fails, "default TailGiveUpWarned false", fresh.TailGiveUpWarned == false);

                // The fields are runtime-only: the persisted pie settings file keeps its one-int format.
                fresh.CountTriesToLoadSet = 2;
                string settingsPath = dir + "\\Settings_" + fresh.TempFileName;
                string persisted = File.Exists(settingsPath) ? File.ReadAllText(settingsPath).Trim() : "<missing>";
                Check(ref fails, "settings file stays single int line", persisted == "2");
                DataPie reload = new DataPie(dir);
                reload.LoadPieSettings();
                Check(ref fails, "reload keeps tries roundtrip", reload.CountTriesToLoadSet == 2);
                Check(ref fails, "reload does not resurrect fields",
                    reload.LastTailProbeDate == DateTime.MinValue && reload.LastProbeNullAt == DateTime.MinValue);

                Console.WriteLine(fails == 0 ? "FLAG_SHAPE_OK=1" : "FLAG_SHAPE_OK=0");
                Console.WriteLine("FLAG_FAILS=" + fails);
                return fails == 0 ? 0 : 1;
            }
            catch (Exception error)
            {
                Console.WriteLine("HARNESS_ERROR " + error);
                return 3;
            }
        }

        private static void Check(ref int fails, string name, bool ok)
        {
            Console.WriteLine(name + "=" + (ok ? "ok" : "FAIL"));
            if (!ok)
            {
                fails++;
            }
        }
    }
}
