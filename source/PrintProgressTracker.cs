using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace PrintDesk
{
    /// <summary>Read-only slicer timing indexed by the same file-command count as USB acknowledgments.</summary>
    public sealed class GcodeTiming
    {
        private sealed class Anchor { public long Command; public double Seconds; }
        private readonly List<Anchor> anchors = new List<Anchor>();
        private const double MaximumTimingSeconds = 366 * 24 * 60 * 60;
        public string FullPath { get; private set; }
        public string FileName { get; private set; }
        public double? EstimatedSeconds { get; private set; }
        public long TotalCommands { get; private set; }
        public long? FirstObjectCommand { get; private set; }
        public bool HasTimelineAnchors { get; private set; }
        private static readonly Regex Parentheses = new Regex(@"\([^)]*\)", RegexOptions.Compiled);
        private static readonly Regex LineNumber = new Regex(@"^N\d+\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Checksum = new Regex(@"\*\d+\s*$", RegexOptions.Compiled);
        private static readonly Regex CommandPrefix = new Regex(@"^[GM]\s*\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static GcodeTiming Load(string path)
        {
            const long maximumBytes = 200L * 1024 * 1024;
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a G-code file.", "path");
            var info = new FileInfo(path);
            if (info.Length > maximumBytes) throw new InvalidDataException("Print timing supports G-code files up to 200 MB.");
            var timing = new GcodeTiming { FullPath = Path.GetFullPath(path), FileName = Path.GetFileName(path) };
            double? headerSeconds = null;
            bool invalidTimeline = false;
            int lineNumber = 0;
            using (var reader = new StreamReader(path))
            {
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    lineNumber++;
                    if (reader.BaseStream.Position > maximumBytes) throw new InvalidDataException("Print timing supports G-code files up to 200 MB.");
                    if (raw.Length > 65536) throw new InvalidDataException("A G-code line is too long for print timing.");
                    string comment = raw.TrimStart();
                    double seconds;
                    if (comment.StartsWith(";TIME:", StringComparison.OrdinalIgnoreCase) && !headerSeconds.HasValue && TrySeconds(comment.Substring(6), out seconds))
                        headerSeconds = seconds;
                    if (!invalidTimeline && comment.StartsWith(";TIME_ELAPSED:", StringComparison.OrdinalIgnoreCase) && TrySeconds(comment.Substring(14), out seconds))
                    {
                        var previous = timing.anchors.Count > 0 ? timing.anchors[timing.anchors.Count - 1] : null;
                        if (previous != null && seconds < previous.Seconds - .001)
                        { invalidTimeline = true; timing.anchors.Clear(); }
                        else if (previous != null && previous.Command == timing.TotalCommands)
                            previous.Seconds = Math.Max(previous.Seconds, seconds);
                        else if (timing.TotalCommands > 0)
                            timing.anchors.Add(new Anchor { Command = timing.TotalCommands, Seconds = seconds });
                    }
                    if (!timing.FirstObjectCommand.HasValue &&
                        (comment.StartsWith(";LAYER_CHANGE", StringComparison.OrdinalIgnoreCase) || comment.StartsWith(";LAYER:", StringComparison.OrdinalIgnoreCase)))
                        timing.FirstObjectCommand = timing.TotalCommands + 1;

                    string line = NormalizeCommand(raw);
                    if (line.Length == 0) continue;
                    if (!CommandPrefix.IsMatch(line))
                        throw new InvalidDataException(String.Format(CultureInfo.InvariantCulture, "Unsupported G-code command for stock-printer timing (line {0}).", lineNumber));
                    timing.TotalCommands++;
                }
            }
            if (timing.TotalCommands == 0) throw new InvalidDataException("No printable G-code commands were found for timing.");
            timing.HasTimelineAnchors = !invalidTimeline && timing.anchors.Count > 0;
            double lastSeconds = timing.anchors.Count > 0 ? timing.anchors[timing.anchors.Count - 1].Seconds : 0;
            double totalSeconds = Math.Max(headerSeconds ?? 0, lastSeconds);
            if (totalSeconds > 0) timing.EstimatedSeconds = totalSeconds;
            if (timing.FirstObjectCommand > timing.TotalCommands) timing.FirstObjectCommand = null;
            return timing;
        }

        public double? GetEstimatedElapsed(long acknowledgedCommands)
        {
            if (!EstimatedSeconds.HasValue || TotalCommands <= 0) return null;
            long command = Math.Max(0, Math.Min(TotalCommands, acknowledgedCommands));
            if (command == 0) return 0;
            if (command == TotalCommands) return EstimatedSeconds;
            long leftCommand = 0;
            double leftTime = 0;
            int low = 0, high = anchors.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (anchors[middle].Command < command) low = middle + 1; else high = middle;
            }
            if (low > 0) { leftCommand = anchors[low - 1].Command; leftTime = anchors[low - 1].Seconds; }
            long rightCommand = low < anchors.Count ? anchors[low].Command : TotalCommands;
            double rightTime = low < anchors.Count ? anchors[low].Seconds : EstimatedSeconds.Value;
            if (rightCommand <= leftCommand) return Math.Min(EstimatedSeconds.Value, rightTime);
            double fraction = (double)(command - leftCommand) / (rightCommand - leftCommand);
            return Math.Max(0, Math.Min(EstimatedSeconds.Value, leftTime + (rightTime - leftTime) * fraction));
        }

        private static bool TrySeconds(string value, out double seconds)
        {
            return Double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                !Double.IsNaN(seconds) && !Double.IsInfinity(seconds) && seconds >= 0 && seconds <= MaximumTimingSeconds;
        }

        private static string NormalizeCommand(string raw)
        {
            int semicolon = raw.IndexOf(';');
            string line = semicolon >= 0 ? raw.Substring(0, semicolon) : raw;
            line = Parentheses.Replace(line, "").Trim();
            if (line.Length == 0 || line == "%") return "";
            line = LineNumber.Replace(line, "");
            line = Checksum.Replace(line, "").Trim();
            return line;
        }
    }

    public sealed class PrintProgressView
    {
        public double? Percent;
        public TimeSpan Elapsed;
        public TimeSpan? Remaining;
        public DateTime? EstimatedFinishLocal;
        public string Status, EstimateNote, JobName;
        internal string SessionId;
        internal long CompletedUnits, TotalUnits;
        public PrintJobSource Source;
        public PrintJobPhase Phase;
        public bool ElapsedIsObserved, CompletionConfirmed, EndConfirmed;
    }

    /// <summary>Accumulates observed active time; estimates never declare physical completion.</summary>
    public sealed class PrintProgressTracker
    {
        private readonly object gate = new object();
        private readonly Func<DateTime> clock;
        private GcodeTiming selectedTiming, jobTiming;
        private int selectionVersion;
        private PrintJobSnapshot job;
        private DateTime lastUtc;
        private double activeSeconds, printingSeconds;
        private bool elapsedObserved;
        private bool rateStarted;
        private double rateStartProgress, rateStartPrintingSeconds;
        private double? rateStartEstimatedSeconds;
        private double? lastRemainingSeconds;

        public PrintProgressTracker(Func<DateTime> clock = null)
        { this.clock = clock ?? (() => DateTime.UtcNow); }

        // File IO stays outside the state lock, so a background load never blocks UI timer ticks.
        public void SetSelectedFile(string path)
        {
            int version;
            lock (gate) { version = ++selectionVersion; selectedTiming = null; }
            GcodeTiming parsed = String.IsNullOrWhiteSpace(path) ? null : GcodeTiming.Load(path);
            lock (gate)
            {
                if (version != selectionVersion) return;
                selectedTiming = parsed;
                TryBindTiming();
            }
        }

        public void SetSelectedTiming(GcodeTiming timing)
        {
            lock (gate) { selectionVersion++; selectedTiming = timing; TryBindTiming(); }
        }

        public void Update(PrintJobSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            lock (gate)
            {
                DateTime now = NowUtc();
                Advance(now);
                bool newJob = IsNewJob(snapshot);
                if (newJob)
                {
                    activeSeconds = printingSeconds = 0;
                    rateStarted = false; lastRemainingSeconds = null; jobTiming = null;
                    elapsedObserved = !(snapshot.StartTimeKnown && snapshot.StartedAtUtc.HasValue && ToUtc(snapshot.StartedAtUtc.Value) <= now);
                    if (!elapsedObserved) activeSeconds = Math.Max(0, (now - ToUtc(snapshot.StartedAtUtc.Value)).TotalSeconds);
                }
                job = Copy(snapshot);
                if (!Enum.IsDefined(typeof(PrintJobPhase), job.Phase)) job.Phase = PrintJobPhase.Interrupted;
                if (!Enum.IsDefined(typeof(PrintJobSource), job.Source)) job.Source = PrintJobSource.None;
                // A completion-looking response without final confirmation remains an in-progress finish.
                if (job.Phase == PrintJobPhase.Completed && !job.CompletionConfirmed) job.Phase = PrintJobPhase.Finishing;
                lastUtc = now > lastUtc || newJob ? now : lastUtc;
                TryBindTiming();
                UpdateRateBaseline();
            }
        }

        public PrintProgressView Tick()
        {
            lock (gate)
            {
                DateTime now = NowUtc();
                Advance(now);
                var view = new PrintProgressView { Status = "Ready", EstimateNote = "", JobName = "", Source = PrintJobSource.None, Phase = PrintJobPhase.Idle };
                if (job == null || job.Source == PrintJobSource.None || job.Phase == PrintJobPhase.Idle) return view;
                view.Source = job.Source; view.Phase = job.Phase; view.JobName = BaseName(job.Name);
                view.SessionId = job.SessionId;
                view.CompletedUnits = job.CompletedUnits;
                view.TotalUnits = job.TotalUnits;
                if (String.IsNullOrEmpty(view.JobName)) view.JobName = job.Source == PrintJobSource.StorageCard ? "SD-card print" : "USB print";
                view.Elapsed = Duration(activeSeconds); view.ElapsedIsObserved = elapsedObserved;
                view.EndConfirmed = job.EndConfirmed;
                double? fraction = Progress(job);
                view.Percent = fraction.HasValue ? (double?)Math.Min(99.9, fraction.Value * 100) : null;

                if (job.Phase == PrintJobPhase.Completed && job.CompletionConfirmed)
                {
                    view.Percent = 100; view.Remaining = TimeSpan.Zero; view.Status = "Completed";
                    view.CompletionConfirmed = true; view.EstimateNote = "Printer confirmed that the print finished.";
                    return view;
                }
                if (job.Phase == PrintJobPhase.Canceled || job.Phase == PrintJobPhase.Interrupted)
                {
                    view.Status = job.Phase == PrintJobPhase.Canceled ? "Canceled" : "Print connection interrupted";
                    view.EstimateNote = job.Phase == PrintJobPhase.Canceled ? "Print canceled; completion was not recorded." : "Printer completion is unconfirmed.";
                    if (elapsedObserved) view.EstimateNote = "Elapsed is observed time since connection. " + view.EstimateNote;
                    return view;
                }
                if (job.Phase == PrintJobPhase.Paused)
                {
                    view.Status = "Paused";
                    if (lastRemainingSeconds.HasValue) view.Remaining = Duration(lastRemainingSeconds.Value);
                    view.EstimateNote = "Timer paused; the finish estimate updates when printing resumes.";
                    if (elapsedObserved) view.EstimateNote = "Elapsed is observed time since connection. " + view.EstimateNote;
                    return view;
                }
                if (job.Phase == PrintJobPhase.Finishing || (job.Phase == PrintJobPhase.Printing && fraction >= 1))
                {
                    view.Phase = PrintJobPhase.Finishing; view.Percent = 99.9; view.Status = "Finishing on printer";
                    view.EstimateNote = "Waiting for the printer to confirm that all moves have finished.";
                    return view;
                }
                if (job.Phase == PrintJobPhase.Starting)
                {
                    view.Status = "Preparing printer";
                    view.EstimateNote = "Warming up and preparing. Timing improves after printing starts.";
                    return view;
                }

                view.Status = job.Source == PrintJobSource.StorageCard ? "Printing from SD card" : "Printing";
                UpdateRateBaseline();
                string note;
                double? remaining = EstimateRemaining(fraction, out note);
                if (remaining.HasValue)
                {
                    lastRemainingSeconds = remaining;
                    view.Remaining = Duration(remaining.Value);
                    try { view.EstimatedFinishLocal = now.AddSeconds(remaining.Value).ToLocalTime(); }
                    catch (ArgumentOutOfRangeException) { view.EstimatedFinishLocal = null; }
                }
                view.EstimateNote = note;
                if (elapsedObserved) view.EstimateNote = "Elapsed is observed time since connection. " + view.EstimateNote;
                return view;
            }
        }

        private void Advance(DateTime now)
        {
            if (job == null) { lastUtc = now; return; }
            double seconds = Math.Max(0, (now - lastUtc).TotalSeconds);
            if (job.Phase == PrintJobPhase.Starting || job.Phase == PrintJobPhase.Printing || job.Phase == PrintJobPhase.Finishing)
                activeSeconds = Math.Min(366 * 24 * 3600, activeSeconds + seconds);
            if (job.Phase == PrintJobPhase.Printing)
                printingSeconds = Math.Min(366 * 24 * 3600, printingSeconds + seconds);
            if (now > lastUtc) lastUtc = now;
        }

        private void TryBindTiming()
        {
            if (jobTiming != null || selectedTiming == null || job == null) return;
            string name = BaseName(job.Name);
            if (job.Source == PrintJobSource.Usb && job.TotalUnits > 0 && job.TotalUnits != selectedTiming.TotalCommands) return;
            if (name.Length > 0 && String.Equals(name, selectedTiming.FileName, StringComparison.OrdinalIgnoreCase))
            {
                jobTiming = selectedTiming;
                // Start fresh if a file was associated after observation had already begun.
                rateStarted = false;
                lastRemainingSeconds = null;
            }
        }

        private void UpdateRateBaseline()
        {
            if (job == null || job.Phase != PrintJobPhase.Printing) return;
            double? fraction = Progress(job);
            if (!fraction.HasValue) return;
            bool firstObjectReady = job.Source != PrintJobSource.Usb || jobTiming == null || !jobTiming.FirstObjectCommand.HasValue || job.CompletedUnits >= jobTiming.FirstObjectCommand.Value;
            if (!firstObjectReady) return;
            if (!rateStarted || fraction.Value < rateStartProgress - .000001)
            {
                rateStarted = true; rateStartProgress = fraction.Value; rateStartPrintingSeconds = printingSeconds;
                rateStartEstimatedSeconds = job.Source == PrintJobSource.Usb && jobTiming != null ? jobTiming.GetEstimatedElapsed(job.CompletedUnits) : null;
                lastRemainingSeconds = null;
            }
        }

        private double? EstimateRemaining(double? fraction, out string note)
        {
            note = "Learning the print pace; a finish estimate appears after enough progress.";
            if (!fraction.HasValue || !rateStarted) return null;
            double elapsed = printingSeconds - rateStartPrintingSeconds;
            double progress = fraction.Value - rateStartProgress;
            if (elapsed < 60 || progress < .02) return null;
            double remain;
            if (job.Source == PrintJobSource.Usb && jobTiming != null && jobTiming.EstimatedSeconds.HasValue)
            {
                double? expectedNow = jobTiming.GetEstimatedElapsed(job.CompletedUnits);
                if (!expectedNow.HasValue || !rateStartEstimatedSeconds.HasValue) return null;
                double expectedElapsed = expectedNow.Value - rateStartEstimatedSeconds.Value;
                if (expectedElapsed <= 0) return null;
                double observedScale = Clamp(elapsed / expectedElapsed, .25, 4);
                double influence = Clamp(elapsed / 600, .2, .75);
                double scale = 1 + (observedScale - 1) * influence;
                remain = Math.Max(1, jobTiming.EstimatedSeconds.Value - expectedNow.Value) * scale;
                note = jobTiming.HasTimelineAnchors ? "Approximate finish, using slicer layer timing and the observed printing pace." : "Approximate finish, using the slicer estimate and observed progress.";
            }
            else
            {
                // Joined SD jobs use progress gained since joining, never assume the observed elapsed is the whole job.
                remain = elapsed * Math.Max(0, 1 - fraction.Value) / progress;
                note = "Approximate finish based on progress observed since connection.";
            }
            if (Double.IsNaN(remain) || Double.IsInfinity(remain) || remain < 0 || remain > 366 * 24 * 3600) return null;
            return Math.Max(1, remain);
        }

        private bool IsNewJob(PrintJobSnapshot next)
        {
            if (job == null) return true;
            if (!String.IsNullOrEmpty(next.SessionId) || !String.IsNullOrEmpty(job.SessionId))
                return !String.Equals(next.SessionId, job.SessionId, StringComparison.Ordinal);
            if (next.Source != job.Source || !String.Equals(next.Name, job.Name, StringComparison.OrdinalIgnoreCase) || next.StartedAtUtc != job.StartedAtUtc) return true;
            return (next.Phase == PrintJobPhase.Starting || next.Phase == PrintJobPhase.Printing) &&
                (job.Phase == PrintJobPhase.Idle || job.Phase == PrintJobPhase.Completed || job.Phase == PrintJobPhase.Canceled || job.Phase == PrintJobPhase.Interrupted);
        }

        private static double? Progress(PrintJobSnapshot value)
        {
            if (value.TotalUnits > 0 && value.CompletedUnits >= 0) return Clamp((double)value.CompletedUnits / value.TotalUnits, 0, 1);
            if (!Double.IsNaN(value.ProgressFraction) && !Double.IsInfinity(value.ProgressFraction) && value.ProgressFraction >= 0 && value.ProgressFraction <= 1) return value.ProgressFraction;
            return null;
        }

        private static PrintJobSnapshot Copy(PrintJobSnapshot s)
        {
            return new PrintJobSnapshot { SessionId = s.SessionId, Name = s.Name, Message = s.Message, Source = s.Source, Phase = s.Phase,
                CompletedUnits = s.CompletedUnits, TotalUnits = s.TotalUnits, ProgressFraction = s.ProgressFraction,
                StartedAtUtc = s.StartedAtUtc, StartTimeKnown = s.StartTimeKnown, CompletionConfirmed = s.CompletionConfirmed, EndConfirmed = s.EndConfirmed };
        }

        private DateTime NowUtc() { return ToUtc(clock()); }
        private static DateTime ToUtc(DateTime date) { return date.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : date.ToUniversalTime(); }
        private static string BaseName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return "";
            string normalized = name.Trim().Replace('\\', '/');
            int separator = normalized.LastIndexOf('/');
            return separator >= 0 ? normalized.Substring(separator + 1) : normalized;
        }
        private static TimeSpan Duration(double seconds) { return TimeSpan.FromSeconds(Clamp(seconds, 0, 366 * 24 * 3600)); }
        private static double Clamp(double value, double minimum, double maximum) { return Math.Max(minimum, Math.Min(maximum, value)); }
    }
}
