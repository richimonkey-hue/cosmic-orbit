using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Media.Media3D;

namespace PrintDesk
{
    public sealed class ToolpathSegment
    {
        public double X1, Y1, X2, Y2;
        internal int Command;
    }

    public sealed class ToolpathLayer
    {
        public double Z;
        public List<ToolpathSegment> Segments = new List<ToolpathSegment>();
    }

    // A read-only preview of positive-extrusion linear moves, never a printer-command sender.
    public sealed class GcodePreview
    {
        public List<ToolpathLayer> Layers = new List<ToolpathLayer>();
        internal int TotalCommands;
        internal int FirstObjectCommand;
        private const long MaximumFileBytes = 200L * 1024 * 1024;
        private const int MaximumSegmentsPerLayer = 100000;
        private const int MaximumSegments = 2000000;

        public static GcodePreview Load(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a G-code file.", "path");
            var info = new FileInfo(path);
            if (info.Length > MaximumFileBytes)
                throw new InvalidDataException("The layer preview supports G-code files up to 200 MB.");
            var preview = new GcodePreview();
            var layers = new SortedDictionary<double, ToolpathLayer>();
            double x = 0, y = 0, z = 0, e = 0;
            double offsetX = 0, offsetY = 0, offsetZ = 0, units = 1;
            bool relativeXyz = false, relativeE = false;
            int lineNumber = 0, segments = 0;
            using (var reader = new StreamReader(path))
            {
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    lineNumber++;
                    if (raw.Length > 65536) throw InvalidLine(lineNumber, "This line is too long for the layer preview.");
                    string comment = raw.TrimStart();
                    if (preview.FirstObjectCommand == 0 &&
                        (comment.StartsWith(";LAYER_CHANGE", StringComparison.OrdinalIgnoreCase) ||
                         comment.StartsWith(";LAYER:", StringComparison.OrdinalIgnoreCase)))
                        preview.FirstObjectCommand = preview.TotalCommands + 1;
                    string line = StripComments(raw);
                    int cursor = 0;
                    char command;
                    double code;
                    if (!ReadWord(line, ref cursor, out command, out code, lineNumber)) continue;
                    // Numbered and checksummed serial G-code files can also be previewed.
                    if (command == 'N' && !ReadWord(line, ref cursor, out command, out code, lineNumber)) continue;
                    if (command == 'G' || command == 'M') preview.TotalCommands++;
                    if (command == 'M')
                    {
                        if (code == 82) relativeE = false;
                        else if (code == 83) relativeE = true;
                        continue;
                    }
                    if (command != 'G') continue;
                    // Marlin clears the E override when G90/G91 sets the global distance mode.
                    if (code == 90) { relativeXyz = false; relativeE = false; continue; }
                    if (code == 91) { relativeXyz = true; relativeE = true; continue; }
                    if (code == 20) { units = 25.4; continue; }
                    if (code == 21) { units = 1; continue; }
                    if (code == 2 || code == 3 || code == 5)
                        throw InvalidLine(lineNumber, "This preview supports linear G0/G1 paths. Re-slice with arc fitting disabled.");
                    if (code != 0 && code != 1 && code != 92) continue;

                    double? px = null, py = null, pz = null, pe = null;
                    char letter;
                    double value;
                    while (ReadWord(line, ref cursor, out letter, out value, lineNumber))
                    {
                        double scaled = value * units;
                        if (!IsFinite(scaled)) throw InvalidLine(lineNumber, "A coordinate is outside the supported numeric range.");
                        switch (letter)
                        {
                            case 'X': px = scaled; break;
                            case 'Y': py = scaled; break;
                            case 'Z': pz = scaled; break;
                            case 'E': pe = scaled; break;
                        }
                    }
                    if (code == 92)
                    {
                        // G92 changes the logical origin; it must not draw a physical move.
                        if (px.HasValue) offsetX = x - px.Value;
                        if (py.HasValue) offsetY = y - py.Value;
                        if (pz.HasValue) offsetZ = z - pz.Value;
                        if (pe.HasValue) e = pe.Value;
                        if (!IsFinite(offsetX) || !IsFinite(offsetY) || !IsFinite(offsetZ))
                            throw InvalidLine(lineNumber, "The coordinate origin is outside the supported numeric range.");
                        continue;
                    }

                    double nextX = px.HasValue ? (relativeXyz ? x + px.Value : px.Value + offsetX) : x;
                    double nextY = py.HasValue ? (relativeXyz ? y + py.Value : py.Value + offsetY) : y;
                    double nextZ = pz.HasValue ? (relativeXyz ? z + pz.Value : pz.Value + offsetZ) : z;
                    double nextE = pe.HasValue ? (relativeE ? e + pe.Value : pe.Value) : e;
                    if (!IsFinite(nextX) || !IsFinite(nextY) || !IsFinite(nextZ) || !IsFinite(nextE))
                        throw InvalidLine(lineNumber, "A coordinate is outside the supported numeric range.");
                    double dx = nextX - x, dy = nextY - y, de = nextE - e;
                    if (!IsFinite(dx) || !IsFinite(dy) || !IsFinite(de))
                        throw InvalidLine(lineNumber, "A move is outside the supported numeric range.");
                    // Retractions, pure-E unretractions, and non-extruding Z hops are not deposited paths.
                    if (de > 0.000000001 && (Math.Abs(dx) > 0.000000001 || Math.Abs(dy) > 0.000000001))
                    {
                        // Round only enough to merge floating-point drift from relative Z increments.
                        double layerZ = Math.Round(nextZ, 6);
                        ToolpathLayer layer;
                        if (!layers.TryGetValue(layerZ, out layer))
                        {
                            layer = new ToolpathLayer { Z = layerZ };
                            layers.Add(layerZ, layer);
                        }
                        if (layer.Segments.Count >= MaximumSegmentsPerLayer)
                            throw InvalidLine(lineNumber, "A layer contains more than 100,000 extrusion segments. Simplify or re-slice the model for preview.");
                        if (segments >= MaximumSegments)
                            throw InvalidLine(lineNumber, "This preview supports up to two million extrusion segments. Simplify or re-slice the model for preview.");
                        layer.Segments.Add(new ToolpathSegment { X1 = x, Y1 = y, X2 = nextX, Y2 = nextY, Command = preview.TotalCommands });
                        segments++;
                    }
                    x = nextX; y = nextY; z = nextZ; e = nextE;
                }
            }
            foreach (var layer in layers.Values) preview.Layers.Add(layer);
            if (preview.Layers.Count == 0)
                throw new InvalidDataException("No positive-extrusion G0/G1 paths were found in this G-code file.");
            return preview;
        }

        public MeshGeometry3D BuildLayerMesh(int layerIndex)
        {
            if (layerIndex < 0 || layerIndex >= Layers.Count) throw new ArgumentOutOfRangeException("layerIndex");
            ToolpathLayer layer = Layers[layerIndex];
            if (layer.Segments.Count > MaximumSegmentsPerLayer)
                throw new InvalidDataException("A preview layer cannot contain more than 100,000 segments.");
            if (!IsFinite(layer.Z)) throw new InvalidDataException("This preview contains an invalid layer height.");
            var mesh = new MeshGeometry3D();
            double height = layer.Z + 0.08;
            if (!IsFinite(height)) throw new InvalidDataException("This preview contains an invalid layer height.");
            foreach (ToolpathSegment s in layer.Segments)
            {
                if (s == null || !IsFinite(s.X1) || !IsFinite(s.Y1) || !IsFinite(s.X2) || !IsFinite(s.Y2))
                    throw new InvalidDataException("This preview contains an invalid toolpath coordinate.");
                double dx = s.X2 - s.X1, dy = s.Y2 - s.Y1;
                if (!IsFinite(dx) || !IsFinite(dy)) throw new InvalidDataException("A preview move is outside the supported numeric range.");
                // Normalize without squaring large coordinates and overflowing.
                double extent = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (extent <= 0.000000001) continue;
                double nx = dx / extent, ny = dy / extent;
                double length = Math.Sqrt(nx * nx + ny * ny);
                double sideX = -ny / length * 0.21, sideY = nx / length * 0.21;
                int start = mesh.Positions.Count;
                mesh.Positions.Add(new Point3D(s.X1 + sideX, height, -(s.Y1 + sideY)));
                mesh.Positions.Add(new Point3D(s.X1 - sideX, height, -(s.Y1 - sideY)));
                mesh.Positions.Add(new Point3D(s.X2 - sideX, height, -(s.Y2 - sideY)));
                mesh.Positions.Add(new Point3D(s.X2 + sideX, height, -(s.Y2 + sideY)));
                for (int i = 0; i < 4; i++) mesh.Normals.Add(new Vector3D(0, 1, 0));
                mesh.TriangleIndices.Add(start); mesh.TriangleIndices.Add(start + 1); mesh.TriangleIndices.Add(start + 2);
                mesh.TriangleIndices.Add(start); mesh.TriangleIndices.Add(start + 2); mesh.TriangleIndices.Add(start + 3);
            }
            mesh.Freeze();
            return mesh;
        }

        private static string StripComments(string raw)
        {
            int semicolon = raw.IndexOf(';');
            if (semicolon >= 0) raw = raw.Substring(0, semicolon);
            int checksum = raw.IndexOf('*');
            if (checksum >= 0) raw = raw.Substring(0, checksum);
            if (raw.IndexOf('(') < 0) return raw;
            var result = new System.Text.StringBuilder(raw.Length);
            int depth = 0;
            foreach (char c in raw)
            {
                if (c == '(') { depth++; continue; }
                if (c == ')') { if (depth > 0) depth--; continue; }
                if (depth == 0) result.Append(c);
            }
            return result.ToString();
        }

        private static bool ReadWord(string line, ref int cursor, out char letter, out double value, int lineNumber)
        {
            letter = '\0'; value = 0;
            while (cursor < line.Length && Char.IsWhiteSpace(line[cursor])) cursor++;
            if (cursor >= line.Length || line[cursor] == '%') return false;
            letter = Char.ToUpperInvariant(line[cursor++]);
            if (letter < 'A' || letter > 'Z') throw InvalidLine(lineNumber, "This G-code line has an invalid word.");
            while (cursor < line.Length && Char.IsWhiteSpace(line[cursor])) cursor++;
            int start = cursor;
            if (cursor < line.Length && (line[cursor] == '+' || line[cursor] == '-')) cursor++;
            bool digit = false, dot = false;
            while (cursor < line.Length)
            {
                char c = line[cursor];
                if (c >= '0' && c <= '9') { cursor++; digit = true; }
                else if (c == '.' && !dot) { cursor++; dot = true; }
                else break;
            }
            if (!digit || !Double.TryParse(line.Substring(start, cursor - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) || !IsFinite(value))
                throw InvalidLine(lineNumber, "This G-code line contains an invalid or non-finite number.");
            return true;
        }

        private static bool IsFinite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static InvalidDataException InvalidLine(int line, string message)
        { return new InvalidDataException(String.Format(CultureInfo.InvariantCulture, "{0} (line {1})", message, line)); }
    }
}
