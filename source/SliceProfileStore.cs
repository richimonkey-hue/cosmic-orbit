using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace PrintDesk
{
    internal sealed class SliceProfileStore
    {
        public sealed class Profile
        {
            public SliceOptions Options { get; set; }
            public bool BedOnly { get; set; }
            public int InactiveBrimWidth { get; set; }
            public int InactiveSupportAngle { get; set; }
            public Profile() { InactiveBrimWidth = 5; InactiveSupportAngle = 30; }
            public int SavedSlices { get; set; }
            public int FinishedUsbPrints { get; set; }
        }

        public sealed class State
        {
            public string Material { get; set; }
            public Dictionary<string, int> Presets { get; set; }
            public Dictionary<string, Profile> Profiles { get; set; }
            public State()
            {
                Material = "PLA";
                Presets = new Dictionary<string, int>();
                Profiles = new Dictionary<string, Profile>();
            }
        }

        private readonly string path;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private State state = new State();
        private string lastSaved;

        internal SliceProfileStore(string path)
        {
            this.path = path;
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024) return;
                string text = File.ReadAllText(path);
                State loaded = json.Deserialize<State>(text);
                if (loaded == null || loaded.Profiles == null || loaded.Presets == null) return;
                state = loaded;
                lastSaved = text;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                    e is InvalidOperationException || e is FormatException || e is OverflowException)) throw;
            }
        }

        internal static bool KnownMaterial(string material)
        {
            return material == "PLA" || material == "PETG" || material == "TPU";
        }

        internal string Material { get { return KnownMaterial(state.Material) ? state.Material : "PLA"; } }
        internal int Preset(string material)
        {
            int value;
            return KnownMaterial(material) && state.Presets.TryGetValue(material, out value) &&
                value >= 0 && value < QualityPreset.All.Length ? value : 0;
        }
        internal static string Key(string material, int preset)
        {
            return material + "/" + preset.ToString(CultureInfo.InvariantCulture);
        }
        internal Profile Get(string material, int preset)
        {
            Profile result;
            return state.Profiles.TryGetValue(Key(material, preset), out result) && result != null ? result : null;
        }
        private Profile Ensure(string key)
        {
            Profile found;
            if (!state.Profiles.TryGetValue(key, out found) || found == null)
                state.Profiles[key] = found = new Profile();
            return found;
        }
        internal bool Select(string material, int preset)
        {
            state.Material = material;
            state.Presets[material] = preset;
            return Save();
        }
        internal bool Update(string material, int preset, SliceOptions options, bool bedOnly, int brimDraft = 5, int supportDraft = 30)
        {
            Profile p = Ensure(Key(material, preset));
            p.Options = options.Snapshot();
            p.BedOnly = bedOnly;
            p.InactiveBrimWidth = brimDraft;
            p.InactiveSupportAngle = supportDraft;
            return Save();
        }
        internal bool Reset(string material, int preset)
        {
            Profile p = Get(material, preset);
            if (p != null) { p.Options = null; p.BedOnly = false; }
            return Save();
        }
        internal bool Count(string key, bool finishedUsb)
        {
            Profile p = Ensure(key);
            if (finishedUsb)
            {
                if (p.FinishedUsbPrints < Int32.MaxValue) p.FinishedUsbPrints = Math.Max(0, p.FinishedUsbPrints) + 1;
            }
            else if (p.SavedSlices < Int32.MaxValue) p.SavedSlices = Math.Max(0, p.SavedSlices) + 1;
            return Save();
        }
        internal string Usage()
        {
            var entries = from material in new[] { "PLA", "PETG", "TPU" }
                          from preset in Enumerable.Range(0, QualityPreset.All.Length)
                          let p = Get(material, preset)
                          where p != null && p.SavedSlices > 0
                          orderby p.SavedSlices descending, p.FinishedUsbPrints descending
                          select String.Format(CultureInfo.CurrentCulture, "{0} / {1}: {2} slices saved, {3} USB prints completed",
                              material, QualityPreset.All[preset].Label.Split('·')[0].Trim(),
                              p.SavedSlices, Math.Max(0, p.FinishedUsbPrints));
            string[] top = entries.Take(3).ToArray();
            return top.Length > 0 ? "Most sliced presets\n" + String.Join("\n", top) : "Preset usage appears after your first saved slice.";
        }
        private bool Save()
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string contents = json.Serialize(state);
                if (contents == lastSaved) return true;
                File.WriteAllText(temp, contents);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                lastSaved = contents;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static class FilamentEco
    {
        internal static SliceOptions Apply(SliceOptions regular)
        {
            if (regular.Material != "PLA" && regular.Material != "PETG")
                throw new ArgumentException("Eco is available for decorative PLA and PETG jobs only.");
            SliceOptions eco = regular.Snapshot();
            eco.Infill = Math.Min(regular.Infill, 8);
            return eco;
        }
    }
}
