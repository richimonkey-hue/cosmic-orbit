using System;
using System.IO;

namespace PrintDesk
{
    internal static class SliceProfileTests
    {
        private static void Assert(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }

        public static int Main()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ender-profile-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "slice-profiles.json");
            try
            {
                var store = new SliceProfileStore(path);
                Assert(store.Material == "PLA" && store.Preset("PLA") == 0, "Safe first start");
                var pla = QualityPreset.All[1].Settings("PLA");
                pla.Nozzle = 211; pla.Infill = 19; pla.WallCount = 4; pla.Supports = true;
                Assert(store.Select("PLA", 1) && store.Update("PLA", 1, pla, true), "Save PLA/Fine");
                var petg = QualityPreset.All[0].Settings("PETG");
                petg.Nozzle = 238; petg.Bed = 80;
                Assert(store.Select("PETG", 0) && store.Update("PETG", 0, petg, false), "Save PETG/Standard");
                Assert(store.Count("PLA/1", false) && store.Count("PLA/1", true), "Save independent counters");
                store = new SliceProfileStore(path);
                Assert(store.Material == "PETG" && store.Preset("PLA") == 1 && store.Preset("PETG") == 0, "Restore last selected preset independently");
                Assert(store.Get("PLA", 0) == null && store.Get("PETG", 1) == null, "No bleed to other presets");
                Assert(store.Get("PLA", 1).Options.Nozzle == 211 && store.Get("PLA", 1).BedOnly, "Restore PLA settings and supports");
                Assert(store.Get("PETG", 0).Options.Nozzle == 238 && store.Get("PETG", 0).Options.Bed == 80, "Restore PETG heat separately");
                var eco = FilamentEco.Apply(pla);
                Assert(eco.Infill == 8 && pla.Infill == 19 && eco.Nozzle == 211 && eco.WallCount == 4 && eco.Supports,
                    "Eco lowers infill only and does not mutate the remembered settings");
                pla.Infill = 2;
                Assert(FilamentEco.Apply(pla).Infill == 2, "Eco never increases infill");
                try { FilamentEco.Apply(QualityPreset.All[0].Settings("TPU")); throw new InvalidOperationException("Eco was available for TPU"); }
                catch (ArgumentException) { }
                Assert(store.Reset("PLA", 1), "Reset only selected profile");
                store = new SliceProfileStore(path);
                Assert(store.Get("PLA", 1).Options == null && store.Get("PLA", 1).FinishedUsbPrints == 1 &&
                    store.Get("PETG", 0).Options.Nozzle == 238, "Reset preserves history and other profiles");
                File.WriteAllText(path, "{broken JSON");
                store = new SliceProfileStore(path);
                Assert(store.Material == "PLA" && store.Preset("PLA") == 0, "Invalid file falls back to defaults");
                Console.WriteLine("Slice-profile persistence, reset, usage and Eco checks passed.");
                return 0;
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
