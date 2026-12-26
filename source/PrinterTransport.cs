// Marlin transport. Automatic discovery uses a stricter model check than manual connections.
// https://marlinfw.org/docs/features/host_interface.html
// https://marlinfw.org/docs/gcode/M112.html
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PrintDesk
{
    public enum PrintJobSource { None, Usb, StorageCard }
    public enum PrintJobPhase { Idle, Starting, Printing, Paused, Finishing, Completed, Canceled, Interrupted }
    public sealed class PrintJobSnapshot
    {
        public string SessionId, Name, Message;
        public PrintJobSource Source;
        public PrintJobPhase Phase;
        public long CompletedUnits, TotalUnits;
        public double ProgressFraction;
        public DateTime? StartedAtUtc;
        public bool StartTimeKnown;
        public bool CompletionConfirmed;
        public bool EndConfirmed;
    }

    public sealed class TemperatureUpdate
    {
        public double Nozzle = Double.NaN;
        public double NozzleTarget = Double.NaN;
        public double Bed = Double.NaN;
        public double BedTarget = Double.NaN;
    }

    // Injection keeps protocol tests entirely separate from real hardware.
    public interface IPrinterLineChannel : IDisposable
    {
        void Open();
        void Close();
        void WriteLine(string line);
        string ReadLine(); // Throw TimeoutException when no complete line is available.
    }

    internal sealed class SerialPrinterLineChannel : IPrinterLineChannel
    {
        private readonly SerialPort port;
        public SerialPrinterLineChannel(string name, int baud)
        {
            port = new SerialPort(name, baud, Parity.None, 8, StopBits.One);
            port.Encoding = Encoding.ASCII;
            port.NewLine = "\n";
            port.ReadTimeout = 100;
            port.WriteTimeout = 1000;
            port.Handshake = Handshake.None;
            port.DtrEnable = false;
            port.RtsEnable = false;
        }
        public void Open() { port.Open(); }
        public void Close() { if (port.IsOpen) port.Close(); }
        public void WriteLine(string line) { port.WriteLine(line); }
        public string ReadLine() { return port.ReadLine(); }
        public void Dispose() { port.Dispose(); }
    }

    public sealed class PrinterTransport : IDisposable
    {
        private enum Kind { Identify, InitialTemperature, Poll, CardStatus, CardFile, Control, Reset, File, Finish, CancelLast }
        private sealed class Command
        {
            public string Code;
            public Kind Kind;
            public string Wire;
            public int Number = -1;
            public int FileIndex = -1;
            public int Resends;
            public bool RecoveryLiftComplete, RecoveryReturnComplete, ResumeAfterRecovery;
        }

        private readonly object gate = new object();
        private readonly Func<string, int, IPrinterLineChannel> channelFactory;
        private readonly Func<DateTime> clock;
        private readonly Queue<Command> controls = new Queue<Command>();
        private readonly ConcurrentQueue<Action> notifications = new ConcurrentQueue<Action>();
        private IPrinterLineChannel channel;
        private Thread worker;
        private Command pending;
        private List<string> file = new List<string>();
        private bool running, connected, connecting, printing, paused, canceling, disposed;
        private bool axesRelative;
        private int clogRecoveryStage;
        private double clogRecoveryLift;
        private bool numbered, firmwareIdentified, firmwareSupported, resendQueued, finishQueued, resetPending;
        private bool cardPrinting, cardStatusKnown, cardReportSeen, cardFileSeen, cardReportedPrinting, cardFileOpen;
        private bool idleActionPending, jobPreflight, fileTransmissionStarted;
        private int nextNumber = 1, nextFile, acknowledgedFile;
        private double? probeOffset;
        public double? ProbeOffset { get { lock(gate) return connected ? probeOffset : null; } }
        private string status = "Not connected";
        private DateTime lastResponse, lastPoll, lastCardPoll, resendAfter;
        private PrintJobSnapshot currentJob = new PrintJobSnapshot { SessionId = "", Name = "", Message = "No observed print job", Source = PrintJobSource.None, Phase = PrintJobPhase.Idle };
        private long cardCompletedBytes, cardTotalBytes, inputSequence, cardCycleSequence, sdCompletionSequence;
        private string cardJobName = "";
        private bool cardPositionSeen, allowSdCompletionUpgrade;
        private DateTime sdCompletionUpgradeUntil, lastJobNotice;

        public event Action<string> Log;
        public event Action StateChanged;
        public event Action<TemperatureUpdate> Temperatures;
        public event Action<double> Progress;
        public event Action<PrintJobSnapshot> JobUpdated;

        public PrinterTransport() : this(delegate(string name, int baud)
        { return new SerialPrinterLineChannel(name, baud); }) { }

        public PrinterTransport(Func<string, int, IPrinterLineChannel> factory)
            : this(factory, delegate { return DateTime.UtcNow; }) { }

        // Injectable UTC clock lets protocol/lifecycle tests advance polling and
        // timeout boundaries without touching a COM port or waiting in real time.
        public PrinterTransport(Func<string, int, IPrinterLineChannel> factory, Func<DateTime> utcNow)
        {
            if (factory == null) throw new ArgumentNullException("factory");
            if (utcNow == null) throw new ArgumentNullException("utcNow");
            channelFactory = factory;
            clock = utcNow;
        }
        private DateTime UtcNow { get { return clock(); } }

        public bool Connected { get { lock (gate) return connected; } }
        public bool Connecting { get { lock (gate) return connecting; } }
        public bool Printing { get { lock (gate) return printing; } }
        public bool Paused { get { lock (gate) return paused; } }
        public bool ClogRecoveryActive { get { lock (gate) return clogRecoveryStage != 0; } }
        public bool ClogRecoveryLifted { get { lock (gate) return clogRecoveryStage == 2; } }
        public bool ClogRecoveryMoving { get { lock (gate) return clogRecoveryStage == 1 || clogRecoveryStage == 3; } }
        // Includes paused/open SD jobs, because M27 C checks the open file as well.
        public bool CardPrinting { get { lock (gate) return cardPrinting; } }
        public bool CardStatusKnown { get { lock (gate) return cardStatusKnown; } }
        public bool Busy { get { lock (gate) return connecting || printing || cardPrinting || (connected && !cardStatusKnown) || (pending != null && pending.Kind != Kind.Poll) || controls.Count != 0; } }
        public string Status { get { lock (gate) return status; } }
        public PrintJobSnapshot CurrentJob { get { lock (gate) return CopyJob(currentJob); } }

        private static PrintJobSnapshot CopyJob(PrintJobSnapshot job)
        {
            return new PrintJobSnapshot { SessionId = job.SessionId, Name = job.Name, Message = job.Message,
                Source = job.Source, Phase = job.Phase, CompletedUnits = job.CompletedUnits, TotalUnits = job.TotalUnits,
                ProgressFraction = job.ProgressFraction, StartedAtUtc = job.StartedAtUtc, StartTimeKnown = job.StartTimeKnown,
                CompletionConfirmed = job.CompletionConfirmed, EndConfirmed = job.EndConfirmed };
        }
        private static bool IsJobActive(PrintJobSnapshot job)
        {
            return job.Phase == PrintJobPhase.Starting || job.Phase == PrintJobPhase.Printing ||
                job.Phase == PrintJobPhase.Paused || job.Phase == PrintJobPhase.Finishing;
        }
        private void QueueJob(bool force)
        {
            // Always update CurrentJob, but coalesce high-rate command acknowledgements
            // so a long USB print cannot flood the desktop dispatcher.
            DateTime now = UtcNow;
            if (!force && (now - lastJobNotice).TotalMilliseconds < 100) return;
            lastJobNotice = now;
            PrintJobSnapshot snapshot = CopyJob(currentJob);
            notifications.Enqueue(delegate { Action<PrintJobSnapshot> h = JobUpdated; if (h != null) h(snapshot); });
        }
        private void BeginJob(PrintJobSource source, string name, PrintJobPhase phase, long completed, long total, string message)
        {
            allowSdCompletionUpgrade = false;
            currentJob = new PrintJobSnapshot { SessionId = Guid.NewGuid().ToString("N"), Name = name ?? "", Source = source,
                Phase = phase, CompletedUnits = Math.Max(0, completed), TotalUnits = Math.Max(0, total), Message = message,
                StartedAtUtc = source == PrintJobSource.Usb ? (DateTime?)UtcNow : null,
                StartTimeKnown = source == PrintJobSource.Usb };
            currentJob.ProgressFraction = total > 0 ? Math.Max(0, Math.Min(1, (double)completed / total)) : 0;
            QueueJob(true);
        }
        private void SetJobPhase(PrintJobPhase phase, string message)
        {
            if (!IsJobActive(currentJob)) return;
            bool changed = currentJob.Phase != phase || currentJob.Message != message;
            currentJob.Phase = phase; currentJob.Message = message;
            if (changed) QueueJob(true);
        }
        private void EndJob(PrintJobPhase phase, string message, bool completionConfirmed, bool endConfirmed, bool allowUpgrade)
        {
            bool upgrade = phase == PrintJobPhase.Completed && allowSdCompletionUpgrade &&
                currentJob.Source == PrintJobSource.StorageCard && currentJob.Phase == PrintJobPhase.Interrupted &&
                UtcNow <= sdCompletionUpgradeUntil;
            if (!IsJobActive(currentJob) && !upgrade) return;
            currentJob.Phase = phase; currentJob.Message = message;
            currentJob.CompletionConfirmed = completionConfirmed;
            currentJob.EndConfirmed = endConfirmed;
            if (completionConfirmed)
            {
                if (currentJob.TotalUnits > 0) currentJob.CompletedUnits = currentJob.TotalUnits;
                currentJob.ProgressFraction = 1;
            }
            allowSdCompletionUpgrade = allowUpgrade;
            if (allowUpgrade) sdCompletionUpgradeUntil = UtcNow.AddSeconds(30);
            QueueJob(true);
        }
        private void InterruptJob(string message)
        {
            // Connection loss, reset and M112 requests do not prove a physical end.
            allowSdCompletionUpgrade = false;
            EndJob(PrintJobPhase.Interrupted, message, false, false, false);
        }
        private void ObserveCardJob()
        {
            // Only called after a recognized M27 + M27 C pair has acknowledged.
            // Unknown/incomplete polls never become job-end evidence.
            if (cardReportedPrinting && !cardFileOpen) return; // File closed between the two read-only queries.
            bool present = cardReportedPrinting || cardFileOpen;
            if (!present)
            {
                if (currentJob.Source == PrintJobSource.StorageCard && IsJobActive(currentJob))
                    EndJob(PrintJobPhase.Interrupted, "SD job is no longer open; successful completion was not confirmed", false, true, true);
                return;
            }
            // An old in-flight status pair must not resurrect a job which just
            // emitted its explicit firmware completion message.
            if (currentJob.Source == PrintJobSource.StorageCard && currentJob.Phase == PrintJobPhase.Completed &&
                cardCycleSequence <= sdCompletionSequence) return;
            string name = cardFileOpen ? cardJobName : "SD-card print (filename unavailable)";
            PrintJobPhase phase = cardReportedPrinting ? PrintJobPhase.Printing : PrintJobPhase.Paused;
            bool same = currentJob.Source == PrintJobSource.StorageCard && IsJobActive(currentJob) &&
                String.Equals(currentJob.Name, name, StringComparison.OrdinalIgnoreCase);
            bool restarted = same && cardPositionSeen &&
                ((currentJob.TotalUnits > 0 && cardTotalBytes > 0 && currentJob.TotalUnits != cardTotalBytes) ||
                cardCompletedBytes < currentJob.CompletedUnits);
            if (!same || restarted)
            {
                if (IsJobActive(currentJob))
                    EndJob(PrintJobPhase.Interrupted, "Observed print job changed or restarted", false, true, false);
                BeginJob(PrintJobSource.StorageCard, name, phase,
                    cardPositionSeen ? cardCompletedBytes : 0, cardPositionSeen ? cardTotalBytes : 0,
                    cardReportedPrinting ? "SD print observed; original start time is unknown" : "SD file is open or paused; original start time is unknown");
                return;
            }
            bool changed = currentJob.Phase != phase;
            if (cardPositionSeen)
            {
                changed |= currentJob.CompletedUnits != cardCompletedBytes || currentJob.TotalUnits != cardTotalBytes;
                currentJob.CompletedUnits = cardCompletedBytes; currentJob.TotalUnits = cardTotalBytes;
                currentJob.ProgressFraction = cardTotalBytes > 0 ? Math.Max(0, Math.Min(1, (double)cardCompletedBytes / cardTotalBytes)) : 0;
            }
            currentJob.Phase = phase;
            currentJob.Message = cardReportedPrinting ? "Printing from SD card; progress is file bytes" : "SD file is open or paused; this is not a completed job";
            if (changed) QueueJob(true);
        }

        // Events may run on a worker thread. A UI subscriber should use BeginInvoke.
        private void QueueLog(string text)
        {
            notifications.Enqueue(delegate { Action<string> h = Log; if (h != null) h(text); });
        }
        private void QueueState()
        {
            notifications.Enqueue(delegate { Action h = StateChanged; if (h != null) h(); });
        }
        private void SetStatus(string value)
        {
            status = value;
            QueueState();
        }
        private void QueueProgress(double value)
        {
            value = Math.Max(0, Math.Min(1, value));
            notifications.Enqueue(delegate { Action<double> h = Progress; if (h != null) h(value); });
        }
        private void Publish()
        {
            Action action;
            while (notifications.TryDequeue(out action))
            {
                try { action(); }
                catch { /* A UI callback must not stop transport flow control. */ }
            }
        }
        private void RequireReady()
        {
            if (disposed) throw new ObjectDisposedException("PrinterTransport");
            if (!connected || !running) throw new InvalidOperationException("Connect to the printer and wait for its firmware check first.");
        }
        private void RequireIdle()
        {
            RequireReady();
            if (printing || canceling) throw new InvalidOperationException("This control is unavailable while a print is active.");
            if (cardPrinting) throw new InvalidOperationException("An active or paused SD-card job was detected. Finish or cancel it on the printer before using these controls.");
            if (!cardStatusKnown) throw new InvalidOperationException("The printer's SD-card state has not been verified. Live controls remain disabled.");
            if (controls.Count > 0 || (pending != null && pending.Kind != Kind.Poll))
                throw new InvalidOperationException("Wait for the current printer control or SD-card check to finish first.");
        }
        private void Enqueue(string code, Kind kind)
        {
            controls.Enqueue(new Command { Code = code, Kind = kind });
        }
        private void QueueCardCheck()
        {
            Enqueue("M27", Kind.CardStatus);
            Enqueue("M27 C", Kind.CardFile);
        }
        private string ReadyStatus()
        {
            return cardPrinting ? "SD card print detected — live temperatures only"
                : cardStatusKnown ? "Ready — USB connection verified"
                : "SD card state unknown — live temperatures only";
        }

        private bool requireEnder, holdReconnect, rejectedUsb;
        private DateTime identifyAfter, handshakeDeadline;
        public bool HoldReconnect {get {lock(gate)return holdReconnect;}}
        public bool RejectedUsb {get {lock(gate)return rejectedUsb;}}
        internal static bool EnderName(string line)
        {
            return Regex.IsMatch(line??"", @"\bEnder[-_ ]*3[-_ ]*V3[-_ ]*SE\b",RegexOptions.IgnoreCase);
        }
        public void Connect(string port, int baud) { ConnectCore(port,baud,false); }
        public void ConnectEnder(string port) { ConnectCore(port,115200,true); }
        private void ConnectCore(string port, int baud,bool automatic)
        {
            if (String.IsNullOrWhiteSpace(port)) throw new ArgumentException("Choose a COM port.");
            if (baud < 9600 || baud > 1000000) throw new ArgumentOutOfRangeException("baud");
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("PrinterTransport");
                if (running || (worker != null && worker.IsAlive)) throw new InvalidOperationException("A printer connection is already open or closing.");
                IPrinterLineChannel fresh = channelFactory(port, baud);
                try { fresh.Open(); }
                catch { fresh.Dispose(); throw; }
                channel = fresh;
                requireEnder=automatic;
                holdReconnect=rejectedUsb=false;
                identifyAfter=UtcNow.AddMilliseconds(automatic?1450:0);
                handshakeDeadline=UtcNow.AddSeconds(27);
                controls.Clear(); pending = null; probeOffset=null;
                file.Clear(); nextFile = acknowledgedFile = 0;
                running = connecting = true;
                connected = printing = paused = canceling = false;
                axesRelative = false; clogRecoveryStage = 0; clogRecoveryLift = 0;
                firmwareIdentified = firmwareSupported = numbered = resendQueued = finishQueued = resetPending = false;
                cardPrinting = cardStatusKnown = cardReportSeen = cardFileSeen = cardReportedPrinting = cardFileOpen = false;
                idleActionPending = jobPreflight = fileTransmissionStarted = false;
                cardPositionSeen = allowSdCompletionUpgrade = false;
                cardCompletedBytes = cardTotalBytes = inputSequence = cardCycleSequence = sdCompletionSequence = 0;
                cardJobName = "";
                nextNumber = 1;
                lastResponse = lastPoll = lastCardPoll = UtcNow;
                Enqueue("M115", Kind.Identify);
                Enqueue("M105", Kind.InitialTemperature);
                QueueCardCheck();
                QueueLog("Opened " + port + " at " + baud.ToString(CultureInfo.InvariantCulture) + ". Checking firmware; no motion or heating commands are sent.");
                SetStatus("Checking printer firmware…");
                worker = new Thread(new ThreadStart(delegate { Run(fresh); }));
                worker.IsBackground = true;
                worker.Name = "Cosmic Orbit serial host";
                worker.Start();
            }
            Publish();
        }

        public void Disconnect()
        {
            Thread thread;
            lock (gate)
            {
                if (printing || canceling) throw new InvalidOperationException("Cancel the print and wait for it to stop before disconnecting.");
                InterruptJob("Connection closed; the printer's physical job state is no longer observed");
                running = connected = connecting = false;
                clogRecoveryStage = 0; clogRecoveryLift = 0;
                cardPrinting = cardStatusKnown = false;
                controls.Clear(); pending = null; probeOffset=null;
                thread = worker;
                SetStatus("Not connected");
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(1500);
            Publish();
        }

        private static List<string> ReadPrintFile(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Choose a G-code file first.", path);
            List<string> lines = new List<string>();
            int inputLine = 0;
            foreach (string raw in File.ReadLines(path))
            {
                inputLine++;
                string code = raw;
                int comment = code.IndexOf(';');
                if (comment >= 0) code = code.Substring(0, comment);
                code = Regex.Replace(code, @"\([^)]*\)", "").Trim();
                if (code.Length == 0 || code == "%") continue;
                code = Regex.Replace(code, @"^N\d+\s*", "", RegexOptions.IgnoreCase);
                code = Regex.Replace(code, @"\*\d+\s*$", "").Trim();
                // Leave room for stock Marlin's line-number/checksum envelope.
                if (code.Length > 78) throw new InvalidDataException("G-code line " + inputLine + " is too long for the stock serial command buffer. Re-slice or shorten that line.");
                for (int i = 0; i < code.Length; i++)
                    if (code[i] < 32 || code[i] > 126) throw new InvalidDataException("G-code line " + inputLine + " contains non-ASCII control text. Export standard Marlin G-code.");
                Match command = Regex.Match(code, @"^([GM])\s*(\d+)", RegexOptions.IgnoreCase);
                if (!command.Success) throw new InvalidDataException("Unsupported G-code on line " + inputLine + ". Export a standard Marlin print file.");
                int number = Int32.Parse(command.Groups[2].Value, CultureInfo.InvariantCulture);
                if (command.Groups[1].Value.Equals("M", StringComparison.OrdinalIgnoreCase))
                {
                    if (number == 21 || number == 22 || number == 23 || number == 24 || number == 25 || number == 26 ||
                        number == 28 || number == 29 || number == 30 || number == 32 || number == 110 || number == 112 ||
                        number == 303 || number == 500 || number == 502 || number == 524 || number == 928 || number == 997 || number == 999)
                        throw new InvalidDataException("G-code line " + inputLine + " contains a storage, firmware, or stop command that is not accepted in a streamed print.");
                    if (number == 104 || number == 109 || number == 140 || number == 190)
                    {
                        // Accept ordinary single-tool temperature instructions, not
                        // autotemp parameters, NaN, or ambiguous exponent notation.
                        if (!Regex.IsMatch(code, @"^M\s*(?:104|109|140|190)(?:\s*[TSR]\s*[-+]?(?:\d+(?:\.\d*)?|\.\d+))*\s*$", RegexOptions.IgnoreCase))
                            throw new InvalidDataException("G-code line " + inputLine + " uses an unsupported heater instruction. Export ordinary single-tool Marlin temperature commands.");
                        int limit = number == 104 || number == 109 ? 260 : 100;
                        foreach (Match target in Regex.Matches(code, @"[SR]\s*([-+]?(?:\d+(?:\.\d*)?|\.\d+))", RegexOptions.IgnoreCase))
                        {
                            double temperature = Double.Parse(target.Groups[1].Value, CultureInfo.InvariantCulture);
                            if (temperature < 0 || temperature > limit)
                                throw new InvalidDataException("G-code line " + inputLine + " exceeds the Ender 3 V3 SE temperature limit (" + limit + " °C).");
                        }
                        foreach (Match tool in Regex.Matches(code, @"T\s*([-+]?(?:\d+(?:\.\d*)?|\.\d+))", RegexOptions.IgnoreCase))
                            if (Double.Parse(tool.Groups[1].Value, CultureInfo.InvariantCulture) != 0)
                                throw new InvalidDataException("G-code line " + inputLine + " targets another extruder. The Ender 3 V3 SE has one tool (T0).");
                    }
                }
                lines.Add(code);
            }
            if (lines.Count == 0) throw new InvalidDataException("This file contains no printable G-code commands.");
            return lines;
        }

        public void StartPrint(string gcodePath)
        {
            List<string> validated = ReadPrintFile(gcodePath);
            lock (gate)
            {
                RequireIdle();
                if (controls.Count > 0 || (pending != null && pending.Kind != Kind.Poll))
                    throw new InvalidOperationException("Wait for the current printer control to finish first.");
                file = validated;
                nextFile = acknowledgedFile = 0;
                axesRelative = false; clogRecoveryStage = 0; clogRecoveryLift = 0;
                printing = true; paused = canceling = finishQueued = false;
                resetPending = jobPreflight = true;
                fileTransmissionStarted = false;
                QueueCardCheck();
                Enqueue("M110 N0", Kind.Reset);
                BeginJob(PrintJobSource.Usb, Path.GetFileName(gcodePath), PrintJobPhase.Starting, 0, file.Count,
                    "Checking SD-card ownership before sending the USB print");
                QueueProgress(0);
                QueueLog("Streaming " + Path.GetFileName(gcodePath) + " (" + file.Count + " commands). Keep this PC awake and the USB cable connected.");
                SetStatus("Checking SD card before USB print");
            }
            Publish();
        }

        public void Pause()
        {
            lock (gate)
            {
                RequireReady();
                if (!printing || canceling) throw new InvalidOperationException("There is no active print to pause.");
                paused = true;
                SetJobPhase(PrintJobPhase.Paused, "USB file feed paused; buffered motion may continue and the head is not parked");
                QueueLog("File feed paused. The printer may finish buffered motion; the head is not parked and heaters remain at their targets.");
                SetStatus("File feed paused — head not parked");
            }
            Publish();
        }
        public void PauseAndLiftForClog(double liftMm)
        {
            if (Double.IsNaN(liftMm) || Double.IsInfinity(liftMm) || liftMm < 0.5 || liftMm > 5)
                throw new ArgumentOutOfRangeException("liftMm", "Choose a Z lift between 0.5 and 5 mm.");
            lock (gate)
            {
                RequireReady();
                if (!printing || !fileTransmissionStarted || canceling || paused || currentJob.Source != PrintJobSource.Usb)
                    throw new InvalidOperationException("Clog recovery is available during an active USB print only.");
                clogRecoveryLift = liftMm;
                clogRecoveryStage = 1;
                paused = true;
                Enqueue("M400", Kind.Control);
                Enqueue("G91", Kind.Control);
                Enqueue("G1 Z" + liftMm.ToString("0.0#", CultureInfo.InvariantCulture) + " F300", Kind.Control);
                Enqueue("M400", Kind.Control);
                controls.Enqueue(new Command { Code = axesRelative ? "G91" : "G90", Kind = Kind.Control, RecoveryLiftComplete = true });
                SetJobPhase(PrintJobPhase.Paused, "Waiting for the toolhead to lift for clog clearing");
                SetStatus("Paused - lifting nozzle for clog clearing");
                QueueLog("USB feed paused. Buffered motion is being drained before a " + liftMm.ToString("0.0", CultureInfo.InvariantCulture) + " mm Z lift. Clear the clog, then use Return & resume.");
            }
            Publish();
        }
        public void Resume()
        {
            lock (gate)
            {
                RequireReady();
                if (!printing || !paused || canceling) throw new InvalidOperationException("There is no paused file feed to resume.");
                if (clogRecoveryStage == 1 || clogRecoveryStage == 3)
                    throw new InvalidOperationException("Wait for the clog-recovery move to finish first.");
                if (clogRecoveryStage == 2)
                {
                    QueueClogRecoveryReturn(true);
                    SetStatus("Returning nozzle to the print height");
                    QueueLog("Returning the nozzle to the saved print height before continuing the USB file.");
                }
                else
                {
                    paused = false;
                    SetJobPhase(fileTransmissionStarted ? PrintJobPhase.Printing : PrintJobPhase.Starting,
                        fileTransmissionStarted ? "USB file feed resumed" : "USB start checks resumed");
                    SetStatus("Printing over USB");
                }
            }
            Publish();
        }
        private void QueueClogRecoveryReturn(bool resumeAfter)
        {
            clogRecoveryStage = 3;
            Enqueue("M400", Kind.Control);
            Enqueue("G91", Kind.Control);
            Enqueue("G1 Z-" + clogRecoveryLift.ToString("0.0#", CultureInfo.InvariantCulture) + " F300", Kind.Control);
            Enqueue("M400", Kind.Control);
            controls.Enqueue(new Command { Code = axesRelative ? "G91" : "G90", Kind = Kind.Control, ResumeAfterRecovery = resumeAfter, RecoveryReturnComplete = !resumeAfter });
        }

        public void CancelPrint()
        {
            lock (gate)
            {
                RequireReady();
                if (!printing) throw new InvalidOperationException("There is no active print to cancel.");
                if (canceling) return;
                if (clogRecoveryStage == 1 || clogRecoveryStage == 3)
                    throw new InvalidOperationException("Wait for the nozzle lift or return move to finish before canceling.");
                if (!fileTransmissionStarted)
                {
                    // A canceled preflight must not turn off heaters belonging to an
                    // SD job or to a manual preheat. No file command was sent yet.
                    controls.Clear();
                    if (pending != null && pending.Kind == Kind.CardStatus)
                        Enqueue("M27 C", Kind.CardFile);
                    printing = paused = canceling = jobPreflight = idleActionPending = false;
                    if (pending == null || pending.Kind != Kind.Reset) resetPending = false;
                    EndJob(PrintJobPhase.Canceled, "USB job canceled before any file command was sent", false, true, false);
                    QueueLog("USB job canceled before any file command was sent. No heater or motion command was issued by this cancellation.");
                    SetStatus("USB job canceled before start");
                }
                else
                {
                canceling = true; paused = false;
                bool resetStillQueued = resetPending && (pending == null || pending.Kind != Kind.Reset);
                controls.Clear();
                // A very early cancellation must not discard the new line-number
                // reset and then send heater-off frames with an invalid sequence.
                if (resetStillQueued) Enqueue("M110 N0", Kind.Reset);
                if (clogRecoveryStage == 2) QueueClogRecoveryReturn(false);
                Enqueue("M104 S0", Kind.Control);
                Enqueue("M140 S0", Kind.Control);
                Enqueue("M107", Kind.CancelLast);
                SetJobPhase(PrintJobPhase.Finishing, "Cancellation requested; waiting for queued heater/fan-off acknowledgements");
                QueueLog("Cancel requested: no more file commands will be sent. Heater/fan-off commands wait for the current acknowledgement. A heating or long-running command can delay this; use Stop printer for an urgent stop.");
                SetStatus("Canceling — waiting for current command");
                }
            }
            Publish();
        }

        public void EmergencyStop()
        {
            Thread thread;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("PrinterTransport");
                if (!running || channel == null) throw new InvalidOperationException("There is no open printer connection.");
                holdReconnect=true;
                // Send out of band rather than through the normal acknowledgement queue.
                // A software request is not a safety-rated emergency stop.
                bool written = false;
                try { channel.WriteLine("M112"); written = true; }
                catch (Exception ex) { QueueLog("Stop request could not be written: " + ex.Message); }
                QueueLog(written
                    ? "M112 stop request sent outside the print queue. Check the printer itself; switch off its power if it does not stop. Firmware may require a restart."
                    : "M112 could not be delivered. Check the printer itself and switch off its power if it is still moving or heating.");
                InterruptJob(written ? "Emergency stop requested; a physical job end is not confirmed"
                    : "Emergency stop could not be delivered; the printer's job state is unknown");
                running = connected = connecting = printing = paused = canceling = false;
                        clogRecoveryStage = 0; clogRecoveryLift = 0;
                cardPrinting = cardStatusKnown = false;
                controls.Clear(); pending = null; probeOffset=null;
                thread = worker;
                SetStatus(written ? "Stop requested — check printer" : "Stop not delivered — check printer power");
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(1500);
            Publish();
        }

        public void SetTemperatures(int nozzle, int bed)
        {
            if (nozzle < 0 || nozzle > 260) throw new ArgumentOutOfRangeException("nozzle", "Nozzle target must be 0–260 °C.");
            if (bed < 0 || bed > 100) throw new ArgumentOutOfRangeException("bed", "Bed target must be 0–100 °C.");
            lock (gate)
            {
                RequireIdle();
                idleActionPending = true;
                QueueCardCheck();
                Enqueue("M104 S" + nozzle.ToString(CultureInfo.InvariantCulture), Kind.Control);
                Enqueue("M140 S" + bed.ToString(CultureInfo.InvariantCulture), Kind.Control);
                SetStatus("Checking SD card before setting targets");
            }
            Publish();
        }
        public void ReadProbeOffset()
        {
            lock(gate)
            {
                RequireIdle(); probeOffset=null; idleActionPending=true; QueueCardCheck();
                Enqueue("M503",Kind.Control);
            }
            Publish();
        }
        public void ApplyProbeOffset(double value)
        {
            lock(gate)
            {
                RequireIdle();
                if(!probeOffset.HasValue || Double.IsNaN(value) || Double.IsInfinity(value) ||
                    Math.Abs(value-probeOffset.Value)>.200001)
                    throw new InvalidOperationException("Read the current offset and adjust by at most 0.20 mm.");
                idleActionPending=true; QueueCardCheck();
                Enqueue("M851 Z"+value.ToString("0.00",CultureInfo.InvariantCulture),Kind.Control);
                probeOffset=null;
                Enqueue("M503",Kind.Control);
            }
            Publish();
        }
        public void SaveProbeOffset()
        {
            lock(gate)
            {
                RequireIdle();
                if(!probeOffset.HasValue)throw new InvalidOperationException("Read the applied offset first.");
                idleActionPending=true; QueueCardCheck(); Enqueue("M500",Kind.Control); Enqueue("M503",Kind.Control);
            }
            Publish();
        }
        public void Home()
        {
            lock (gate) { RequireIdle(); probeOffset=null; idleActionPending = true; QueueCardCheck(); Enqueue("G28", Kind.Control); SetStatus("Checking SD card before homing"); }
            Publish();
        }
        public void Cooldown()
        {
            lock (gate)
            {
                RequireIdle();
                idleActionPending = true;
                QueueCardCheck();
                Enqueue("M104 S0", Kind.Control);
                Enqueue("M140 S0", Kind.Control);
                Enqueue("M107", Kind.Control);
                SetStatus("Checking SD card before turning heaters off");
            }
            Publish();
        }

        private static string Frame(int number, string code)
        {
            string body = "N" + number.ToString(CultureInfo.InvariantCulture) + " " + code;
            int checksum = 0;
            for (int i = 0; i < body.Length; i++) checksum ^= (byte)body[i];
            return body + "*" + checksum.ToString(CultureInfo.InvariantCulture);
        }

        private void Send(Command command)
        {
            if (command.Kind == Kind.Reset) { numbered = true; nextNumber = 1; }
            if (command.Kind == Kind.CardStatus)
            {
                cardStatusKnown = cardReportSeen = cardFileSeen = cardReportedPrinting = cardFileOpen = false;
                cardPositionSeen = false; cardCompletedBytes = cardTotalBytes = 0; cardJobName = "";
                cardCycleSequence = inputSequence;
                lastCardPoll = UtcNow;
                QueueState();
            }
            if (numbered)
            {
                command.Number = command.Kind == Kind.Reset ? 0 : nextNumber++;
                command.Wire = Frame(command.Number, command.Code);
            }
            else command.Wire = command.Code;
            if (command.Wire.Length > 95) throw new InvalidDataException("A command exceeds the stock firmware's serial line buffer.");
            pending = command;
            if (command.Kind == Kind.File)
            {
                fileTransmissionStarted = true;
                string code = command.Code.Trim();
                if (Regex.IsMatch(code, @"^G90(?:\s|$)", RegexOptions.IgnoreCase)) axesRelative = false;
                else if (Regex.IsMatch(code, @"^G91(?:\s|$)", RegexOptions.IgnoreCase)) axesRelative = true;
            }
            lastResponse = UtcNow;
            channel.WriteLine(command.Wire);
            if (command.Kind == Kind.File && currentJob.Source == PrintJobSource.Usb && currentJob.Phase == PrintJobPhase.Starting)
                SetJobPhase(PrintJobPhase.Printing, "USB file commands are being sent");
            if (command.Kind == Kind.Control && !canceling)
                SetStatus(command.Code == "G28" ? "Homing printer" : "Sending printer control");
            if (command.Kind != Kind.File && command.Kind != Kind.Poll && command.Kind != Kind.CardStatus && command.Kind != Kind.CardFile)
                QueueLog("> " + command.Code);
        }

        private void Tick()
        {
            if (!running) return;
            DateTime now = UtcNow;
            if(requireEnder && connecting) {
                if(now<identifyAfter)return;
                if(now>=handshakeDeadline)throw new IOException("USB identification expired.");
            }
            if (pending != null)
            {
                if (resendQueued && now >= resendAfter)
                {
                    if (++pending.Resends > 5) throw new IOException("The printer repeatedly rejected the same serial line. Check the cable and baud rate.");
                    channel.WriteLine(pending.Wire);
                    resendQueued = false;
                    lastResponse = now;
                    QueueLog("Re-sent line " + pending.Number + " after the printer requested it.");
                }
                double timeout = connecting || pending.Kind == Kind.CardStatus || pending.Kind == Kind.CardFile ? 15 : 90;
                if ((now - lastResponse).TotalSeconds > timeout)
                    throw new IOException("Printer acknowledgement timed out. File feed stopped; inspect the printer before reconnecting.");
                return;
            }
            if (controls.Count != 0) { Send(controls.Dequeue()); return; }
            if (!connected) return;
            if (!printing && (now - lastCardPoll).TotalSeconds >= 5)
            {
                QueueCardCheck();
                Send(controls.Dequeue());
                return;
            }
            if (!canceling && (now - lastPoll).TotalSeconds >= 2)
            {
                lastPoll = now;
                Send(new Command { Code = "M105", Kind = Kind.Poll });
                return;
            }
            if (printing && !paused && !canceling)
            {
                if (nextFile < file.Count)
                {
                    int index = nextFile++;
                    Send(new Command { Code = file[index], Kind = Kind.File, FileIndex = index });
                }
                else if (!finishQueued)
                {
                    finishQueued = true;
                    SetJobPhase(PrintJobPhase.Finishing, "All file commands were acknowledged; waiting for buffered motion to finish");
                    Send(new Command { Code = "M400", Kind = Kind.Finish });
                    SetStatus("Finishing buffered printer motion");
                }
            }
        }

        private void ProcessLine(string text)
        {
            string line = (text ?? "").Trim();
            if (line.Length == 0) return;
            if(pending!=null && pending.Code=="M503")
            {
                var match=Regex.Match(line,@"^(?:echo:\s*)?M851\b.*?\bZ\s*([-+]?(?:\d+(?:\.\d*)?|\.\d+))(?:\s|$)",RegexOptions.IgnoreCase);
                double value;
                if(match.Success && Double.TryParse(match.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out value) &&
                   !Double.IsInfinity(value) && !Double.IsNaN(value))
                {probeOffset=value;QueueState();}
            }
            inputSequence++;
            lastResponse = UtcNow;
            if (line.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                if (printing) throw new IOException("The printer restarted during a print. File feed stopped; the job will not be replayed.");
                InterruptJob("Printer restart reported; its previous physical job state is unknown");
                if(connected)handshakeDeadline=UtcNow.AddSeconds(27);
                connected = false; connecting = true;
                firmwareIdentified = firmwareSupported = numbered = resendQueued = resetPending = false;
                cardPrinting = cardStatusKnown = cardReportSeen = cardFileSeen = false;
                idleActionPending = jobPreflight = fileTransmissionStarted = false;
                pending = null; controls.Clear(); probeOffset=null;
                Enqueue("M115", Kind.Identify); Enqueue("M105", Kind.InitialTemperature); QueueCardCheck();
                QueueLog("Printer startup reported. Rechecking identity and telemetry only.");
                SetStatus("Checking printer firmware…");
                return;
            }
            if (Regex.IsMatch(line, @"^(?:echo:\s*)?Done printing file[.!]?\s*$", RegexOptions.IgnoreCase))
            {
                if (currentJob.Source == PrintJobSource.StorageCard && (IsJobActive(currentJob) ||
                    (allowSdCompletionUpgrade && UtcNow <= sdCompletionUpgradeUntil)))
                {
                    sdCompletionSequence = inputSequence;
                    EndJob(PrintJobPhase.Completed, "Printer explicitly reported Done printing file", true, true, false);
                }
            }
            Match cardBytes = Regex.Match(line, @"^(?:echo:\s*)?SD printing byte\s*(\d+)\s*/\s*(\d+)\s*$", RegexOptions.IgnoreCase);
            if (cardBytes.Success)
            {
                if (!Int64.TryParse(cardBytes.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out cardCompletedBytes) ||
                    !Int64.TryParse(cardBytes.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out cardTotalBytes))
                    throw new IOException("The printer reported invalid SD-card byte counts.");
                cardPositionSeen = true;
                cardReportSeen = cardReportedPrinting = true;
                cardPrinting = true;
                QueueState();
                if (printing && fileTransmissionStarted)
                    throw new IOException("An SD-card print was reported during USB streaming. File feed stopped; check the printer itself.");
            }
            else if (Regex.IsMatch(line, @"^(?:echo:\s*)?Not SD printing\s*$", RegexOptions.IgnoreCase))
            {
                cardReportSeen = true;
                cardReportedPrinting = false;
            }
            Match currentFile = Regex.Match(line, @"^Current file:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
            if (currentFile.Success)
            {
                cardFileSeen = true;
                cardJobName = currentFile.Groups[1].Value;
                cardFileOpen = !cardJobName.Equals("(no file)", StringComparison.OrdinalIgnoreCase);
            }
            TemperatureUpdate temperature = ParseTemperature(line);
            if (temperature != null)
                notifications.Enqueue(delegate { Action<TemperatureUpdate> h = Temperatures; if (h != null) h(temperature); });
            if (pending!=null && pending.Kind==Kind.Identify && line.IndexOf("FIRMWARE_NAME:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                firmwareIdentified = true;
                firmwareSupported = line.IndexOf("Marlin", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("Creality", StringComparison.OrdinalIgnoreCase) >= 0;
                if (requireEnder && !Regex.IsMatch(line,@"\bMACHINE_TYPE:\s*Ender[-_ ]*3[-_ ]*V3[-_ ]*SE(?=\s|$)",RegexOptions.IgnoreCase)) {
                    rejectedUsb=true;
                    throw new IOException("USB device did not identify as Ender-3 V3 SE.");
                }
                QueueLog(line);
            }

            Match resend = Regex.Match(line, @"^(?:Resend:\s*|rs\s+)(?:N\s*)?(\d+)", RegexOptions.IgnoreCase);
            if (resend.Success)
            {
                int requested = Int32.Parse(resend.Groups[1].Value, CultureInfo.InvariantCulture);
                if (pending == null || pending.Number < 0 || requested != pending.Number)
                    throw new IOException("The printer requested a serial line outside the current acknowledgement window. File feed stopped to avoid repeating motion.");
                resendQueued = true;
                // Some Marlin versions append 'ok' to a resend request. Drain that
                // response before sending the replacement, so it cannot ack a new line.
                resendAfter = UtcNow.AddMilliseconds(100);
                QueueLog(line);
                return;
            }
            if (Regex.IsMatch(line, @"^ok(?:\s|$)", RegexOptions.IgnoreCase))
            {
                if (resendQueued)
                {
                    resendAfter = UtcNow.AddMilliseconds(100);
                    return;
                }
                if (pending == null) return;
                Match ackNumber = Regex.Match(line, @"^ok\s+N(\d+)", RegexOptions.IgnoreCase);
                if (ackNumber.Success && pending.Number >= 0 && Int32.Parse(ackNumber.Groups[1].Value, CultureInfo.InvariantCulture) != pending.Number)
                {
                    QueueLog("Ignored acknowledgement for a different line: " + line);
                    return;
                }
                Command completed = pending; pending = null;
                if (completed.RecoveryLiftComplete)
                {
                    clogRecoveryStage = 2;
                    SetJobPhase(PrintJobPhase.Paused, "Z lifted for clog clearing; clear the clog, then return and resume");
                    SetStatus("Paused - clear the clog, then Return & resume");
                    QueueLog("Z lift completed. The printer is ready for manual clog clearing; heaters remain at their targets.");
                }
                else if (completed.ResumeAfterRecovery)
                {
                    clogRecoveryStage = 0; clogRecoveryLift = 0; paused = false;
                    SetJobPhase(fileTransmissionStarted ? PrintJobPhase.Printing : PrintJobPhase.Starting, "Nozzle returned to print height; USB file feed resumed");
                    SetStatus("Printing over USB");
                    QueueLog("Nozzle returned to the saved print height. USB file feed resumed.");
                }
                else if (completed.RecoveryReturnComplete)
                {
                    clogRecoveryStage = 0; clogRecoveryLift = 0;
                    QueueLog("Nozzle returned to print height before cancellation.");
                }
                else if (completed.Kind == Kind.Identify)
                {
                    if(requireEnder && (!firmwareIdentified || !firmwareSupported))rejectedUsb=true;
                    if (!firmwareIdentified || !firmwareSupported)
                        throw new IOException("The printer did not identify as Marlin/Creality firmware. USB control remains disabled.");
                }
                else if (completed.Kind == Kind.InitialTemperature)
                {
                    SetStatus("Checking printer SD-card state…");
                }
                else if (completed.Kind == Kind.CardStatus)
                {
                    if (!cardReportSeen)
                        throw new IOException("M27 did not report a recognized SD-card state. Live controls stay disabled.");
                }
                else if (completed.Kind == Kind.CardFile)
                {
                    if (!cardReportSeen || !cardFileSeen)
                        throw new IOException("The SD-card/open-file check was not recognized. Live controls stay disabled.");
                    bool wasCardBusy = cardPrinting;
                    cardPrinting = cardReportedPrinting || cardFileOpen;
                    cardStatusKnown = true;
                    if (connecting)
                    {
                        connecting = false; connected = true;
                        QueueLog("Firmware, serial acknowledgements, and SD-card status received. Physical printing remains unverified on this unit.");
                    }
                    if (cardPrinting && (idleActionPending || jobPreflight))
                    {
                        controls.Clear();
                        if (jobPreflight)
                        {
                            EndJob(PrintJobPhase.Canceled, "USB start was canceled because an SD-card job was detected", false, true, false);
                            printing = paused = canceling = false;
                            resetPending = false;
                            QueueProgress(0);
                        }
                        idleActionPending = jobPreflight = false;
                        QueueLog("The requested action was not sent: an active or paused/open SD-card job was detected. Use the printer screen to manage it.");
                    }
                    else if (!cardPrinting) idleActionPending = jobPreflight = false;
                    ObserveCardJob();
                    if (!cardPrinting && !printing && controls.Count > 0) SetStatus("Printer control pending");
                    else if (cardPrinting || !printing) SetStatus(ReadyStatus());
                    else SetStatus(paused ? "File feed paused — head not parked" : "Printing over USB");
                    if (cardPrinting && !wasCardBusy)
                        QueueLog("SD-card job detected. Only read-only temperatures and SD-status queries will be sent automatically.");
                }
                else if (completed.Kind == Kind.Reset) resetPending = false;
                else if (completed.Kind == Kind.File)
                {
                    acknowledgedFile = Math.Max(acknowledgedFile, completed.FileIndex + 1);
                    if (currentJob.Source == PrintJobSource.Usb && IsJobActive(currentJob))
                    {
                        currentJob.CompletedUnits = acknowledgedFile;
                        currentJob.TotalUnits = file.Count;
                        currentJob.ProgressFraction = Math.Min(.999, (double)acknowledgedFile / file.Count);
                        QueueJob(false);
                    }
                    QueueProgress(Math.Min(.999, (double)acknowledgedFile / file.Count));
                }
                else if (completed.Kind == Kind.Finish && !canceling)
                {
                    printing = paused = false;
                    EndJob(PrintJobPhase.Completed, "All USB file commands and the final M400 motion wait were acknowledged", true, true, false);
                    QueueProgress(1);
                    SetStatus("Print file completed");
                    QueueLog("All file commands and the final M400 motion wait were acknowledged.");
                }
                else if (completed.Kind == Kind.CancelLast)
                {
                    printing = paused = canceling = false;
                    EndJob(PrintJobPhase.Canceled, "USB cancellation and heater/fan-off commands were acknowledged", false, true, false);
                    SetStatus("Print canceled — heater targets off");
                    QueueLog("The heater/fan-off commands were acknowledged. Check the printer before touching the bed or nozzle.");
                }
                else if (completed.Kind == Kind.Control && controls.Count == 0 && !printing)
                    SetStatus(ReadyStatus());
                return;
            }
            if (line.IndexOf("Printer halted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("THERMAL RUNAWAY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Heating failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.StartsWith("!!", StringComparison.Ordinal))
                throw new IOException("Printer reported a fault: " + line);
            if (temperature == null && !line.StartsWith("busy:", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("echo:busy:", StringComparison.OrdinalIgnoreCase) && line != "wait")
                QueueLog(line);
        }

        private static TemperatureUpdate ParseTemperature(string line)
        {
            Match nozzle = Regex.Match(line, @"(?:^|\s)T(?:0)?:\s*([-+]?\d+(?:\.\d+)?)\s*(?:/\s*([-+]?\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
            Match bed = Regex.Match(line, @"(?:^|\s)B:\s*([-+]?\d+(?:\.\d+)?)\s*(?:/\s*([-+]?\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
            if (!nozzle.Success && !bed.Success) return null;
            TemperatureUpdate result = new TemperatureUpdate();
            if (nozzle.Success)
            {
                result.Nozzle = Double.Parse(nozzle.Groups[1].Value, CultureInfo.InvariantCulture);
                if (nozzle.Groups[2].Success) result.NozzleTarget = Double.Parse(nozzle.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            if (bed.Success)
            {
                result.Bed = Double.Parse(bed.Groups[1].Value, CultureInfo.InvariantCulture);
                if (bed.Groups[2].Success) result.BedTarget = Double.Parse(bed.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            return result;
        }

        private void Run(IPrinterLineChannel active)
        {
            try
            {
                while (true)
                {
                    lock (gate)
                    {
                        if (!running || channel != active) break;
                        Tick();
                    }
                    Publish();
                    try
                    {
                        string line = active.ReadLine();
                        lock (gate) { if (running && channel == active) ProcessLine(line); }
                    }
                    catch (TimeoutException) { }
                    Publish();
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    if (running)
                    {
                        if(printing || canceling || idleActionPending || ex.Message.StartsWith("Printer reported a fault:",StringComparison.Ordinal))holdReconnect=true;
                        if(requireEnder && connecting && (firmwareIdentified || ex.Message.Contains("timed out") || ex.Message.Contains("identification expired")))rejectedUsb=true;
                        InterruptJob("Printer connection fault: " + ex.Message);
                        running = connected = connecting = printing = paused = canceling = false;
                        clogRecoveryStage = 0; clogRecoveryLift = 0;
                        controls.Clear(); pending = null; probeOffset=null;
                        QueueLog("Connection stopped: " + ex.Message + " Check the printer itself; the app cannot guarantee heater or motion state after a connection fault.");
                        SetStatus("Connection fault — check printer");
                    }
                }
            }
            finally
            {
                try { active.Close(); } catch { }
                try { active.Dispose(); } catch { }
                lock (gate) { if (channel == active) channel = null; }
                Publish();
            }
        }

        public void Dispose()
        {
            Thread thread;
            lock (gate)
            {
                if (disposed) return;
                InterruptJob("Printer connection disposed; a physical job end is not confirmed");
                disposed = true;
                running = connected = connecting = printing = paused = canceling = false;
                        clogRecoveryStage = 0; clogRecoveryLift = 0;
                cardPrinting = cardStatusKnown = false;
                controls.Clear(); pending = null; probeOffset=null;
                thread = worker;
                SetStatus("Closed");
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(1500);
            Publish();
        }
    }
}
