using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Windows.Media.Media3D;

namespace PrintDesk
{
    // Import build geometry only. Never execute settings or G-code from project archives.
    internal sealed class ThreeMf
    {
        private readonly ZipArchive zip;
        private readonly Dictionary<string, XElement> parts = new Dictionary<string, XElement>();
        private readonly HashSet<string> ancestors = new HashSet<string>();
        private readonly BinaryWriter output;
        private int triangles, visits;
        private long xmlBytes;
        private static readonly CultureInfo ci = CultureInfo.InvariantCulture;
        private ThreeMf(ZipArchive zip, BinaryWriter output) { this.zip = zip; this.output = output; }

        public static void Convert(string input, string destination)
        {
            using (var stream = File.OpenRead(input))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            using (var file = new BinaryWriter(File.Create(destination)))
            {
                var reader = new ThreeMf(archive, file);
                var layout=archive.GetEntry("Metadata/model_settings.config");
                if(layout!=null && reader.Read("Metadata/model_settings.config").Descendants().Count(e=>e.Name.LocalName=="plate")>1)
                    throw new InvalidDataException("This project contains several plates. Import separate STL files or export one plate in your slicer.");
                var root = reader.Read("_rels/.rels").Elements().Single(e =>
                    ((string)e.Attribute("Type") ?? "").EndsWith("/3dmodel", StringComparison.OrdinalIgnoreCase));
                string part = Resolve("", (string)root.Attribute("Target"));
                var model = reader.Read(part);
                var ns = model.Name.Namespace;
                file.Write(new byte[84]);
                foreach (var item in model.Element(ns + "build").Elements(ns + "item"))
                {
                    if ((string)item.Attribute("printable") == "0" || (string)item.Attribute("printable") == "false") continue;
                    reader.Instance(part, item, Matrix3D.Identity);
                }
                if (reader.triangles == 0) throw new InvalidDataException("The 3MF contains no printable build geometry.");
                file.BaseStream.Position = 80;
                file.Write(reader.triangles);
            }
        }
        private static string Resolve(string parent, string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Missing 3MF part path.");
            var uri = new Uri(new Uri("https://package.invalid/" + parent), path);
            if (uri.Host != "package.invalid" || uri.Scheme != "https") throw new InvalidDataException("External 3MF links are unsupported.");
            return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        }
        private XElement Read(string path)
        {
            XElement cached;
            if (parts.TryGetValue(path, out cached)) return cached;
            var entry = zip.GetEntry(path);
            if (entry == null || (xmlBytes += entry.Length) > 128L * 1024 * 1024)
                throw new InvalidDataException("Missing or oversized 3MF model part.");
            using (var stream = entry.Open())
            using (var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128L * 1024 * 1024 }))
                cached = XElement.Load(xml);
            parts.Add(path, cached);
            return cached;
        }
        private static double Unit(XElement root)
        {
            switch ((string)root.Attribute("unit") ?? "millimeter")
            {
                case "millimeter": return 1;
                case "micron": return .001;
                case "inch": return 25.4;
                case "foot": return 304.8;
                case "centimeter": return 10;
                case "meter": return 1000;
                default: throw new InvalidDataException("Unknown 3MF measurement unit.");
            }
        }
        private void Instance(string parent, XElement reference, Matrix3D outer)
        {
            if (++visits > 100000 || ancestors.Count > 64) throw new InvalidDataException("3MF component tree is too large.");
            var link = reference.Attributes().FirstOrDefault(a => a.Name.LocalName == "path");
            string path = link == null ? parent : Resolve(parent, link.Value);
            int id = (int)reference.Attribute("objectid");
            string key = path + "#" + id;
            if (!ancestors.Add(key)) throw new InvalidDataException("Circular 3MF component reference.");
            var root = Read(path);
            var ns = root.Name.Namespace;
            var obj = root.Element(ns + "resources").Elements(ns + "object").Single(e => (int)e.Attribute("id") == id);
            var matrix = Matrix3D.Identity;
            var raw = (string)reference.Attribute("transform");
            if (raw != null)
            {
                var m = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(v => Double.Parse(v,ci)).ToArray();
                if (m.Length != 12) throw new InvalidDataException("Invalid 3MF transform.");
                double unit = Unit(Read(parent));
                matrix = new Matrix3D(m[0],m[1],m[2],0,m[3],m[4],m[5],0,m[6],m[7],m[8],0,m[9]*unit,m[10]*unit,m[11]*unit,1);
            }
            matrix.Append(outer);
            var mesh = obj.Element(ns + "mesh");
            if (mesh == null)
            {
                var components = obj.Element(ns + "components");
                if (components == null) throw new InvalidDataException("Only mesh and component objects are supported.");
                foreach (var child in components.Elements(ns + "component")) Instance(path, child, matrix);
            }
            else
            {
                double u = Unit(root);
                var points = mesh.Element(ns+"vertices").Elements(ns+"vertex").Select(v => matrix.Transform(new Point3D((double)v.Attribute("x")*u,(double)v.Attribute("y")*u,(double)v.Attribute("z")*u))).ToArray();
                foreach (var t in mesh.Element(ns+"triangles").Elements(ns+"triangle"))
                {
                    if (++triangles > 2000000) throw new InvalidDataException("3MF exceeds two million triangles.");
                    output.Write(0f); output.Write(0f); output.Write(0f);
                    bool flip = matrix.Determinant < 0;
                    Write(points[(int)t.Attribute("v1")]); Write(points[(int)t.Attribute(flip?"v3":"v2")]); Write(points[(int)t.Attribute(flip?"v2":"v3")]);
                    output.Write((ushort)0);
                }
            }
            ancestors.Remove(key);
        }
        private void Write(Point3D point) { output.Write((float)point.X); output.Write((float)point.Y); output.Write((float)point.Z); }
    }
}
