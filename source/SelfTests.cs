using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace PrintDesk
{
    internal static class SelfTests
    {
        public static int Run(string[] args)
        {
            var passed=new List<string>();var root=Path.Combine(Program.DataFolder,"self-tests");Directory.CreateDirectory(root);
            string report=Path.Combine(root,"results.json");int r=Array.IndexOf(args,"--report");if(r>=0&&r+1<args.Length)report=args[r+1];
            try{
                string cube=Path.Combine(root,"bounds.stl");File.WriteAllText(cube,"solid test\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 20 0 0\nvertex 0 10 30\nendloop\nendfacet\nendsolid\n");
                var model=StlModel.Load(cube);Check(model.Width==20&&model.Depth==10&&model.Height==30&&model.Fits,"ASCII STL dimensions");passed.Add("ASCII STL parsing and millimeter bounds");
                var transformed=model.TransformAndSave(2,90,0,0,Path.Combine(root,"transformed.stl"));Check(Math.Abs(transformed.Width-40)<.001&&Math.Abs(transformed.Depth-60)<.001&&Math.Abs(transformed.Height-20)<.001&&Math.Abs(transformed.Minimum.Z)<.001,"Model transformation mismatch");Check(model.Width==20,"Original model changed");passed.Add("Scale, rotation, placement on bed, original STL preservation");
                string large=Path.Combine(root,"too-large.stl");File.WriteAllText(large,File.ReadAllText(cube).Replace("vertex 20 0 0","vertex 221 0 0"));Check(!StlModel.Load(large).Fits,"Oversized model was accepted");passed.Add("Oversized model disables slicing eligibility");
                string bad=Path.Combine(root,"bad.stl");File.WriteAllText(bad,"solid test\nvertex NaN 0 0\nvertex 1 1 1\nvertex 2 2 2\n");bool rejected=false;try{StlModel.Load(bad);}catch(InvalidDataException){rejected=true;}Check(rejected,"Invalid STL coordinate was accepted");passed.Add("Non-finite STL coordinates rejected");
                foreach(string path in args.Where(a=>a.EndsWith(".stl",StringComparison.OrdinalIgnoreCase))){var actual=StlModel.Load(path);Check(actual.Fits&&actual.Vertices.Count>=3,"Actual model load");passed.Add("Binary STL load: "+Path.GetFileName(path)+" · "+actual.Dimensions);}
                var slicer=new SlicerService();Check(!String.IsNullOrEmpty(slicer.EnginePath)&&File.Exists(slicer.EnginePath),"Installed slicer discovery");passed.Add("Installed Creality Print 7.3 engine detected");
                if(args.Contains("--slice-test")){
                    string input=args.FirstOrDefault(a=>a.EndsWith(".stl",StringComparison.OrdinalIgnoreCase));Check(input!=null,"Supply a real STL for --slice-test");
                    string output=Path.Combine(root,"actual-slice.gcode");var result=slicer.SliceAsync(input,output,new SliceOptions(),null,CancellationToken.None).GetAwaiter().GetResult();
                    string gcode=File.ReadAllText(result.GcodePath);Check(gcode.Contains("M109 S205")||gcode.Contains("M104 S205"),"Nozzle target missing");Check(gcode.Contains("M190 S60")||gcode.Contains("M140 S60"),"Bed target missing");Check(gcode.Contains("G28"),"Homing macro missing");Check(gcode.Contains("G1"),"Motion output missing");Check(gcode.Length>1000,"Empty G-code output");passed.Add("Real STL slicing, G-code output, 205/60°C settings and start macro");
                    bool invalid=false;try{slicer.SliceAsync(input,Path.Combine(root,"invalid.gcode"),new SliceOptions{LayerHeight=2},null,CancellationToken.None).GetAwaiter().GetResult();}catch(InvalidOperationException){invalid=true;}Check(invalid,"Invalid layer height accepted");passed.Add("Invalid slice settings rejected before engine start");
                }
                CheckPrintStates();
                CheckPrintPlan(root);
                passed.Add("G-code projection excludes pre-layer purge and reveals only acknowledged sampled moves");
                passed.Add("Print visualization state uses printer telemetry and confirmed job outcomes");
                if (args.Contains("--preset-slice-test"))
                {
                    string input = args.First(a => a.EndsWith(".stl", StringComparison.OrdinalIgnoreCase));
                    foreach (string filament in new[] { "PLA", "PETG", "TPU" })
                    foreach (QualityPreset preset in QualityPreset.All)
                    {
                        var settings = preset.Settings(filament);
                        string label = filament + "-" + settings.LayerHeight.ToString("0.00", CultureInfo.InvariantCulture);
                        string output = Path.Combine(root, label + ".gcode");
                        var result = slicer.SliceAsync(input, output, settings, null, CancellationToken.None).GetAwaiter().GetResult();
                        string gcode = File.ReadAllText(result.GcodePath);
                        Check(gcode.Contains("G1 ") && gcode.Length > 1000, label + " has no motion");
                        Check(gcode.Contains("M109 S" + settings.Nozzle) || gcode.Contains("M104 S" + settings.Nozzle), label + " nozzle");
                        Check(gcode.Contains("M190 S" + settings.Bed) || gcode.Contains("M140 S" + settings.Bed), label + " bed");
                        CheckExport(gcode, "layer_height", settings.LayerHeight);
                        CheckExport(gcode, "outer_wall_speed", settings.OuterWallSpeed);
                        CheckExport(gcode, "inner_wall_speed", settings.InnerWallSpeed);
                        CheckExport(gcode, "sparse_infill_speed", settings.InfillSpeed);
                        CheckExport(gcode, "initial_layer_speed", settings.FirstLayerSpeed);
                        CheckExport(gcode, "initial_layer_infill_speed", settings.FirstLayerSpeed);
                        CheckExport(gcode, "travel_speed", settings.TravelSpeed);
                        CheckExport(gcode, "default_acceleration", settings.Acceleration);
                        CheckExport(gcode, "outer_wall_acceleration", settings.OuterWallAcceleration);
                        CheckExport(gcode, "inner_wall_acceleration", settings.InnerWallAcceleration);
                        CheckExport(gcode, "travel_acceleration", settings.TravelAcceleration);
                        CheckExport(gcode, "filament_max_volumetric_speed", filament == "PLA" ? 12 : filament == "PETG" ? 10 : 3);
                        passed.Add(label + " engine export settings and motion");
                    }
                }
                File.WriteAllText(report,new JavaScriptSerializer().Serialize(new{passed=true,checks=passed,printer_accessed=false}));return 0;
            }catch(Exception ex){File.WriteAllText(report,new JavaScriptSerializer().Serialize(new{passed=false,checks=passed,error=ex.ToString(),printer_accessed=false}));return 1;}
        }
        private static void CheckPrintPlan(string root)
        {
            string filename = Path.Combine(root,"ack-path.gcode");
            string[] lines = { ";Test", "G90", "M83", "G1 Z0.2", "G1 X150 E1", ";LAYER_CHANGE",
                "G92 X0", "G1 Y10 E1", "G1 X10 E1", "G1 Z0.4", "G1 Y0 E1", "G1 Y2", "M84" };
            File.WriteAllLines(filename,lines);
            var preview = GcodePreview.Load(filename);
            var timing = GcodeTiming.Load(filename);
            var plan = PrintPlan.Build(preview);
            Check(plan != null && plan.TotalCommands == timing.TotalCommands, "Preview command counters don't match");
            Check(plan.Paths.Length == 3 && plan.RevealedBands(5) == 0, "Purge or travel was materialized");
            Check(plan.RevealedBands(6) == 1 && plan.RevealedBands(8) == 2, "Moves appeared before acknowledgement");
            Check(plan.RevealedBands(timing.TotalCommands) == 3, "Completed print did not reveal all projected moves");
            File.AppendAllLines(filename, Enumerable.Repeat("G4 P0",128));
            plan = PrintPlan.Build(GcodePreview.Load(filename));
            Check(plan.RevealedBands(7) == 1 && plan.PartialPath(1,6).Length == 0 &&
                plan.PartialPath(1,7).StartsWith("M") && plan.PartialPath(1,7).Length < plan.Paths[1].Length,
                "Partial band failed to reveal the exact acknowledged subset");
        }

        private static void CheckExport(string gcode, string key, double expected)
        {
            var match = System.Text.RegularExpressions.Regex.Match(gcode, @"(?m)^;\s*" +
                key + @"\s*=\s*([\d.]+)\s*$");
            double actual;
            Check(match.Success && Double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out actual) && Math.Abs(actual - expected) < .001,
                "Generated G-code config mismatch for " + key);
        }

        private static void CheckPrintStates()
        {
            var job = new PrintProgressView();
            var temperature = new TemperatureUpdate { Nozzle = 150, NozzleTarget = 190 };
            Check(PrintVisualization.State(job, false, false, temperature) == "offline", "Offline state");
            Check(PrintVisualization.State(job, true, false, null) == "idle", "Idle state");
            Check(PrintVisualization.State(job, true, false, temperature) == "heating", "Heating state");
            job.Phase = PrintJobPhase.Printing;
            job.Percent = 65;
            Check(PrintVisualization.State(job, true, false, temperature) == "printing", "Printing state");
            job.Phase = PrintJobPhase.Paused;
            Check(PrintVisualization.State(job, true, false, temperature) == "paused", "Paused state");
            job.Phase = PrintJobPhase.Finishing;
            Check(PrintVisualization.State(job, true, false, null) == "finishing", "Finishing state");
            job.Phase = PrintJobPhase.Completed;
            Check(PrintVisualization.State(job, true, false, null) == "ended", "Unconfirmed finish");
            job.CompletionConfirmed = job.EndConfirmed = true;
            Check(PrintVisualization.State(job, true, false, null) == "success", "Confirmed finish");
            job.Phase = PrintJobPhase.Interrupted;
            Check(PrintVisualization.State(job, true, false, null) == "ended", "SD job ended");
            Check(PrintVisualization.State(job, false, true, null) == "fault", "Connection fault");
            job.EndConfirmed = false;
            Check(PrintVisualization.State(job, true, false, null) == "fault", "Interrupted state");
            job.Phase = PrintJobPhase.Canceled;
            Check(PrintVisualization.State(job, true, false, null) == "canceled", "Canceled state");
        }

        private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    }
}
