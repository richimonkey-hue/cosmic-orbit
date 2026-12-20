// Dependency-free Motion-JPEG AVI recording. Video stays on this PC; no audio is recorded.
// RIFF/AVI layout: https://learn.microsoft.com/en-us/windows/win32/directshow/avi-riff-file-reference
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrintDesk
{
    public sealed class TimelapseRecorder : IDisposable
    {
        private sealed class Session
        {
            public readonly BlockingCollection<CameraFrame> Frames = new BlockingCollection<CameraFrame>(2);
            public readonly Stopwatch Clock = new Stopwatch();
            public Thread Worker;
            public string Path;
            public string Failure;
            public int Fps, IntervalSeconds, Count;
            public long NextCaptureTicks;
            public bool Accepting;
        }

        private readonly object gate = new object();
        private Session current;
        private bool disposed;
        public event Action<string> Error;
        public bool Recording { get { lock (gate) return current != null && current.Accepting; } }
        public bool Finalizing { get { lock (gate) return current != null && !current.Accepting && current.Worker != null && current.Worker.IsAlive; } }
        public int FrameCount { get { lock (gate) return current == null ? 0 : current.Count; } }
        public string OutputPath { get { lock (gate) return current == null ? null : current.Path; } }
        public TimeSpan Elapsed { get { lock (gate) return current == null ? TimeSpan.Zero : current.Clock.Elapsed; } }

        public void Start(string output, int intervalSeconds, int playbackFps)
        {
            if (String.IsNullOrWhiteSpace(output)) throw new ArgumentException("Choose a file for the timelapse.", "output");
            if (intervalSeconds < 1 || intervalSeconds > 3600) throw new ArgumentOutOfRangeException("intervalSeconds", "Capture intervals must be 1–3600 seconds.");
            if (playbackFps < 1 || playbackFps > 60) throw new ArgumentOutOfRangeException("playbackFps", "Playback must be 1–60 frames per second.");
            string path = Path.GetFullPath(output);
            if (!String.Equals(Path.GetExtension(path), ".avi", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use an .avi filename for the built-in timelapse video.", "output");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("TimelapseRecorder");
                if (current != null && (current.Accepting || (current.Worker != null && current.Worker.IsAlive)))
                    throw new InvalidOperationException("Stop the current timelapse and wait for it to finish saving first.");
                var session = new Session { Path = path, Fps = playbackFps, IntervalSeconds = intervalSeconds, Accepting = true };
                session.Worker = new Thread(new ThreadStart(delegate { Encode(session); }));
                session.Worker.IsBackground = true;
                session.Worker.Name = "Cosmic Orbit timelapse encoder";
                session.Worker.SetApartmentState(ApartmentState.STA);
                current = session;
                session.Clock.Start();
                session.Worker.Start();
            }
        }

        // The camera callback never waits for disk I/O or JPEG encoding. At most two
        // selected frames are queued; an overloaded encoder skips a sample instead.
        public void OfferFrame(CameraFrame frame)
        {
            Session session;
            lock (gate)
            {
                session = current;
                if (session == null || !session.Accepting) return;
                long now = session.Clock.ElapsedTicks;
                if (now < session.NextCaptureTicks) return;
                session.NextCaptureTicks = now + checked((long)session.IntervalSeconds * Stopwatch.Frequency);
                if (session.Frames.Count >= 2) return;
            }
            try
            {
                ValidateFrame(frame);
                int length = checked(frame.Stride * frame.Height);
                var copy = new CameraFrame { Width = frame.Width, Height = frame.Height, Stride = frame.Stride, TimestampUtc = frame.TimestampUtc, Pixels = new byte[length] };
                Buffer.BlockCopy(frame.Pixels, 0, copy.Pixels, 0, length);
                try { session.Frames.TryAdd(copy); }
                catch (InvalidOperationException) { /* Stop completed while this frame was being copied. */ }
            }
            catch (Exception ex)
            {
                Fail(session, "The timelapse stopped because a camera frame was invalid: " + ex.Message);
            }
        }

        public void Stop()
        {
            Session session;
            lock (gate)
            {
                session = current;
                if (session == null) return;
                session.Accepting = false;
                session.Clock.Stop();
                if (!session.Frames.IsAddingCompleted) session.Frames.CompleteAdding();
            }
            if (session.Worker != Thread.CurrentThread && !session.Worker.Join(20000))
                throw new IOException("The timelapse is still finishing its last disk write. Wait before closing the app or starting another recording.");
        }

        private void Encode(Session session)
        {
            MjpegAviWriter movie = null;
            string failure = null;
            try
            {
                foreach (CameraFrame frame in session.Frames.GetConsumingEnumerable())
                {
                    if (movie == null) movie = new MjpegAviWriter(session.Path, frame.Width, frame.Height, session.Fps);
                    if (frame.Width != movie.Width || frame.Height != movie.Height)
                        throw new InvalidDataException("The camera changed resolution. The frames already recorded have been saved; start a new timelapse for the new size.");
                    byte[] jpeg = EncodeJpeg(frame, 85);
                    if (!movie.TryWriteFrame(jpeg))
                    {
                        failure = "Timelapse recording reached the AVI size limit. Its completed video has been saved; start another recording to continue.";
                        break;
                    }
                    lock (gate) session.Count++;
                }
                if (movie == null) failure = session.Failure ?? "No camera frames were received, so no new timelapse video was created.";
            }
            catch (Exception ex)
            {
                failure = "Timelapse recording stopped: " + ex.Message;
            }
            finally
            {
                lock (gate)
                {
                    session.Accepting = false;
                    session.Clock.Stop();
                    if (!session.Frames.IsAddingCompleted) session.Frames.CompleteAdding();
                }
                if (movie != null)
                {
                    try { movie.Dispose(); }
                    catch (Exception ex) { failure = "The timelapse could not finish saving. Check available disk space and the output drive. " + ex.Message; }
                }
                // Keep the completed collection available so a concurrent Stop can
                // safely query completion. It is reclaimed with the finished session.
                if (failure != null && failure != session.Failure) RaiseError(failure);
            }
        }

        private void Fail(Session session, string message)
        {
            lock (gate)
            {
                session.Accepting = false;
                session.Failure = message;
                session.Clock.Stop();
                if (!session.Frames.IsAddingCompleted) session.Frames.CompleteAdding();
            }
            RaiseError(message);
        }

        private void RaiseError(string text)
        {
            Action<string> handler = Error;
            if (handler != null) { try { handler(text); } catch { } }
        }

        public static void SaveJpeg(CameraFrame frame, string path)
        {
            byte[] jpeg = EncodeJpeg(frame, 90);
            string output = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            using (var file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.Read))
                file.Write(jpeg, 0, jpeg.Length);
        }

        private static byte[] EncodeJpeg(CameraFrame frame, int quality)
        {
            ValidateFrame(frame);
            BitmapSource image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null, frame.Pixels, frame.Stride);
            image.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var memory = new MemoryStream()) { encoder.Save(memory); return memory.ToArray(); }
        }

        private static void ValidateFrame(CameraFrame frame)
        {
            if (frame == null || frame.Pixels == null) throw new InvalidDataException("No camera image is available.");
            if (frame.Width < 1 || frame.Height < 1 || frame.Width > 8192 || frame.Height > 8192)
                throw new InvalidDataException("The camera image dimensions are not supported.");
            if (frame.Stride < checked(frame.Width * 3) || (long)frame.Stride * frame.Height > frame.Pixels.Length)
                throw new InvalidDataException("The camera image buffer is incomplete.");
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; }
            Stop();
        }
    }

    // A single, bounded AVI 1.0 file. Frames are independently decodable JPEGs;
    // headers are checkpointed after every frame, and idx1 is written on Stop.
    internal sealed class MjpegAviWriter : IDisposable
    {
        internal readonly int Width, Height;
        private const long MaximumFileBytes = 1900000000L;
        private readonly FileStream stream;
        private readonly BinaryWriter writer;
        private readonly int fps;
        private readonly long maximumBytes;
        private readonly List<IndexEntry> index = new List<IndexEntry>();
        private long mainFrames, mainBuffer, mainMaxBytes, mainFlags, streamFrames, streamBuffer, moviSize, moviType;
        private int maximumFrame;
        private bool closed;
        private struct IndexEntry { public uint Offset, Length; }

        internal MjpegAviWriter(string path, int width, int height, int rate) : this(path, width, height, rate, MaximumFileBytes) { }

        internal MjpegAviWriter(string path, int width, int height, int rate, long sizeLimit)
        {
            if (width < 1 || height < 1 || width > 8192 || height > 8192 || rate < 1 || rate > 60 || sizeLimit < 1024 || sizeLimit > MaximumFileBytes)
                throw new ArgumentOutOfRangeException("width", "Invalid video dimensions, playback rate, or AVI size limit.");
            Width = width; Height = height; fps = rate; maximumBytes = sizeLimit;
            stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            writer = new BinaryWriter(stream, Encoding.ASCII);
            try { WriteHeader(); }
            catch { writer.Dispose(); throw; }
        }

        private void Four(string code) { writer.Write(Encoding.ASCII.GetBytes(code)); }
        private long BeginList(string kind) { Four("LIST"); long size = stream.Position; writer.Write(0u); Four(kind); return size; }
        private void EndList(long size) { Patch(size, checked((uint)(stream.Position - size - 4))); }
        private void Patch(long position, uint value) { long back = stream.Position; stream.Position = position; writer.Write(value); stream.Position = back; }

        private void WriteHeader()
        {
            Four("RIFF"); writer.Write(0u); Four("AVI ");
            long hdrl = BeginList("hdrl");
            Four("avih"); writer.Write(56u);
            writer.Write((uint)Math.Round(1000000.0 / fps));
            mainMaxBytes = stream.Position; writer.Write(0u);
            writer.Write(0u);
            mainFlags = stream.Position; writer.Write(0u);
            mainFrames = stream.Position; writer.Write(0u);
            writer.Write(0u); writer.Write(1u);
            mainBuffer = stream.Position; writer.Write(0u);
            writer.Write((uint)Width); writer.Write((uint)Height);
            for (int i = 0; i < 4; i++) writer.Write(0u);
            long strl = BeginList("strl");
            Four("strh"); writer.Write(56u); Four("vids"); Four("MJPG");
            writer.Write(0u); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write(0u);
            writer.Write(1u); writer.Write((uint)fps); writer.Write(0u);
            streamFrames = stream.Position; writer.Write(0u);
            streamBuffer = stream.Position; writer.Write(0u);
            writer.Write(0xffffffffu); writer.Write(0u);
            writer.Write((short)0); writer.Write((short)0); writer.Write((short)Width); writer.Write((short)Height);
            Four("strf"); writer.Write(40u); writer.Write(40u);
            writer.Write(Width); writer.Write(Height); writer.Write((ushort)1); writer.Write((ushort)24); Four("MJPG");
            writer.Write(checked((uint)((long)Width * Height * 3))); writer.Write(0); writer.Write(0); writer.Write(0u); writer.Write(0u);
            EndList(strl); EndList(hdrl);
            Four("LIST"); moviSize = stream.Position; writer.Write(4u); moviType = stream.Position; Four("movi");
            Checkpoint();
        }

        internal bool TryWriteFrame(byte[] jpeg)
        {
            if (closed) throw new ObjectDisposedException("MjpegAviWriter");
            long future = stream.Position + 8L + jpeg.Length + (jpeg.Length & 1) + 8L + (index.Count + 1L) * 16L;
            if (future > maximumBytes) return false;
            uint offset = checked((uint)(stream.Position - moviType));
            Four("00dc"); writer.Write((uint)jpeg.Length); writer.Write(jpeg);
            if ((jpeg.Length & 1) != 0) writer.Write((byte)0);
            index.Add(new IndexEntry { Offset = offset, Length = (uint)jpeg.Length });
            maximumFrame = Math.Max(maximumFrame, jpeg.Length);
            Checkpoint();
            return true;
        }

        private void Checkpoint()
        {
            Patch(4, checked((uint)(stream.Position - 8)));
            Patch(moviSize, checked((uint)(stream.Position - moviType)));
            Patch(mainFrames, (uint)index.Count); Patch(streamFrames, (uint)index.Count);
            Patch(mainBuffer, (uint)maximumFrame); Patch(streamBuffer, (uint)maximumFrame);
            Patch(mainMaxBytes, (uint)Math.Min(UInt32.MaxValue, (long)maximumFrame * fps));
            writer.Flush(); stream.Flush(true);
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try
            {
                // Final movi size excludes the index which follows it.
                Patch(moviSize, checked((uint)(stream.Position - moviType)));
                Four("idx1"); writer.Write(checked((uint)(index.Count * 16L)));
                foreach (IndexEntry entry in index) { Four("00dc"); writer.Write(0x10u); writer.Write(entry.Offset); writer.Write(entry.Length); }
                Patch(mainFlags, 0x10u); Patch(4, checked((uint)(stream.Position - 8)));
                writer.Flush(); stream.Flush(true);
            }
            finally { writer.Dispose(); }
        }
    }
}
