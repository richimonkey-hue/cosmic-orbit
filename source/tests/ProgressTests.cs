using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

namespace PrintDesk.Tests
{
    public static class ProgressTests
    {
        private static DateTime now;
        private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static bool Near(double a, double b) { return Math.Abs(a - b) < .00001; }
        private static PrintJobSnapshot Usb(string id, string name, PrintJobPhase phase, long done, long total, DateTime start)
        { return new PrintJobSnapshot { SessionId = id, Name = name, Source = PrintJobSource.Usb, Phase = phase, CompletedUnits = done, TotalUnits = total, StartedAtUtc = start, StartTimeKnown = true }; }

        public static int Main(string[] args)
        {
            string root = Path.GetFullPath("work/printdesk/v03/progress-tests"); Directory.CreateDirectory(root);
            var checks = new List<string>();
            try
            {
                string path = Path.Combine(root, "timed.gcode");
                using (var w = new StreamWriter(path))
                {
                    w.WriteLine(";TIME:1000\n%\nN1 M140 S60*0\nN2 G28 (home)*0\nN3 M109 S200*0\n;LAYER_CHANGE");
                    for (int i = 1; i <= 100; i++)
                    {
                        w.WriteLine("G1 X" + i + " E1 ; deposited move");
                        if (i == 20) w.WriteLine(";TIME_ELAPSED:100");
                        if (i == 60) w.WriteLine(";TIME_ELAPSED:500");
                        if (i == 100) w.WriteLine(";TIME_ELAPSED:1000");
                    }
                }
                var timing = GcodeTiming.Load(path);
                Check(timing.TotalCommands == 103 && timing.FirstObjectCommand == 4 && timing.HasTimelineAnchors, "Command counting or first object marker failed");
                Check(Near(timing.EstimatedSeconds.Value, 1000) && Near(timing.GetEstimatedElapsed(43).Value, 300), "Weighted layer timing interpolation failed");
                Check(timing.GetEstimatedElapsed(-20) == 0 && timing.GetEstimatedElapsed(10000) == 1000, "Timing bounds failed");
                var method = typeof(PrinterTransport).GetMethod("ReadPrintFile", BindingFlags.NonPublic | BindingFlags.Static);
                var commands = (List<string>)method.Invoke(null, new object[] { path });
                Check(commands.Count == timing.TotalCommands, "Timing command count differs from the actual transport normalizer");
                checks.Add("Header and layer timing, numbered/checksummed/commented commands, exact transport command-count parity and bounded interpolation");

                now = new DateTime(2026, 11, 6, 18, 0, 0, DateTimeKind.Utc); DateTime start = now;
                var tracker = new PrintProgressTracker(() => now); tracker.SetSelectedFile(path);
                tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Starting, 0, 103, start));
                now = now.AddSeconds(120); tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Printing, 3, 103, start));
                Check(tracker.Tick().Remaining == null, "Warmup created an ETA before the object started");
                now = now.AddSeconds(60); tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Printing, 4, 103, start));
                Check(tracker.Tick().Remaining == null, "Preparation contaminated object timing");
                now = now.AddSeconds(59); tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Printing, 13, 103, start));
                Check(tracker.Tick().Remaining == null, "ETA appeared before 60 seconds of object progress");
                now = now.AddSeconds(1); tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Printing, 14, 103, start));
                var beforePause = tracker.Tick();
                Check(beforePause.Remaining.HasValue && beforePause.EstimatedFinishLocal.HasValue && beforePause.EstimateNote.Contains("layer timing"), "Weighted USB estimate missing after the learning threshold");
                Check(Near(beforePause.Elapsed.TotalSeconds, 240), "Elapsed did not include legitimate preparation time");
                tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Paused, 14, 103, start));
                now = now.AddSeconds(300); var paused = tracker.Tick();
                Check(paused.Elapsed == beforePause.Elapsed && paused.Remaining == beforePause.Remaining && paused.EstimatedFinishLocal == null, "Pause failed to freeze elapsed/remaining or exposed a finish clock");
                tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Printing, 14, 103, start)); var resumed = tracker.Tick();
                Check(resumed.Elapsed == beforePause.Elapsed && resumed.Remaining == beforePause.Remaining, "Pause duration leaked into runtime calibration");
                Check(Near((resumed.EstimatedFinishLocal.Value - beforePause.EstimatedFinishLocal.Value).TotalSeconds, 300), "Resume did not shift finish time by the pause duration");
                checks.Add("Warmup excluded from ETA learning, 60-second threshold, paused elapsed/remaining frozen, resume shifts finish clock without distorting pace");

                tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Finishing, 103, 103, start)); var finish = tracker.Tick();
                Check(finish.Percent == 99.9 && finish.Remaining == null && !finish.CompletionConfirmed, "Final buffered commands falsely declared completion");
                tracker.Update(Usb("usb1", "timed.gcode", PrintJobPhase.Completed, 103, 103, start));
                Check(tracker.Tick().Percent == 99.9 && !tracker.Tick().CompletionConfirmed, "Unconfirmed completed phase falsely showed 100%");
                var complete = Usb("usb1", "timed.gcode", PrintJobPhase.Completed, 103, 103, start); complete.CompletionConfirmed = complete.EndConfirmed = true;
                tracker.Update(complete); var ended = tracker.Tick(); now = now.AddSeconds(100);
                Check(ended.Percent == 100 && ended.Remaining == TimeSpan.Zero && ended.CompletionConfirmed && ended.EndConfirmed && tracker.Tick().Elapsed == ended.Elapsed, "Confirmed completion did not finish/freeze the view");
                foreach (var phase in new[] { PrintJobPhase.Canceled, PrintJobPhase.Interrupted })
                {
                    tracker.Update(Usb(phase.ToString(), "timed.gcode", phase, 103, 103, now)); var view = tracker.Tick();
                    Check(view.Percent < 100 && view.Remaining == null && view.EstimatedFinishLocal == null && !view.CompletionConfirmed, "Canceled/interrupted job falsely declared success");
                }
                checks.Add("Finishing remains 99.9% until confirmed completion; cancellation and interruption never become successful 100%");

                string unrelated = Path.Combine(root, "unrelated.gcode"); File.WriteAllText(unrelated, ";TIME:10\nG1 X1 E1\n");
                var sd = new PrintProgressTracker(() => now); sd.SetSelectedFile(unrelated);
                var card = new PrintJobSnapshot { SessionId = "sd1", Source = PrintJobSource.StorageCard, Phase = PrintJobPhase.Printing, Name = "", CompletedUnits = 400, TotalUnits = 1000, StartedAtUtc = now.AddHours(-1), StartTimeKnown = false };
                sd.Update(card); var joined = sd.Tick();
                Check(joined.ElapsedIsObserved && joined.Elapsed == TimeSpan.Zero && joined.Remaining == null, "Joined SD print invented its original start time or reused unrelated file timing");
                now = now.AddSeconds(60); card.CompletedUnits = 450; sd.Update(card); var observed = sd.Tick();
                Check(Near(observed.Elapsed.TotalSeconds, 60) && Near(observed.Remaining.Value.TotalSeconds, 660), "Joined SD estimate failed to use progress gained since connection");
                Check(observed.EstimateNote.Contains("observed time since connection"), "Joined SD elapsed lacked an observation label");
                var noProgress = new PrintProgressTracker(() => now); card.SessionId = "sd2"; noProgress.Update(card); now = now.AddSeconds(600); noProgress.Update(card);
                Check(noProgress.Tick().Remaining == null, "No-progress SD job received a false rate estimate");
                checks.Add("Mid-print SD join labels observed elapsed, ignores unrelated selected files, learns progress delta and leaves stalled/insufficient progress unknown");

                string noMetadata = Path.Combine(root, "no-metadata.gcode"); File.WriteAllText(noMetadata, "G1 X1 E1\nG1 X2 E2\n");
                Check(GcodeTiming.Load(noMetadata).EstimatedSeconds == null && GcodeTiming.Load(noMetadata).GetEstimatedElapsed(1) == null, "Missing metadata was replaced with invented timing");
                string bad = Path.Combine(root, "invalid-timing.gcode"); File.WriteAllText(bad, ";TIME:NaN\nG1 X1 E1\n;TIME_ELAPSED:Infinity\n");
                Check(GcodeTiming.Load(bad).EstimatedSeconds == null, "Non-finite metadata accepted");
                var invalid = new PrintProgressTracker(() => now);
                invalid.Update(new PrintJobSnapshot { SessionId = "bad", Source = PrintJobSource.Usb, Phase = PrintJobPhase.Printing, TotalUnits = -1, CompletedUnits = -1, ProgressFraction = Double.NaN });
                Check(invalid.Tick().Percent == null && invalid.Tick().Remaining == null, "Invalid progress bounds escaped into the view");
                checks.Add("Missing/non-finite metadata remains unknown; invalid count/fraction bounds do not produce NaN percentages or ETAs");

                string actual = args.Length > 0 ? args[0] : "work/printdesk/profile-fix/exe-only/test-PLA.gcode";
                if (File.Exists(actual))
                {
                    var real = GcodeTiming.Load(actual); var realCommands = (List<string>)method.Invoke(null, new object[] { actual });
                    Check(real.TotalCommands == realCommands.Count && real.TotalCommands > 1000 && real.EstimatedSeconds > 0 && real.HasTimelineAnchors, "Actual Creality output timing/command parity failed");
                    double previous = -1;
                    for (long done = 0; done <= real.TotalCommands; done += Math.Max(1, real.TotalCommands / 100))
                    { double elapsed = real.GetEstimatedElapsed(done).Value; Check(elapsed >= previous && elapsed <= real.EstimatedSeconds, "Actual timeline interpolation is not monotonic"); previous = elapsed; }
                    checks.Add(String.Format(CultureInfo.InvariantCulture, "Real Creality G-code: {0} commands, {1:0.00}s header estimate, layer anchors and exact transport command parity", real.TotalCommands, real.EstimatedSeconds));
                }
                string report = new JavaScriptSerializer().Serialize(new { passed = true, checks = checks, hardware_accessed = false });
                File.WriteAllText(Path.Combine(root, "results.json"), report); Console.WriteLine(report); return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex); File.WriteAllText(Path.Combine(root, "results.json"), new JavaScriptSerializer().Serialize(new { passed = false, checks = checks, error = ex.ToString(), hardware_accessed = false })); return 1;
            }
        }
    }
}
