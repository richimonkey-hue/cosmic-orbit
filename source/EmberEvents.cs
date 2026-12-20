using System;

namespace PrintDesk
{
    internal sealed class EmberEvents
    {
        private readonly Heater nozzle = new Heater(5, 250);
        private readonly Heater bed = new Heater(3, 100);
        private string observedSession;

        public double Heat { get { return Math.Max(nozzle.Glow, 0.8 * bed.Glow); } }

        public bool ObserveTemperature(TemperatureUpdate reading)
        {
            bool nozzleStarted = nozzle.Observe(reading.Nozzle, reading.NozzleTarget);
            bool bedStarted = bed.Observe(reading.Bed, reading.BedTarget);
            return nozzleStarted || bedStarted;
        }

        public void ResetTemperature()
        {
            nozzle.Reset();
            bed.Reset();
        }

        public bool ObserveJob(PrintJobSnapshot job)
        {
            if (job == null || job.Source == PrintJobSource.None || String.IsNullOrEmpty(job.SessionId))
                return false;

            switch (job.Phase)
            {
                case PrintJobPhase.Starting:
                case PrintJobPhase.Printing:
                case PrintJobPhase.Paused:
                case PrintJobPhase.Finishing:
                    observedSession = job.SessionId;
                    break;
                case PrintJobPhase.Canceled:
                    if (observedSession == job.SessionId) observedSession = null;
                    break;
                case PrintJobPhase.Completed:
                    if (observedSession != job.SessionId || !job.EndConfirmed || !job.CompletionConfirmed)
                        return false;
                    observedSession = null;
                    return true;
            }
            // An interrupted SD job can still receive a definitive completion from firmware.
            return false;
        }

        private sealed class Heater
        {
            private readonly double threshold, hot;
            private double target, measured = Double.NaN;
            private bool announced;

            public Heater(double threshold, double hot)
            {
                this.threshold = threshold;
                this.hot = hot;
            }

            public double Glow
            {
                get { return Double.IsNaN(measured) ? 0 : Math.Max(0, Math.Min(1, (measured - 24) / (hot - 24))); }
            }

            public bool Observe(double current, double reportedTarget)
            {
                if (Finite(current)) measured = current;
                if (Finite(reportedTarget))
                {
                    if (reportedTarget <= 0 || reportedTarget - target >= threshold)
                        announced = false;
                    target = reportedTarget;
                }

                if (announced || target <= 0 || !Finite(current)) return false;
                announced = true;
                return target - current >= threshold;
            }

            public void Reset()
            {
                measured = Double.NaN;
                target = 0;
                announced = false;
            }

            private static bool Finite(double value)
            {
                return !Double.IsNaN(value) && !Double.IsInfinity(value);
            }
        }
    }
}
