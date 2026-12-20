using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PrintDesk
{
    // Pure eligibility policy. Returning true never sends a printer command.
    // The caller must recheck the live transport/session before requesting Pause.
    public sealed class VisionAutoPausePolicy
    {
        private readonly object gate = new object();
        private readonly Func<DateTime> clock;
        private readonly HashSet<string> retiredSessions = new HashSet<string>(StringComparer.Ordinal);
        private string sessionId;
        private PrintJobSource source;
        private PrintJobPhase phase;
        private bool terminal, requested, enabled, clockSeen;
        private DateTime lastClock;
        private DateTime? printingSince, lastCapture;

        public VisionAutoPausePolicy(Func<DateTime> utcClock = null)
        {
            if (utcClock != null) clock = utcClock;
            else
            {
                // Wall-clock adjustments cannot accelerate the real default warmup.
                DateTime origin = DateTime.UtcNow;
                var elapsed = Stopwatch.StartNew();
                clock = delegate { return origin + elapsed.Elapsed; };
            }
        }
        public bool Enabled
        {
            get { lock (gate) return enabled; }
            set
            {
                lock (gate)
                {
                    if (enabled == value) return;
                    enabled = value; printingSince = null; lastCapture = null;
                    // Toggling the checkbox does not clear an already issued request
                    // for the same uninterrupted Printing window.
                }
            }
        }
        public void ObserveJob(PrintJobSnapshot job)
        {
            lock (gate)
            {
                DateTime now; bool validClock = ReadClock(out now);
                Observe(job, validClock ? (DateTime?)now : null);
            }
        }
        public bool ShouldPause(VisionDetection detection, PrintJobSnapshot current)
        {
            lock (gate)
            {
                DateTime now; bool validClock = ReadClock(out now);
                if (!Observe(current, validClock ? (DateTime?)now : null) || !validClock || !enabled || requested || !printingSince.HasValue)
                    return false;
                if (detection == null || Double.IsNaN(detection.Score) || Double.IsInfinity(detection.Score) || detection.Score < .75 || detection.Score > 1 || detection.ConsecutiveFailures < 3)
                    return false;
                DateTime captured = detection.TimestampUtc;
                if (captured.Kind != DateTimeKind.Utc || captured > now || captured < printingSince.Value || (now - captured).TotalSeconds > 15)
                    return false;
                // A cached result cannot become actionable merely because time or
                // a UI state update passed. A fresh analyzed frame is required.
                if (lastCapture.HasValue && captured <= lastCapture.Value) return false;
                lastCapture = captured;
                if ((now - printingSince.Value).TotalSeconds < 30) return false;
                requested = true;
                return true;
            }
        }
        private bool ReadClock(out DateTime now)
        {
            now = clock();
            if (now.Kind != DateTimeKind.Utc)
            {
                printingSince = null; lastCapture = null; return false;
            }
            if (clockSeen && now < lastClock)
            {
                lastClock = now; printingSince = null; lastCapture = null;
                return false;
            }
            lastClock = now; clockSeen = true; return true;
        }
        private bool Observe(PrintJobSnapshot job, DateTime? now)
        {
            if (job == null || String.IsNullOrWhiteSpace(job.SessionId) || job.Source == PrintJobSource.None)
            {
                if (!String.IsNullOrEmpty(sessionId)) retiredSessions.Add(sessionId);
                sessionId = null; printingSince = lastCapture = null; terminal = true;
                return false;
            }
            if (retiredSessions.Contains(job.SessionId)) return false;
            bool changedSession = !String.Equals(sessionId, job.SessionId, StringComparison.Ordinal);
            if (changedSession)
            {
                if (!String.IsNullOrEmpty(sessionId)) retiredSessions.Add(sessionId);
                sessionId = job.SessionId; source = job.Source; phase = job.Phase;
                terminal = IsTerminal(job.Phase); requested = false; printingSince = lastCapture = null;
            }
            else
            {
                if (source != job.Source) terminal = true;
                if (phase != job.Phase)
                {
                    if (phase == PrintJobPhase.Paused && job.Phase == PrintJobPhase.Printing)
                    {
                        requested = false; printingSince = lastCapture = null;
                    }
                    if (job.Phase != PrintJobPhase.Printing) printingSince = lastCapture = null;
                    phase = job.Phase;
                }
                if (IsTerminal(job.Phase)) terminal = true;
            }
            if (job.EndConfirmed || job.CompletionConfirmed) terminal = true;
            bool eligible = !terminal && source == PrintJobSource.Usb && job.Phase == PrintJobPhase.Printing;
            if (job.StartTimeKnown && (!job.StartedAtUtc.HasValue || job.StartedAtUtc.Value.Kind != DateTimeKind.Utc || (now.HasValue && job.StartedAtUtc.Value > now.Value)))
                eligible = false;
            if (!eligible) { printingSince = lastCapture = null; return false; }
            if (enabled && now.HasValue && !printingSince.HasValue) printingSince = now.Value;
            return true;
        }
        private static bool IsTerminal(PrintJobPhase phase)
        {
            return phase == PrintJobPhase.Finishing || phase == PrintJobPhase.Completed || phase == PrintJobPhase.Canceled || phase == PrintJobPhase.Interrupted;
        }
    }
}
