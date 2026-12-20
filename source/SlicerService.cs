using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PrintDesk
{
    public sealed class SliceOptions
    {
        public double LayerHeight = .2;
        public int Infill = 15;
        public bool Supports = false;
        public int Nozzle = 205;
        public int Bed = 60;
        public string Material = "PLA";
        public string InfillPattern = "zig-zag";
        public int WallCount = 3, TopLayers = 4, BottomLayers = 4;
        public int BrimWidth, SupportAngle = 30;
        public bool TreeSupports, PlateSupports;
        public int FirstLayerSpeed = 30, OuterWallSpeed = 60, InnerWallSpeed = 90, InfillSpeed = 120, TravelSpeed = 150;
        public int Acceleration = 2500, OuterWallAcceleration = 1000, InnerWallAcceleration = 2000, TravelAcceleration = 2500;

        internal SliceOptions Snapshot()
        {
            return (SliceOptions)MemberwiseClone();
        }
    }

    public sealed class SliceResult
    {
        public string GcodePath;
        public string Summary;
        public string EnginePath;
    }

    // Runs the installed Creality 7.3 slicer in its explicitly headless CLI mode.
    // No method connects to a printer, heats a nozzle, or starts a physical print.
    public sealed class SlicerService
    {
        private readonly string profiles;
        public string EnginePath { get; private set; }
        public string Availability
        {
            get
            {
                return String.IsNullOrEmpty(EnginePath)
                    ? "Creality Print 7.3 was not found. Install it to enable slicing."
                    : "Ready · Creality Print 7.3 engine · Ender-3 V3 SE 0.4 mm";
            }
        }

        private static void ValidateProcessOptions(SliceOptions options)
        {
            RequireRange(options.WallCount, 1, 10, "Wall count");
            RequireRange(options.TopLayers, 0, 20, "Solid top layers");
            RequireRange(options.BottomLayers, 0, 20, "Solid bottom layers");
            RequireRange(options.BrimWidth, 0, 20, "Brim width");
            RequireRange(options.SupportAngle, 1, 89, "Support threshold angle");
            RequireRange(options.FirstLayerSpeed, 5, 100, "First-layer speed");
            RequireRange(options.OuterWallSpeed, 5, 250, "Outside-wall speed");
            RequireRange(options.InnerWallSpeed, 5, 250, "Inside-wall speed");
            RequireRange(options.InfillSpeed, 5, 250, "Inside-fill speed");
            RequireRange(options.TravelSpeed, 5, 250, "Travel speed");
            RequireRange(options.Acceleration, 100, 2500, "Print acceleration");
            RequireRange(options.OuterWallAcceleration, 100, 2500, "Outside-wall acceleration");
            RequireRange(options.InnerWallAcceleration, 100, 2500, "Inside-wall acceleration");
            RequireRange(options.TravelAcceleration, 100, 2500, "Travel acceleration");
            if (options.InfillPattern != "zig-zag" && options.InfillPattern != "grid" && options.InfillPattern != "gyroid")
                throw new InvalidOperationException("Choose Zigzag, Grid, or Gyroid for the inside pattern.");
        }

        private static void RequireRange(int value, int min, int max, string setting)
        {
            if (value < min || value > max)
                throw new InvalidOperationException(setting + " must be between " + min + " and " + max + ".");
        }

        public SlicerService()
        {
            profiles = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Profiles");
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string candidate = Path.Combine(programFiles, "Creality", "Creality Print 7.3", "CrealityPrint.exe");
            if (File.Exists(candidate)) EnginePath = candidate;
        }

        public Task<SliceResult> SliceAsync(string stl, string output, SliceOptions options,
                                            Action<string> log, CancellationToken ct)
        {
            if (options == null) throw new ArgumentNullException("options");
            // Snapshot the UI's settings before moving work to a background thread.
            SliceOptions copy = options.Snapshot();
            return Task.Run(delegate { return Slice(stl, output, copy, log, ct); }, ct);
        }

        private SliceResult Slice(string stl, string output, SliceOptions options,
                                  Action<string> log, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (String.IsNullOrEmpty(EnginePath) || !File.Exists(EnginePath))
                throw new InvalidOperationException(Availability);
            stl = Path.GetFullPath(stl);
            output = Path.GetFullPath(output);
            if (!File.Exists(stl)) throw new FileNotFoundException("The model file was not found.", stl);
            if (!String.Equals(Path.GetExtension(stl), ".stl", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose an STL model to slice.");
            if (Double.IsNaN(options.LayerHeight) || options.LayerHeight < .08 || options.LayerHeight > .32)
                throw new InvalidOperationException("For the 0.4 mm nozzle, use a layer height from 0.08 to 0.32 mm.");
            if (options.Infill < 0 || options.Infill > 100)
                throw new InvalidOperationException("Infill must be from 0 to 100 percent.");
            if (options.Nozzle < 170 || options.Nozzle > 260 || options.Bed < 0 || options.Bed > 100)
                throw new InvalidOperationException("Use nozzle temperatures from 170–260°C and bed temperatures from 0–100°C.");
            string material = (options.Material ?? "PLA").ToUpperInvariant();
            if (material != "PLA" && material != "PETG" && material != "TPU")
                throw new InvalidOperationException("This printer profile supports PLA, PETG, and TPU presets.");
            ValidateProcessOptions(options);
            ValidateModelSize(stl);

            string parent = Path.GetDirectoryName(output);
            Directory.CreateDirectory(parent);
            string job = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "jobs", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(job);
            string temp = Path.Combine(job, "temp"); Directory.CreateDirectory(temp);
            string data = Path.Combine(job, "slicer-data"); Directory.CreateDirectory(data);
            string machineFile = Path.Combine(job, "machine.json");
            string processFile = Path.Combine(job, "process.json");
            string filamentFile = Path.Combine(job, "filament.json");
            Dictionary<string, object> machine = LoadProfile("ender3-v3-se-machine.json");
            Dictionary<string, object> process = LoadProfile("ender3-v3-se-process.json");
            Dictionary<string, object> filament = LoadProfile("ender3-v3-se-" + material.ToLowerInvariant() + ".json");

            // Conservative SE acceleration limits, rather than the inherited 5000 mm/s² maximum.
            machine["machine_max_acceleration_x"] = new string[] { "2500", "2500" };
            machine["machine_max_acceleration_y"] = new string[] { "2500", "2500" };
            machine["machine_max_acceleration_extruding"] = new string[] { "2500", "2500" };
            machine["machine_max_acceleration_travel"] = new string[] { "2500", "2500" };
            machine["machine_max_speed_x"] = new string[] { "250", "250" };
            machine["machine_max_speed_y"] = new string[] { "250", "250" };
            process["layer_height"] = options.LayerHeight.ToString("0.###", CultureInfo.InvariantCulture);
            process["initial_layer_print_height"] = Math.Max(.2, options.LayerHeight).ToString("0.###", CultureInfo.InvariantCulture);
            process["sparse_infill_density"] = options.Infill.ToString(CultureInfo.InvariantCulture) + "%";
            process["enable_support"] = options.Supports ? "1" : "0";
            process["sparse_infill_pattern"] = options.InfillPattern;
            process["wall_loops"] = options.WallCount.ToString(CultureInfo.InvariantCulture);
            process["top_shell_layers"] = options.TopLayers.ToString(CultureInfo.InvariantCulture);
            process["bottom_shell_layers"] = options.BottomLayers.ToString(CultureInfo.InvariantCulture);
            process["brim_type"] = options.BrimWidth > 0 ? "outer_only" : "no_brim";
            if (options.BrimWidth > 0)
                process["brim_width"] = options.BrimWidth.ToString(CultureInfo.InvariantCulture);
            process["support_type"] = options.TreeSupports ? "tree(auto)" : "normal(auto)";
            process["support_threshold_angle"] = options.SupportAngle.ToString(CultureInfo.InvariantCulture);
            process["support_on_build_plate_only"] = options.PlateSupports ? "1" : "0";
            ApplyMotionSettings(process, options);
            process["enable_arc_fitting"] = "0"; // Stock USB streaming gets ordinary G0/G1 moves.
            process["gcode_add_line_number"] = "0"; // The USB transport owns serial numbering.
            process["exclude_object"] = "0";
            process["filename_format"] = "plate.gcode";
            ReadFlowLimit(filament);
            filament["nozzle_temperature"] = new string[] { options.Nozzle.ToString(CultureInfo.InvariantCulture) };
            filament["nozzle_temperature_initial_layer"] = new string[] { options.Nozzle.ToString(CultureInfo.InvariantCulture) };
            foreach (string key in filament.Keys.ToArray())
                if (key.EndsWith("plate_temp", StringComparison.Ordinal) || key.EndsWith("plate_temp_initial_layer", StringComparison.Ordinal))
                    filament[key] = new string[] { options.Bed.ToString(CultureInfo.InvariantCulture) };
            SaveProfile(machineFile, machine); SaveProfile(processFile, process); SaveProfile(filamentFile, filament);
            string engineLog = Path.Combine(job, "engine.log");
            string args = "--cli --slice 0 --need-gcode-file --load-settings " + Quote(machineFile + ";" + processFile) +
                " --load-filaments " + Quote(filamentFile) + " --outputdir " + Quote(job) + " --datadir " + Quote(data) +
                " --debug 2 --logfile " + Quote(engineLog) + " " + Quote(stl);
            WriteLog(log, "Slicing " + Path.GetFileName(stl) + " · " + material + " · " + options.LayerHeight.ToString("0.##", CultureInfo.InvariantCulture) + " mm · " + options.Infill + "% infill");
            ProcessStartInfo start = new ProcessStartInfo(EnginePath, args);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            start.WorkingDirectory = Path.GetDirectoryName(EnginePath);
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            // Keep temporary files beside the portable app, so SD-card export copies only the final G-code.
            start.EnvironmentVariables["TEMP"] = temp;
            start.EnvironmentVariables["TMP"] = temp;
            StringBuilder errors = new StringBuilder();
            using (Process child = new Process())
            {
                child.StartInfo = start;
                child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (!String.IsNullOrWhiteSpace(e.Data)) WriteLog(log, e.Data); };
                child.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (!String.IsNullOrWhiteSpace(e.Data)) { lock (errors) { if (errors.Length < 16000) errors.AppendLine(e.Data); } WriteLog(log, e.Data); }
                };
                if (!child.Start()) throw new InvalidOperationException("The slicing engine could not be started.");
                using (ct.Register(delegate { try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }))
                {
                    child.BeginOutputReadLine(); child.BeginErrorReadLine();
                    child.WaitForExit();
                    ct.ThrowIfCancellationRequested();
                    if (child.ExitCode != 0)
                    {
                        string detail = errors.ToString();
                        if (detail.Length > 1200) detail = detail.Substring(detail.Length - 1200);
                        throw new InvalidOperationException("Creality's slicing engine stopped with code " + child.ExitCode + ". " + detail + "\nDiagnostic log: " + engineLog);
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            string generated = Path.Combine(job, "plate_1.gcode");
            if (!File.Exists(generated) || new FileInfo(generated).Length < 100)
                throw new InvalidOperationException("The slicer did not produce printable G-code. Diagnostic log: " + engineLog);
            File.Copy(generated, output, true);
            string summary = ReadSummary(output);
            WriteLog(log, "Slice complete. " + summary);
            return new SliceResult { GcodePath = output, Summary = summary, EnginePath = EnginePath };
        }

        private static string Setting(int value) { return value.ToString(CultureInfo.InvariantCulture); }

        private static void ApplyMotionSettings(Dictionary<string, object> process, SliceOptions options)
        {
            process["initial_layer_speed"] = Setting(options.FirstLayerSpeed);
            process["initial_layer_infill_speed"] = Setting(options.FirstLayerSpeed);
            process["outer_wall_speed"] = Setting(options.OuterWallSpeed);
            process["inner_wall_speed"] = Setting(options.InnerWallSpeed);
            process["sparse_infill_speed"] = Setting(options.InfillSpeed);
            process["internal_solid_infill_speed"] = Setting(Math.Min(options.InfillSpeed, options.InnerWallSpeed));
            process["top_surface_speed"] = Setting(Math.Min(50, options.OuterWallSpeed));
            process["travel_speed"] = Setting(options.TravelSpeed);
            process["initial_layer_travel_speed"] = "100%";
            process["default_acceleration"] = Setting(options.Acceleration);
            process["outer_wall_acceleration"] = Setting(options.OuterWallAcceleration);
            process["inner_wall_acceleration"] = Setting(options.InnerWallAcceleration);
            process["travel_acceleration"] = Setting(options.TravelAcceleration);
            process["initial_layer_acceleration"] = Setting(Math.Min(500, options.Acceleration));
            process["top_surface_acceleration"] = Setting(options.OuterWallAcceleration);
        }

        private static double ReadFlowLimit(Dictionary<string, object> filament)
        {
            object entry;
            if (!filament.TryGetValue("filament_max_volumetric_speed", out entry))
                throw new InvalidDataException("The filament profile needs a positive maximum volumetric speed.");
            var values = entry as System.Collections.IList;
            if (values != null) entry = values.Count > 0 ? values[0] : null;
            double flow;
            if (!Double.TryParse(Convert.ToString(entry, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out flow) || !(flow > 0) || Double.IsInfinity(flow))
                throw new InvalidDataException("The filament profile needs a positive maximum volumetric speed.");
            return flow;
        }

        internal string DescribeSettings(SliceOptions options)
        {
            var motion = new Dictionary<string, object>();
            ApplyMotionSettings(motion, options);
            double flow = ReadFlowLimit(LoadProfile("ender3-v3-se-" + options.Material.ToLowerInvariant() + ".json"));
            return String.Format(CultureInfo.InvariantCulture,
                "{0:0.###} mm layers · {1:0.###} mm first layer · {2}% infill · {3} walls\n" +
                "First-layer walls and infill {4} · outer {5} · inner {6} · sparse infill {7} · solid infill {8} · top {9} · travel {10} mm/s\n" +
                "Acceleration in mm/s² — first {11} · outer/top {12} · inner {13} · print {14} · travel {15}\n" +
                "{16} flow limit {17:0.###} mm³/s. Creality Print can reduce extrusion speeds for flow, cooling, or geometry.",
                options.LayerHeight, Math.Max(.20, options.LayerHeight), options.Infill, options.WallCount,
                motion["initial_layer_speed"], motion["outer_wall_speed"], motion["inner_wall_speed"],
                motion["sparse_infill_speed"], motion["internal_solid_infill_speed"], motion["top_surface_speed"],
                motion["travel_speed"], motion["initial_layer_acceleration"], motion["outer_wall_acceleration"],
                motion["inner_wall_acceleration"], motion["default_acceleration"], motion["travel_acceleration"],
                options.Material, flow);
        }

        private Dictionary<string, object> LoadProfile(string filename)
        {
            string path = Path.Combine(profiles, filename);
            bool external = File.Exists(path);
            string json;
            if (external) json = File.ReadAllText(path);
            else
            {
                // Defaults travel inside the executable, including when Windows
                // runs only the EXE from a ZIP or the app is moved to another folder.
                string resource = "CosmicOrbit.Profiles." + filename;
                using (Stream input = typeof(SlicerService).Assembly.GetManifestResourceStream(resource))
                {
                    if (input == null)
                        throw new FileNotFoundException("This copy of Cosmic Orbit is missing a built-in slicing profile. Download a fresh copy of the updated app.", filename);
                    using (var reader = new StreamReader(input, Encoding.UTF8, true)) json = reader.ReadToEnd();
                }
            }
            try
            {
                Dictionary<string, object> result = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                if (result == null || result.Count == 0) throw new ArgumentException("The profile is empty.");
                return result;
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException(external
                    ? "The custom slicing profile '" + filename + "' could not be read. Move that file out of the Profiles folder to use the built-in default, or restore a valid copy."
                    : "The built-in slicing profile '" + filename + "' could not be read. Download a fresh copy of Cosmic Orbit.", ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException("The slicing profile '" + filename + "' has an invalid format. Restore a valid custom profile or remove it to use the built-in default.", ex);
            }
        }
        private static void SaveProfile(string path, Dictionary<string, object> profile)
        {
            File.WriteAllText(path, new JavaScriptSerializer().Serialize(profile), new UTF8Encoding(false));
        }
        private static void WriteLog(Action<string> log, string message)
        {
            if (log != null) log(message);
        }
        private static string Quote(string arg)
        {
            StringBuilder b = new StringBuilder("\""); int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') b.Append('\\', slashes * 2 + 1); else b.Append('\\', slashes);
                slashes = 0; b.Append(c);
            }
            b.Append('\\', slashes * 2); b.Append('"'); return b.ToString();
        }
        private static string ReadSummary(string path)
        {
            string[] head = File.ReadLines(path).Take(30).ToArray();
            string time = head.FirstOrDefault(l => l.StartsWith(";TIME:", StringComparison.OrdinalIgnoreCase));
            string filament = head.FirstOrDefault(l => l.StartsWith(";Filament used:", StringComparison.OrdinalIgnoreCase));
            double seconds; string result = "G-code ready";
            if (time != null && Double.TryParse(time.Substring(time.IndexOf(':') + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            {
                TimeSpan span = TimeSpan.FromSeconds(seconds);
                result = "Estimated " + (span.TotalHours >= 1 ? ((int)span.TotalHours).ToString() + "h " : "") + span.Minutes + "m";
            }
            double grams;
            string tail;
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > 131072) stream.Seek(-131072, SeekOrigin.End);
                using (var reader = new StreamReader(stream)) tail = reader.ReadToEnd();
            }
            var weight = Regex.Match(tail, @"^;\s*total filament used \[g\]\s*=\s*(\d+(?:\.\d+)?)\s*$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (weight.Success && Double.TryParse(weight.Groups[1].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out grams) && grams >= 0 && !Double.IsInfinity(grams))
                result += " · " + grams.ToString("0.##", CultureInfo.InvariantCulture) + " g filament";
            else if (filament != null) result += " · filament " + filament.Substring(filament.IndexOf(':') + 1).Trim();
            return result + " · " + (new FileInfo(path).Length / 1024).ToString(CultureInfo.InvariantCulture) + " KB";
        }

        private static void ValidateModelSize(string path)
        {
            double[] min = { Double.PositiveInfinity, Double.PositiveInfinity, Double.PositiveInfinity };
            double[] max = { Double.NegativeInfinity, Double.NegativeInfinity, Double.NegativeInfinity };
            int vertices = 0;
            Action<double, double, double> include = delegate(double x, double y, double z)
            {
                double[] p = { x, y, z };
                for (int axis = 0; axis < 3; axis++)
                {
                    if (Double.IsNaN(p[axis]) || Double.IsInfinity(p[axis])) throw new InvalidDataException("The STL contains invalid coordinates.");
                    min[axis] = Math.Min(min[axis], p[axis]); max[axis] = Math.Max(max[axis], p[axis]);
                }
                vertices++;
            };
            bool binary = false;
            using (BinaryReader input = new BinaryReader(File.OpenRead(path)))
            {
                if (input.BaseStream.Length >= 84)
                {
                    input.BaseStream.Position = 80; uint count = input.ReadUInt32();
                    binary = count > 0 && 84L + count * 50L == input.BaseStream.Length;
                    if (binary)
                    {
                        for (uint i = 0; i < count; i++)
                        {
                            input.BaseStream.Position += 12;
                            for (int v = 0; v < 3; v++) include(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                            input.BaseStream.Position += 2;
                        }
                    }
                }
            }
            if (!binary)
            {
                Regex vertex = new Regex(@"^\s*vertex\s+([^\s]+)\s+([^\s]+)\s+([^\s]+)", RegexOptions.IgnoreCase);
                foreach (string line in File.ReadLines(path))
                {
                    Match m = vertex.Match(line); if (!m.Success) continue;
                    include(Double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), Double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
                }
            }
            if (vertices < 3) throw new InvalidDataException("The STL does not contain a readable model.");
            if (max[0] - min[0] > 220.01 || max[1] - min[1] > 220.01 || max[2] - min[2] > 250.01)
                throw new InvalidOperationException("The model exceeds the Ender-3 V3 SE's 220 × 220 × 250 mm build volume. Scale or rotate it before slicing.");
        }
    }
}
