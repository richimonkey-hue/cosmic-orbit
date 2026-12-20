// Optional, explicitly enabled local inference. This service never opens a camera,
// talks to a printer, uploads a frame, or starts a model download on its own.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PrintDesk
{
    public sealed class VisionDetection
    {
        public double Score;
        public int ConsecutiveFailures;
        public bool Alert;
        public string Message;
        public DateTime TimestampUtc;
        internal int EvidenceGeneration;
        internal CameraFrame EvidenceFrame;
        internal VisionBox EvidenceBox;
    }

    internal sealed class VisionBox
    {
        internal double X1, Y1, X2, Y2;
    }

    internal sealed class VisionModelSpec
    {
        internal string Url, Sha256;
        internal long Bytes;
    }
    internal sealed class VisionHelperReply
    {
        internal bool Ok;
        internal double Score;
        internal string Error;
        internal VisionBox Box;
    }
    internal interface IVisionHelper : IDisposable
    {
        Task StartAsync(string modelPath, CancellationToken cancellation);
        Task<VisionHelperReply> AnalyzeAsync(string id, string imagePath, CancellationToken cancellation);
        Task StopAsync();
        void Abort();
    }

    public sealed class VisionMonitorService : IDisposable
    {
        public const string ModelUrl = "https://www.obico.io/static_pub/ml-models/model-weights-5a6b1be1fa.onnx";
        public const string ModelSha256 = "0a6ebd8e30dbf6a450c50f9c0a5406f04ba7eb1c99fd5996e888c78bb383b9aa";
        public const long ModelBytes = 202223918;
        private const int AnalysisLongSide = 1280;
        private readonly object gate = new object();
        private readonly SemaphoreSlim lifecycle = new SemaphoreSlim(1, 1);
        private readonly string helperPath, modelPath, visionFolder;
        private readonly VisionModelSpec model;
        private readonly Func<string, IVisionHelper> createHelper;
        private readonly Func<string, string, long, Action<double>, CancellationToken, Task> download;
        private readonly Action<CameraFrame, string> saveFrame;
        private readonly TimeSpan inferenceInterval, responseTimeout;
        private IVisionHelper helper;
        private VisionFrameSession frameSession;
        private CancellationTokenSource startCancellation, installCancellation, runCancellation;
        private Task worker;
        private CameraFrame latest;
        private bool running, starting, disposed, alerted;
        private int consecutiveFailures, evidenceGeneration, sessionGeneration;
        private string status;

        public event Action<VisionDetection> Detection;
        public event Action<string> Error;

        public VisionMonitorService() : this(Program.AppFolder, Program.DataFolder,
            new VisionModelSpec { Url = ModelUrl, Sha256 = ModelSha256, Bytes = ModelBytes },
            delegate(string path) { return new ProcessVisionHelper(path, ModelSha256); },
            DownloadAsync, TimelapseRecorder.SaveJpeg, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)) { }

        // Test-only injection keeps protocol, cancellation, evidence, and file lifetime
        // tests independent of real cameras, inference runtimes, and network downloads.
        internal VisionMonitorService(string appFolder, string dataFolder, VisionModelSpec specification,
            Func<string, IVisionHelper> helperFactory,
            Func<string, string, long, Action<double>, CancellationToken, Task> downloader,
            Action<CameraFrame, string> frameWriter, TimeSpan interval, TimeSpan timeout)
        {
            if (specification == null || helperFactory == null || downloader == null || frameWriter == null)
                throw new ArgumentNullException("Vision service dependencies are required.");
            model = specification; createHelper = helperFactory; download = downloader; saveFrame = frameWriter;
            inferenceInterval = interval; responseTimeout = timeout;
            helperPath = Path.GetFullPath(Path.Combine(appFolder, "Vision", "CosmicOrbit.Vision.exe"));
            visionFolder = Path.GetFullPath(Path.Combine(dataFolder, "Vision"));
            modelPath = Path.Combine(visionFolder, "model.onnx");
            status = Available ? "Local AI installed — not running" : "Local AI is optional; install its model to enable it";
        }

        // Presence is inexpensive to query from a UI. Start always verifies the full
        // pinned hash before loading a model, even if this property returned true.
        public bool Available
        {
            get
            {
                try { return File.Exists(helperPath) && File.Exists(modelPath) && new FileInfo(modelPath).Length == model.Bytes; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }
        public bool Running { get { lock (gate) return running; } }
        public string Status { get { lock (gate) return status; } }
        private void SetStatus(string text) { lock (gate) status = text; }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("VisionMonitorService"); }
        private static void Progress(Action<double> progress, double value)
        { if (progress != null) { try { progress(Math.Max(0, Math.Min(1, value))); } catch { } } }
        private void RaiseError(string text)
        {
            Action<string> handler = Error;
            if (handler != null) { try { handler(text); } catch { } }
        }
        private static void DeleteIfPresent(string path)
        { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        // A run owns its filenames and lease for its entire worker lifetime. If a
        // filesystem call outlives Stop, its eventual write/finally can touch only
        // this run's files, never the next run's JPEG or lock.
        private sealed class VisionFrameSession
        {
            internal readonly string FramePath;
            private readonly string lockPath;
            private readonly object gate = new object();
            private FileStream lease;
            internal VisionFrameSession(string folder)
            {
                Directory.CreateDirectory(folder);
                string id = Guid.NewGuid().ToString("N");
                FramePath = Path.Combine(folder, "session-" + id + "-temp-frame.jpg");
                lockPath = Path.Combine(folder, "session-" + id + ".lock");
                lease = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            }
            internal void Release()
            {
                lock (gate)
                {
                    if (lease == null) return;
                    DeleteIfPresent(FramePath);
                    try { lease.Dispose(); } catch { }
                    lease = null;
                    DeleteIfPresent(lockPath);
                }
            }
        }

        public async Task InstallModelAsync(Action<double> progress, CancellationToken cancellation)
        {
            lock (gate) { ThrowIfDisposed(); if (running || starting) throw new InvalidOperationException("Stop local AI before changing its model."); }
            await lifecycle.WaitAsync(cancellation).ConfigureAwait(false);
            string temporary = null;
            CancellationTokenSource linked = null;
            try
            {
                lock (gate)
                {
                    ThrowIfDisposed();
                    if (running || starting) throw new InvalidOperationException("Stop local AI before changing its model.");
                    installCancellation = linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    status = "Checking the local AI model…";
                }
                if (await Task.Run(delegate { return VerifyModel(modelPath, model, linked.Token); }, linked.Token).ConfigureAwait(false))
                { Progress(progress, 1); SetStatus("Local AI model is installed — not running"); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(modelPath));
                temporary = modelPath + ".download-" + Guid.NewGuid().ToString("N") + ".tmp";
                SetStatus("Downloading the local AI model (about 202 MB)…");
                await download(model.Url, temporary, model.Bytes, delegate(double p) { Progress(progress, p * .95); }, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                SetStatus("Verifying the downloaded model…");
                Progress(progress, .97);
                bool valid = await Task.Run(delegate { return VerifyModel(temporary, model, linked.Token); }, linked.Token).ConfigureAwait(false);
                if (!valid) throw new InvalidDataException("The downloaded model does not match the pinned size and SHA-256 hash. The existing model was kept.");
                linked.Token.ThrowIfCancellationRequested();
                if (File.Exists(modelPath)) File.Replace(temporary, modelPath, null);
                else File.Move(temporary, modelPath);
                temporary = null;
                Progress(progress, 1);
                SetStatus("Local AI model installed — not running");
            }
            catch (OperationCanceledException) { SetStatus("Model installation canceled; existing model kept"); throw; }
            catch (Exception ex) { SetStatus("Model installation failed; existing model kept"); RaiseError(ex.Message); throw; }
            finally
            {
                if (temporary != null) DeleteIfPresent(temporary);
                lock (gate) { if (installCancellation == linked) installCancellation = null; }
                if (linked != null) linked.Dispose();
                lifecycle.Release();
            }
        }

        public async Task StartAsync()
        {
            lock (gate) { ThrowIfDisposed(); }
            await lifecycle.WaitAsync().ConfigureAwait(false);
            IVisionHelper fresh = null;
            CancellationTokenSource startup = null;
            VisionFrameSession freshSession = null;
            try
            {
                IVisionHelper stale; Task staleWorker; CancellationTokenSource staleRun; VisionFrameSession staleSession;
                lock (gate)
                {
                    ThrowIfDisposed(); if (running) return;
                    starting = true; startCancellation = startup = new CancellationTokenSource();
                    status = "Verifying and loading local AI…";
                    stale = helper; helper = null; staleWorker = worker; worker = null;
                    staleSession = frameSession; frameSession = null;
                    staleRun = runCancellation; runCancellation = null; sessionGeneration++;
                }
                if (staleRun != null) staleRun.Cancel();
                if (stale != null) stale.Abort();
                if (staleWorker != null)
                {
                    if (await Task.WhenAny(staleWorker, Task.Delay(3000)).ConfigureAwait(false) != staleWorker)
                        throw new IOException("The previous local AI session is still stopping. Wait before enabling it again.");
                    try { await staleWorker.ConfigureAwait(false); } catch { }
                }
                if (stale != null) stale.Dispose();
                if (staleRun != null) staleRun.Dispose();
                if (staleSession != null) staleSession.Release();
                if (!File.Exists(helperPath)) throw new FileNotFoundException("The bundled local AI helper is missing. Extract the complete Cosmic Orbit folder.", helperPath);
                if (!await Task.Run(delegate { return VerifyModel(modelPath, model, startup.Token); }, startup.Token).ConfigureAwait(false))
                    throw new InvalidDataException("Install the verified local AI model before enabling detection. No camera frame was saved or sent.");
                startup.Token.ThrowIfCancellationRequested();
                freshSession = new VisionFrameSession(visionFolder);
                fresh = createHelper(helperPath);
                await WithTimeout(fresh.StartAsync(modelPath, startup.Token), fresh, startup.Token, responseTimeout).ConfigureAwait(false);
                startup.Token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    ThrowIfDisposed();
                    helper = fresh; fresh = null;
                    frameSession = freshSession; freshSession = null;
                    runCancellation = new CancellationTokenSource();
                    latest = null; consecutiveFailures = 0; alerted = false; evidenceGeneration++;
                    running = true; starting = false; status = "Local AI running — waiting for a camera frame";
                    int generation = ++sessionGeneration;
                    IVisionHelper active = helper; CancellationTokenSource run = runCancellation;
                    VisionFrameSession ownedSession = frameSession;
                    worker = Task.Run(delegate { return MonitorAsync(active, run, generation, ownedSession); });
                }
            }
            catch (OperationCanceledException) { SetStatus("Local AI start canceled"); throw; }
            catch (Exception ex) { SetStatus("Local AI could not start"); RaiseError(ex.Message); throw; }
            finally
            {
                if (fresh != null) { fresh.Abort(); fresh.Dispose(); }
                lock (gate) { starting = false; if (startCancellation == startup) startCancellation = null; }
                if (freshSession != null) freshSession.Release();
                if (startup != null) startup.Dispose();
                lifecycle.Release();
            }
        }

        // Called from the capture callback. It does no disk, encoding, inference,
        // process, network, or printer work, and retains at most the latest frame.
        public void OfferFrame(CameraFrame frame)
        {
            if (frame == null) return;
            if (!Monitor.TryEnter(gate)) return; // Drop rather than block the capture callback.
            try { if (running && !disposed) latest = frame; }
            finally { Monitor.Exit(gate); }
        }
        internal bool IsCurrentDetection(VisionDetection detection)
        {
            lock (gate) return running && detection.EvidenceGeneration == evidenceGeneration;
        }

        public void ResetEvidence()
        {
            lock (gate)
            {
                consecutiveFailures = 0; alerted = false; evidenceGeneration++; latest = null;
                if (running) status = "Local AI evidence reset — waiting for fresh frames";
            }
        }

        internal static CameraFrame UpscaleForAnalysis(CameraFrame source)
        {
            if (source == null || source.Pixels == null || source.Width < 1 || source.Height < 1 ||
                source.Stride < checked(source.Width * 3) || (long)source.Stride * source.Height > source.Pixels.Length)
                throw new InvalidDataException("The camera frame is invalid for visual analysis.");
            int longest = Math.Max(source.Width, source.Height);
            if (longest >= AnalysisLongSide) return source;
            double scale = AnalysisLongSide / (double)longest;
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            long strideLong = ((long)width * 3 + 3) & ~3L;
            long lengthLong = strideLong * height;
            if (strideLong > Int32.MaxValue || lengthLong > 64L * 1024 * 1024)
                throw new InvalidDataException("The upscaled camera frame is too large for local analysis.");
            int stride = (int)strideLong;
            var pixels = new byte[(int)lengthLong];
            for (int y = 0; y < height; y++)
            {
                double sourceY = Math.Max(0, Math.Min(source.Height - 1, (y + .5) * source.Height / height - .5));
                int y0 = (int)Math.Floor(sourceY), y1 = Math.Min(source.Height - 1, y0 + 1);
                double fy = sourceY - y0;
                for (int x = 0; x < width; x++)
                {
                    double sourceX = Math.Max(0, Math.Min(source.Width - 1, (x + .5) * source.Width / width - .5));
                    int x0 = (int)Math.Floor(sourceX), x1 = Math.Min(source.Width - 1, x0 + 1);
                    double fx = sourceX - x0;
                    int target = y * stride + x * 3;
                    int topLeft = y0 * source.Stride + x0 * 3;
                    int topRight = y0 * source.Stride + x1 * 3;
                    int bottomLeft = y1 * source.Stride + x0 * 3;
                    int bottomRight = y1 * source.Stride + x1 * 3;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        double top = source.Pixels[topLeft + channel] * (1 - fx) + source.Pixels[topRight + channel] * fx;
                        double bottom = source.Pixels[bottomLeft + channel] * (1 - fx) + source.Pixels[bottomRight + channel] * fx;
                        pixels[target + channel] = (byte)Math.Max(0, Math.Min(255, Math.Round(top * (1 - fy) + bottom * fy)));
                    }
                }
            }
            return new CameraFrame { Pixels = pixels, Width = width, Height = height, Stride = stride, TimestampUtc = source.TimestampUtc };
        }

        private async Task MonitorAsync(IVisionHelper active, CancellationTokenSource run, int generation, VisionFrameSession ownedSession)
        {
            CancellationToken cancellation = run.Token;
            DateTime nextDue = DateTime.UtcNow;
            DateTime lastCapture = DateTime.MinValue;
            int lastEvidence = -1;
            try
            {
                while (!cancellation.IsCancellationRequested)
                {
                    TimeSpan wait = nextDue - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellation).ConfigureAwait(false);
                    CameraFrame frame; int evidence;
                    lock (gate)
                    {
                        if (!running || sessionGeneration != generation) return;
                        frame = latest; latest = null; evidence = evidenceGeneration;
                    }
                    if (frame == null) { await Task.Delay(100, cancellation).ConfigureAwait(false); continue; }
                    DateTime now = DateTime.UtcNow;
                    DateTime captured = frame.TimestampUtc.Kind == DateTimeKind.Local
                        ? frame.TimestampUtc.ToUniversalTime() : DateTime.SpecifyKind(frame.TimestampUtc, DateTimeKind.Utc);
                    if (lastEvidence != evidence) { lastCapture = DateTime.MinValue; lastEvidence = evidence; }
                    if (captured <= lastCapture || captured > now || now - captured > TimeSpan.FromSeconds(15))
                        continue;
                    bool gap = lastCapture != DateTime.MinValue && captured - lastCapture >
                        TimeSpan.FromTicks(inferenceInterval.Ticks * 5 / 2) + TimeSpan.FromSeconds(2);
                    lastCapture = captured;
                    nextDue = now + inferenceInterval;
                    cancellation.ThrowIfCancellationRequested();
                    // Low-resolution webcams are interpolated to the model's 1280-pixel analysis envelope.
                    // This preserves aspect ratio; higher native camera resolution remains the real source of detail.
                    CameraFrame analysisFrame = UpscaleForAnalysis(frame);
                    saveFrame(analysisFrame, ownedSession.FramePath);
                    cancellation.ThrowIfCancellationRequested();
                    string id = Guid.NewGuid().ToString("N");
                    VisionHelperReply reply = await WithTimeout(active.AnalyzeAsync(id, ownedSession.FramePath, cancellation), active, cancellation, responseTimeout).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    if (!reply.Ok)
                    {
                        lock (gate)
                        {
                            if (!running || sessionGeneration != generation) return;
                            consecutiveFailures = 0; status = "Local AI could not analyze a frame";
                        }
                        RaiseError("Local AI frame analysis: " + (reply.Error ?? "unknown error"));
                        continue;
                    }
                    if (Double.IsNaN(reply.Score) || Double.IsInfinity(reply.Score) || reply.Score < 0 || reply.Score > 1)
                        throw new InvalidDataException("The local AI helper returned an invalid confidence score.");
                    VisionDetection detection;
                    lock (gate)
                    {
                        if (!running || sessionGeneration != generation) return;
                        if (evidenceGeneration != evidence) continue; // Ignore pre-reset evidence.
                        bool expired = DateTime.UtcNow - captured > TimeSpan.FromSeconds(15);
                        if (gap || expired) consecutiveFailures = 0;
                        if (expired) continue;
                        consecutiveFailures = reply.Score >= .75 ? Math.Min(3, consecutiveFailures + 1) : 0;
                        bool alert = !alerted && consecutiveFailures >= 3;
                        if (alert) alerted = true;
                        detection = new VisionDetection { Score = reply.Score, ConsecutiveFailures = consecutiveFailures,
                            Alert = alert, TimestampUtc = captured, EvidenceGeneration = evidence,
                            EvidenceFrame = alert ? frame : null, EvidenceBox = alert ? reply.Box : null,
                            Message = alert ? "Possible print failure in three consecutive local checks; inspect the print"
                                : alerted ? "Failure alert already raised; reset evidence to arm another alert"
                                : "Frame checked locally; no sustained failure alert" };
                        status = "Local AI running — " + (reply.Score * 100).ToString("0", CultureInfo.InvariantCulture) + "% failure confidence";
                    }
                    Action<VisionDetection> handler = Detection;
                    if (handler != null) { try { handler(detection); } catch { } }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                bool report;
                lock (gate)
                {
                    report = running && sessionGeneration == generation && !cancellation.IsCancellationRequested;
                    if (report) { running = false; consecutiveFailures = 0; status = "Local AI stopped after an analysis error"; }
                }
                if (report) RaiseError(ex.Message);
                active.Abort();
            }
            finally
            {
                lock (gate) { if (sessionGeneration == generation) latest = null; }
                ownedSession.Release();
            }
        }

        public async Task StopAsync()
        {
            // Cancel loading/inference before waiting for the lifecycle gate.
            lock (gate)
            {
                if (startCancellation != null) startCancellation.Cancel();
                if (installCancellation != null) installCancellation.Cancel();
                if (runCancellation != null) runCancellation.Cancel();
            }
            await lifecycle.WaitAsync().ConfigureAwait(false);
            IVisionHelper active = null; Task pendingWorker = null; CancellationTokenSource run = null; VisionFrameSession ownedSession = null;
            try
            {
                lock (gate)
                {
                    running = false; latest = null; sessionGeneration++; evidenceGeneration++;
                    consecutiveFailures = 0; alerted = false;
                    active = helper; helper = null; pendingWorker = worker; worker = null;
                    ownedSession = frameSession; frameSession = null;
                    run = runCancellation; runCancellation = null;
                    status = "Stopping local AI…";
                }
                if (run != null) run.Cancel();
                if (pendingWorker != null)
                {
                    Task finished = await Task.WhenAny(pendingWorker, Task.Delay(3000)).ConfigureAwait(false);
                    if (finished != pendingWorker && active != null) active.Abort();
                    if (finished == pendingWorker) { try { await pendingWorker.ConfigureAwait(false); } catch { } }
                }
                if (active != null)
                {
                    try
                    {
                        Task stop = active.StopAsync();
                        if (await Task.WhenAny(stop, Task.Delay(1500)).ConfigureAwait(false) != stop) active.Abort();
                        else await stop.ConfigureAwait(false);
                    }
                    catch { active.Abort(); }
                    active.Dispose();
                }
            }
            finally
            {
                bool cleanupComplete = pendingWorker == null || pendingWorker.IsCompleted;
                if (cleanupComplete)
                {
                    if (run != null) run.Dispose();
                    if (ownedSession != null) ownedSession.Release();
                }
                else
                {
                    // The old worker's own finally releases its unique frame lease.
                    // Keep its cancellation source alive until that worker unwinds.
                    DisposeAfterWorker(pendingWorker, run);
                }
                SetStatus(cleanupComplete ? "Local AI stopped — temporary frame removed" : "Local AI stopped — finishing prior frame cleanup");
                lifecycle.Release();
            }
        }

        private static void DisposeAfterWorker(Task pendingWorker, CancellationTokenSource oldRun)
        {
            // Deliberately detached: Stop has reached its bounded timeout, and the
            // canceled writer still owns its unique files until its finally runs.
            pendingWorker.ContinueWith(delegate(Task ended) { if (oldRun != null) oldRun.Dispose(); }, TaskScheduler.Default);
        }
        private static async Task WithTimeout(Task task, IVisionHelper owner, CancellationToken cancellation, TimeSpan timeout)
        {
            Task delay = Task.Delay(timeout, cancellation);
            if (await Task.WhenAny(task, delay).ConfigureAwait(false) != task)
            { owner.Abort(); cancellation.ThrowIfCancellationRequested(); throw new TimeoutException("The local AI helper did not respond within 30 seconds."); }
            await task.ConfigureAwait(false);
        }
        private static async Task<T> WithTimeout<T>(Task<T> task, IVisionHelper owner, CancellationToken cancellation, TimeSpan timeout)
        {
            await WithTimeout((Task)task, owner, cancellation, timeout).ConfigureAwait(false);
            return await task.ConfigureAwait(false);
        }
        private static bool VerifyModel(string path, VisionModelSpec spec, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!File.Exists(path) || new FileInfo(path).Length != spec.Bytes) return false;
            using (var sha = SHA256.Create())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] buffer = new byte[1024 * 1024]; int count;
                while ((count = file.Read(buffer, 0, buffer.Length)) != 0)
                { cancellation.ThrowIfCancellationRequested(); sha.TransformBlock(buffer, 0, count, null, 0); }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                string digest = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                return String.Equals(digest, spec.Sha256, StringComparison.OrdinalIgnoreCase);
            }
        }
        private static async Task DownloadAsync(string url, string path, long expectedBytes, Action<double> progress, CancellationToken cancellation)
        {
            Uri address = new Uri(url);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                if (address.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Model downloads must use HTTPS.");
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.AllowAutoRedirect = false; request.Timeout = 30000; request.ReadWriteTimeout = 30000;
                request.UserAgent = "CosmicOrbit-LocalVision/1.0";
                try
                {
                    using (cancellation.Register(delegate { request.Abort(); }))
                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    {
                        int code = (int)response.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            string location = response.Headers["Location"];
                            if (String.IsNullOrWhiteSpace(location)) throw new IOException("The model server returned an empty redirect.");
                            address = new Uri(address, location); continue;
                        }
                        if (response.ContentLength > 0 && response.ContentLength != expectedBytes)
                            throw new InvalidDataException("The model server returned an unexpected file size.");
                        using (Stream input = response.GetResponseStream())
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                        {
                            byte[] buffer = new byte[131072]; long total = 0; int read;
                            DateTime lastNotice = DateTime.MinValue;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
                            {
                                cancellation.ThrowIfCancellationRequested(); total += read;
                                if (total > expectedBytes) throw new InvalidDataException("The model download exceeded its pinned size.");
                                await output.WriteAsync(buffer, 0, read, cancellation).ConfigureAwait(false);
                                if ((DateTime.UtcNow - lastNotice).TotalMilliseconds >= 150)
                                { Progress(progress, (double)total / expectedBytes); lastNotice = DateTime.UtcNow; }
                            }
                            if (total != expectedBytes) throw new InvalidDataException("The model download was incomplete.");
                        }
                        Progress(progress, 1); return;
                    }
                }
                catch (WebException) { cancellation.ThrowIfCancellationRequested(); throw; }
                catch (IOException) { cancellation.ThrowIfCancellationRequested(); throw; }
            }
            throw new IOException("The model server redirected too many times.");
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; }
            StopAsync().GetAwaiter().GetResult();
        }
    }

    internal sealed class ProcessVisionHelper : IVisionHelper
    {
        private readonly string executable, expectedHash;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 };
        private readonly object gate = new object();
        private Process process;
        private readonly StringBuilder stderr = new StringBuilder();
        internal ProcessVisionHelper(string path, string hash) { executable = path; expectedHash = hash; }
        private static string Quote(string text)
        {
            var result = new StringBuilder("\""); int slashes = 0;
            foreach (char c in text)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { result.Append('\\', slashes * 2 + 1); result.Append(c); }
                else { result.Append('\\', slashes); result.Append(c); }
                slashes = 0;
            }
            result.Append('\\', slashes * 2); return result.Append('"').ToString();
        }
        public async Task StartAsync(string modelPath, CancellationToken cancellation)
        {
            var start = new ProcessStartInfo(executable, "--model " + Quote(modelPath) + " --serve")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false), WorkingDirectory = Path.GetDirectoryName(executable)
            };
            lock (gate)
            {
                if (process != null) throw new InvalidOperationException("The inference helper is already running.");
                process = new Process { StartInfo = start };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                { if (e.Data != null) lock (stderr) { stderr.AppendLine(e.Data); if (stderr.Length > 2048) stderr.Remove(0, stderr.Length - 2048); } };
                process.Start(); process.BeginErrorReadLine();
            }
            using (cancellation.Register(Abort))
            {
                Dictionary<string, object> ready = await ReadAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (!Boolean(ready, "ready") || !Boolean(ready, "localOnly") || !String.Equals(Text(ready, "modelSha256"), expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Text(ready, "error") ?? "The local AI helper did not confirm the pinned local model.");
            }
        }
        public async Task<VisionHelperReply> AnalyzeAsync(string id, string imagePath, CancellationToken cancellation)
        {
            using (cancellation.Register(Abort))
            {
                Process active; lock (gate) active = process;
                if (active == null || active.HasExited) throw new IOException("The local AI helper has exited.");
                await active.StandardInput.WriteLineAsync(json.Serialize(new { id = id, imagePath = imagePath })).ConfigureAwait(false);
                await active.StandardInput.FlushAsync().ConfigureAwait(false);
                Dictionary<string, object> reply = await ReadAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (!String.Equals(Text(reply, "id"), id, StringComparison.Ordinal)) throw new InvalidDataException("The local AI reply does not match its requested frame.");
                if (!Boolean(reply, "ok")) return new VisionHelperReply { Ok = false, Error = Text(reply, "error") ?? "The frame could not be analyzed." };
                object value;
                if (!reply.TryGetValue("score", out value) || value == null || value is string || value is bool)
                    throw new InvalidDataException("The local AI reply has no numeric confidence score.");
                return new VisionHelperReply { Ok = true, Score = Convert.ToDouble(value, CultureInfo.InvariantCulture), Box = ReadBestBox(reply) };
            }
        }
        private static VisionBox ReadBestBox(Dictionary<string, object> reply)
        {
            object raw;
            if (!reply.TryGetValue("boxes", out raw)) return null;
            var list = raw as System.Collections.IList;
            if (list == null || list.Count == 0) return null;
            var box = list[0] as Dictionary<string, object>;
            double x1, y1, x2, y2;
            if (box == null || !Coordinate(box, "x1", out x1) || !Coordinate(box, "y1", out y1) ||
                !Coordinate(box, "x2", out x2) || !Coordinate(box, "y2", out y2) || x2 <= x1 || y2 <= y1)
                return null;
            return new VisionBox { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
        }

        private static bool Coordinate(Dictionary<string, object> box, string key, out double position)
        {
            position = 0;
            object value;
            if (!box.TryGetValue(key, out value) || value == null || value is string || value is bool)
                return false;
            return Double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out position) && position >= 0 && position <= 1;
        }

        private async Task<Dictionary<string, object>> ReadAsync()
        {
            Process active; lock (gate) active = process;
            if (active == null) throw new IOException("The local AI helper is not running.");
            string line = await active.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (line == null)
            {
                string details; lock (stderr) details = stderr.ToString().Trim();
                throw new IOException("The local AI helper closed its output." + (details.Length == 0 ? "" : " " + details));
            }
            if (line.Length > 65536) throw new InvalidDataException("The local AI reply is too large.");
            Dictionary<string, object> result = json.Deserialize<Dictionary<string, object>>(line);
            if (result == null) throw new InvalidDataException("The local AI reply is empty.");
            return result;
        }
        private static bool Boolean(Dictionary<string, object> value, string key)
        { object item; return value.TryGetValue(key, out item) && item is bool && (bool)item; }
        private static string Text(Dictionary<string, object> value, string key)
        { object item; return value.TryGetValue(key, out item) ? item as string : null; }
        public async Task StopAsync()
        {
            Process active; lock (gate) active = process;
            if (active == null) return;
            try
            {
                if (!active.HasExited)
                {
                    await active.StandardInput.WriteLineAsync(json.Serialize(new { id = "shutdown", operation = "shutdown" })).ConfigureAwait(false);
                    await active.StandardInput.FlushAsync().ConfigureAwait(false);
                    bool ended = await Task.Run(delegate { return active.WaitForExit(1000); }).ConfigureAwait(false);
                    if (!ended) Abort();
                }
            }
            catch (IOException) { Abort(); }
            catch (InvalidOperationException) { }
        }
        public void Abort()
        {
            lock (gate)
            {
                if (process == null) return;
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        public void Dispose()
        {
            Abort(); lock (gate) { if (process != null) { process.Dispose(); process = null; } }
        }
    }
}