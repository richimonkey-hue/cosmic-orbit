using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PrintDesk;

static class OrientationTests
{
    static int passed;
    static void Assert(bool result, string message) { if (!result) throw new Exception(message); }
    static CameraFrame Fixture()
    {
        byte[] pixels = new byte[24];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 238;
        for (int y = 0; y < 2; y++) for (int x = 0; x < 3; x++)
        {
            byte id = (byte)(1 + y * 3 + x); int p = y * 12 + x * 3;
            pixels[p] = id; pixels[p + 1] = (byte)(10 + id); pixels[p + 2] = (byte)(20 + id);
        }
        return new CameraFrame { Width = 3, Height = 2, Stride = 12, Pixels = pixels,
            TimestampUtc = new DateTime(2026, 11, 5, 12, 34, 56, DateTimeKind.Utc) };
    }
    static void Match(CameraFrame actual, string expected, DateTime time, bool cleanPadding)
    {
        string[] rows = expected.Split(';'); int width = rows[0].Split(',').Length;
        Assert(actual.Width == width && actual.Height == rows.Length, "Wrong oriented dimensions for " + expected);
        Assert(actual.Stride == ((width * 3 + 3) & ~3), "Wrong padded stride");
        Assert(actual.Pixels.Length >= actual.Stride * actual.Height, "Short output buffer");
        Assert(actual.TimestampUtc == time && actual.TimestampUtc.Kind == time.Kind, "Timestamp changed");
        for (int y = 0; y < rows.Length; y++)
        {
            string[] values = rows[y].Split(',');
            for (int x = 0; x < width; x++)
            {
                byte id = Byte.Parse(values[x], CultureInfo.InvariantCulture); int p = y * actual.Stride + x * 3;
                Assert(actual.Pixels[p] == id && actual.Pixels[p + 1] == 10 + id && actual.Pixels[p + 2] == 20 + id,
                    "Wrong BGR pixel at " + x + "," + y + " for " + expected);
            }
            if (cleanPadding) for (int p = width * 3; p < actual.Stride; p++) Assert(actual.Pixels[y * actual.Stride + p] == 0, "Output padding was not cleared");
        }
    }
    static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { passed++; return; } throw new Exception("Expected " + typeof(T).Name); }
    static void PersistedOrientation()
    {
        string folder = Path.Combine(Path.GetTempPath(), "CosmicOrbit-camera-" + Guid.NewGuid().ToString("N"));
        Assert(CameraOrientation.LoadPreference(folder) == 0, "Missing data folder should use normal orientation"); passed++;
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "camera-orientation.txt");
            Assert(CameraOrientation.LoadPreference(folder) == 0, "Missing setting should use normal orientation"); passed++;
            CameraOrientation.SavePreference(folder, 13);
            Assert(File.ReadAllText(path) == "13" && CameraOrientation.LoadPreference(folder) == 13, "Rotation and flip did not survive a fresh load"); passed++;
            CameraFrame raw = Fixture();
            int bits = CameraOrientation.LoadPreference(folder);
            Match(CameraOrientation.Apply(raw, (bits & 1) != 0, (bits & 2) != 0, bits >> 2), "6,3;5,2;4,1", raw.TimestampUtc, true); passed++;
            File.WriteAllText(path, "  7\r\n");
            Assert(CameraOrientation.LoadPreference(folder) == 7, "Old 0.9.x setting should load"); passed++;
            CameraOrientation.SavePreference(folder, 0);
            Assert(File.ReadAllText(path) == "0" && CameraOrientation.LoadPreference(folder) == 0, "Reset did not survive a fresh load"); passed++;
            Reject<ArgumentOutOfRangeException>(() => CameraOrientation.SavePreference(folder, 16));
            Assert(File.ReadAllText(path) == "0", "Invalid write overwrote the last good setting"); passed++;
            foreach (string invalid in new[] { "junk", "-1", "16", "4.0", "", "2147483648" })
            {
                File.WriteAllText(path, invalid);
                Assert(CameraOrientation.LoadPreference(folder) == 0, "Bad data should use normal orientation"); passed++;
            }
            Assert(Directory.GetFiles(folder).Length == 1, "Temporary settings file was left behind"); passed++;
        }
        finally { Directory.Delete(folder, true); }
    }
    public static int Main()
    {
        try
        {
            // Literal expected matrices; these do not derive expectations from the transformation code.
            var expected = new Dictionary<string, string> {
                {"0nn","1,2,3;4,5,6"}, {"0hn","3,2,1;6,5,4"}, {"0nv","4,5,6;1,2,3"}, {"0hv","6,5,4;3,2,1"},
                {"1nn","4,1;5,2;6,3"}, {"1hn","1,4;2,5;3,6"}, {"1nv","6,3;5,2;4,1"}, {"1hv","3,6;2,5;1,4"},
                {"2nn","6,5,4;3,2,1"}, {"2hn","4,5,6;1,2,3"}, {"2nv","3,2,1;6,5,4"}, {"2hv","1,2,3;4,5,6"},
                {"3nn","3,6;2,5;1,4"}, {"3hn","6,3;5,2;4,1"}, {"3nv","1,4;2,5;3,6"}, {"3hv","4,1;5,2;6,3"}
            };
            CameraFrame original = Fixture(); byte[] before = (byte[])original.Pixels.Clone();
            foreach (var entry in expected)
            {
                int turns = entry.Key[0] - '0'; bool h = entry.Key[1] == 'h', v = entry.Key[2] == 'v';
                CameraFrame actual = CameraOrientation.Apply(original, h, v, turns);
                Match(actual, entry.Value, original.TimestampUtc, entry.Key != "0nn");
                Assert(entry.Key == "0nn" ? Object.ReferenceEquals(original, actual) : !Object.ReferenceEquals(original.Pixels, actual.Pixels), "Incorrect buffer ownership");
                Console.WriteLine("PASS literal " + entry.Key + " = " + entry.Value); passed++;
            }
            for (int i = 0; i < before.Length; i++) Assert(before[i] == original.Pixels[i], "Original frame mutated"); passed++;
            Match(CameraOrientation.Apply(CameraOrientation.Apply(original, false, false, 1), false, false, 3), "1,2,3;4,5,6", original.TimestampUtc, true); passed++;
            CameraFrame four = original; for (int i = 0; i < 4; i++) four = CameraOrientation.Apply(four, false, false, 1);
            Match(four, "1,2,3;4,5,6", original.TimestampUtc, true); passed++;
            Match(CameraOrientation.Apply(CameraOrientation.Apply(original, true, false, 0), true, false, 0), "1,2,3;4,5,6", original.TimestampUtc, true); passed++;
            Match(CameraOrientation.Apply(CameraOrientation.Apply(original, false, true, 0), false, true, 0), "1,2,3;4,5,6", original.TimestampUtc, true); passed++;
            Reject<ArgumentNullException>(() => CameraOrientation.Apply(null, false, false, 0));
            Reject<ArgumentOutOfRangeException>(() => CameraOrientation.Apply(original, false, false, -1));
            Reject<ArgumentOutOfRangeException>(() => CameraOrientation.Apply(original, false, false, 4));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = 0, Height = 2, Stride = 12, Pixels = new byte[24] }, false, false, 0));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = 3, Height = -2, Stride = 12, Pixels = new byte[24] }, false, false, 0));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = 3, Height = 2, Stride = 8, Pixels = new byte[24] }, false, false, 0));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = 3, Height = 2, Stride = 12, Pixels = new byte[23] }, false, false, 0));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = Int32.MaxValue, Height = Int32.MaxValue, Stride = Int32.MaxValue, Pixels = new byte[1] }, false, false, 0));
            Reject<ArgumentException>(() => CameraOrientation.Apply(new CameraFrame { Width = 1, Height = 1, Stride = 4, Pixels = null }, false, false, 0));
            PersistedOrientation();
            Console.WriteLine("ALL " + passed + " ORIENTATION CHECKS PASSED. Synthetic BGR frames only.");
            Directory.CreateDirectory("work/printdesk"); File.WriteAllText("work/printdesk/orientation-results.json", "{\"passed\":true,\"checks\":" + passed + ",\"literal_matrices\":16,\"camera_accessed\":false}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
