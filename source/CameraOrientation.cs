using System;
using System.Globalization;
using System.IO;

namespace PrintDesk
{
    // Applies the same orientation to preview, snapshots, and recorded frames.
    // Input and output rows are top-down BGR24. Rotation precedes display-space flips.
    public static class CameraOrientation
    {
        private const string PreferenceFileName = "camera-orientation.txt";

        // Preserve the 0.9.x on-disk format; only whole values in the 4-bit range are valid.
        internal static int LoadPreference(string dataFolder)
        {
            string value;
            try { value = File.ReadAllText(Path.Combine(dataFolder, PreferenceFileName)); }
            catch (FileNotFoundException) { return 0; }
            catch (DirectoryNotFoundException) { return 0; }
            int bits;
            return Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out bits)
                && bits >= 0 && bits <= 15 ? bits : 0;
        }

        // Put the complete value in place atomically so a failed write leaves the last good value intact.
        internal static void SavePreference(string dataFolder, int bits)
        {
            if (bits < 0 || bits > 15) throw new ArgumentOutOfRangeException("bits");
            string path = Path.Combine(dataFolder, PreferenceFileName);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, bits.ToString(CultureInfo.InvariantCulture));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static CameraFrame Apply(CameraFrame frame, bool horizontal, bool vertical, int clockwiseQuarterTurns)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            if (clockwiseQuarterTurns < 0 || clockwiseQuarterTurns > 3)
                throw new ArgumentOutOfRangeException("clockwiseQuarterTurns", "Use zero, one, two, or three clockwise quarter turns.");
            if (frame.Width <= 0 || frame.Height <= 0 || frame.Stride <= 0 || frame.Pixels == null)
                throw new ArgumentException("The camera frame must have positive dimensions, a stride, and pixel data.", "frame");
            long sourceRowBytes = (long)frame.Width * 3;
            long sourceLength = (long)frame.Stride * frame.Height;
            if (sourceRowBytes > Int32.MaxValue || frame.Stride < sourceRowBytes || sourceLength > frame.Pixels.Length)
                throw new ArgumentException("The camera frame's dimensions and stride exceed its pixel buffer.", "frame");
            if (!horizontal && !vertical && clockwiseQuarterTurns == 0) return frame;

            bool swapped = clockwiseQuarterTurns == 1 || clockwiseQuarterTurns == 3;
            int width = swapped ? frame.Height : frame.Width;
            int height = swapped ? frame.Width : frame.Height;
            long rowBytes = (long)width * 3;
            long strideValue = (rowBytes + 3) & ~3L;
            long length = strideValue * height;
            if (strideValue > Int32.MaxValue || length > Int32.MaxValue)
                throw new ArgumentException("The oriented camera frame is too large.", "frame");
            int stride = (int)strideValue;
            byte[] pixels = new byte[(int)length];
            for (int y = 0; y < height; y++)
            {
                int rotatedY = vertical ? height - 1 - y : y;
                for (int x = 0; x < width; x++)
                {
                    int rotatedX = horizontal ? width - 1 - x : x;
                    int sourceX, sourceY;
                    switch (clockwiseQuarterTurns)
                    {
                        case 1: sourceX = rotatedY; sourceY = frame.Height - 1 - rotatedX; break;
                        case 2: sourceX = frame.Width - 1 - rotatedX; sourceY = frame.Height - 1 - rotatedY; break;
                        case 3: sourceX = frame.Width - 1 - rotatedY; sourceY = rotatedX; break;
                        default: sourceX = rotatedX; sourceY = rotatedY; break;
                    }
                    int source = sourceY * frame.Stride + sourceX * 3;
                    int destination = y * stride + x * 3;
                    pixels[destination] = frame.Pixels[source];
                    pixels[destination + 1] = frame.Pixels[source + 1];
                    pixels[destination + 2] = frame.Pixels[source + 2];
                }
            }
            return new CameraFrame { Pixels = pixels, Width = width, Height = height, Stride = stride, TimestampUtc = frame.TimestampUtc };
        }
    }
}
