// Independent local inference adapter. No Obico server code is incorporated.
// Model origin: https://github.com/TheSpaghettiDetective/obico-server/tree/release/ml_api/model
// Microsoft ONNX Runtime: https://onnxruntime.ai/docs/get-started/with-csharp.html
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CosmicOrbit.Vision
{
    public sealed class Detection
    {
        public double x1, y1, x2, y2, confidence;
    }
    public sealed class Analysis
    {
        public string id;
        public bool ok;
        public double score;
        public List<Detection> boxes;
        public long elapsedMs;
        public string error;
    }
    public sealed class LocalFailureDetector : IDisposable
    {
        public const string ModelUrl = "https://www.obico.io/static_pub/ml-models/model-weights-5a6b1be1fa.onnx";
        public const string ModelSha256 = "0a6ebd8e30dbf6a450c50f9c0a5406f04ba7eb1c99fd5996e888c78bb383b9aa";
        public const long ModelBytes = 202223918;
        public const int InputWidth = 416, InputHeight = 416;
        private readonly InferenceSession session;
        private bool disposed;
        public LocalFailureDetector(string modelPath)
        {
            VerifyModel(modelPath);
            using (var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 })
                session = new InferenceSession(Path.GetFullPath(modelPath), options);
            try
            {
                RequireShape(session.InputMetadata, "input", new[] { 1, 3, 416, 416 });
                RequireShape(session.OutputMetadata, "boxes", new[] { 1, 845, 1, 4 });
                RequireShape(session.OutputMetadata, "confs", new[] { 1, 845, 1 });
            }
            catch { session.Dispose(); throw; }
        }
        private static void RequireShape(IReadOnlyDictionary<string, NodeMetadata> metadata, string name, int[] dimensions)
        {
            NodeMetadata value;
            if (!metadata.TryGetValue(name, out value) || value.ElementType != typeof(float) || !value.Dimensions.SequenceEqual(dimensions))
                throw new InvalidDataException("The local AI model has an unexpected tensor format: " + name + ".");
        }
        public static void VerifyModel(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Install the official local AI model before enabling detection.", path);
            if (new FileInfo(path).Length != ModelBytes) throw new InvalidDataException("The local AI model is incomplete or is not the supported model.");
            string digest;
            using (var input = File.OpenRead(path)) using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
            if (!String.Equals(digest, ModelSha256, StringComparison.Ordinal)) throw new InvalidDataException("The local AI model failed its SHA-256 verification. Download the official model again.");
        }
        public Analysis Analyze(string imagePath, string id)
        {
            if (disposed) throw new ObjectDisposedException("LocalFailureDetector");
            var clock = Stopwatch.StartNew();
            float[] values = ReadImageTensor(imagePath);
            var tensor = new DenseTensor<float>(values, new[] { 1, 3, InputHeight, InputWidth });
            var input = NamedOnnxValue.CreateFromTensor("input", tensor);
            using (var output = session.Run(new[] { input }))
            {
                float[] boxes = output.First(o => o.Name == "boxes").AsEnumerable<float>().ToArray();
                float[] confidences = output.First(o => o.Name == "confs").AsEnumerable<float>().ToArray();
                double maximum;
                var detections = Decode(boxes, confidences, out maximum);
                return new Analysis { id = id, ok = true, score = maximum, boxes = detections, elapsedMs = clock.ElapsedMilliseconds };
            }
        }
        public static float[] ReadImageTensor(string imagePath)
        {
            if (String.IsNullOrWhiteSpace(imagePath)) throw new ArgumentException("A local imagePath is required.");
            string full = Path.GetFullPath(imagePath);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new InvalidDataException("Only an image on a local drive may be analyzed.");
            string extension = Path.GetExtension(full).ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png" && extension != ".bmp")
                throw new InvalidDataException("Choose a local JPEG, PNG, or BMP camera frame.");
            var file = new FileInfo(full);
            if (!file.Exists) throw new FileNotFoundException("The local camera frame was not found.", full);
            if (file.Length == 0 || file.Length > 32L * 1024 * 1024) throw new InvalidDataException("The local image must be nonempty and no larger than 32 MB.");
            using (var original = new Bitmap(full))
            {
                if (original.Width < 1 || original.Height < 1 || original.Width > 8192 || original.Height > 8192)
                    throw new InvalidDataException("The camera image dimensions are not supported.");
                using (var rgb = new Bitmap(original.Width, original.Height, PixelFormat.Format24bppRgb))
                {
                    using (var graphics = Graphics.FromImage(rgb)) { graphics.Clear(Color.Black); graphics.DrawImageUnscaled(original, 0, 0); }
                    var rectangle = new Rectangle(0, 0, rgb.Width, rgb.Height);
                    BitmapData locked = rgb.LockBits(rectangle, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        int stride = checked(rgb.Width * 3);
                        byte[] pixels = new byte[checked(stride * rgb.Height)];
                        for (int y = 0; y < rgb.Height; y++) Marshal.Copy(IntPtr.Add(locked.Scan0, checked(y * locked.Stride)), pixels, y * stride, stride);
                        return PreprocessBgr(pixels, rgb.Width, rgb.Height, stride);
                    }
                    finally { rgb.UnlockBits(locked); }
                }
            }
        }
        // Bilinear half-pixel resize, BGR -> RGB, channels-first float32 in [0,1].
        public static float[] PreprocessBgr(byte[] pixels, int width, int height, int stride)
        {
            if (pixels == null || width < 1 || height < 1 || width > 8192 || height > 8192 || stride < (long)width * 3 || (long)stride * height > pixels.Length)
                throw new InvalidDataException("The camera image buffer is invalid.");
            const int plane = InputWidth * InputHeight;
            var tensor = new float[3 * plane];
            for (int y = 0; y < InputHeight; y++)
            {
                double sampleY = (y + .5) * height / InputHeight - .5;
                int y0 = (int)Math.Floor(sampleY), y1 = y0 + 1; double fy = sampleY - y0;
                y0 = Math.Max(0, Math.Min(height - 1, y0)); y1 = Math.Max(0, Math.Min(height - 1, y1));
                for (int x = 0; x < InputWidth; x++)
                {
                    double sampleX = (x + .5) * width / InputWidth - .5;
                    int x0 = (int)Math.Floor(sampleX), x1 = x0 + 1; double fx = sampleX - x0;
                    x0 = Math.Max(0, Math.Min(width - 1, x0)); x1 = Math.Max(0, Math.Min(width - 1, x1));
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int bgr = 2 - channel;
                        double upper = pixels[y0 * stride + x0 * 3 + bgr] * (1 - fx) + pixels[y0 * stride + x1 * 3 + bgr] * fx;
                        double lower = pixels[y1 * stride + x0 * 3 + bgr] * (1 - fx) + pixels[y1 * stride + x1 * 3 + bgr] * fx;
                        double value = Math.Round(upper * (1 - fy) + lower * fy, MidpointRounding.AwayFromZero);
                        tensor[channel * plane + y * InputWidth + x] = (float)(value / 255.0);
                    }
                }
            }
            return tensor;
        }
        public static List<Detection> Decode(float[] boxes, float[] confidences, out double maximum)
        {
            if (boxes == null || confidences == null || confidences.Length != 845 || boxes.Length != confidences.Length * 4)
                throw new InvalidDataException("The AI model returned invalid output dimensions.");
            maximum = 0;
            var candidates = new List<Detection>();
            for (int i = 0; i < confidences.Length; i++)
            {
                double confidence = confidences[i];
                if (!Finite(confidence) || confidence < 0 || confidence > 1) throw new InvalidDataException("The AI model returned an invalid confidence.");
                for (int j = 0; j < 4; j++) if (!Finite(boxes[i * 4 + j])) throw new InvalidDataException("The AI model returned an invalid bounding box.");
                var box = new Detection { x1 = Clamp(boxes[i * 4]), y1 = Clamp(boxes[i * 4 + 1]), x2 = Clamp(boxes[i * 4 + 2]), y2 = Clamp(boxes[i * 4 + 3]), confidence = confidence };
                if (box.x2 <= box.x1 || box.y2 <= box.y1) continue;
                maximum = Math.Max(maximum, confidence);
                if (confidence >= .05) candidates.Add(box);
            }
            candidates.Sort(delegate(Detection a, Detection b) { return b.confidence.CompareTo(a.confidence); });
            var kept = new List<Detection>();
            foreach (var candidate in candidates)
            {
                if (kept.Any(previous => Overlap(previous, candidate) > .45)) continue;
                kept.Add(candidate); if (kept.Count == 20) break;
            }
            return kept;
        }
        private static double Overlap(Detection a, Detection b)
        {
            double intersection = Math.Max(0, Math.Min(a.x2, b.x2) - Math.Max(a.x1, b.x1)) * Math.Max(0, Math.Min(a.y2, b.y2) - Math.Max(a.y1, b.y1));
            double areaA = (a.x2 - a.x1) * (a.y2 - a.y1), areaB = (b.x2 - b.x1) * (b.y2 - b.y1);
            return intersection / (areaA + areaB - intersection);
        }
        private static double Clamp(double value) { return Math.Max(0, Math.Min(1, value)); }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        public void Dispose() { if (disposed) return; disposed = true; session.Dispose(); }
    }
}
