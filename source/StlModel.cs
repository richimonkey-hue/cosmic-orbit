using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Media.Media3D;

namespace PrintDesk
{
    public sealed class StlModel
    {
        public readonly List<Point3D> Vertices = new List<Point3D>();
        public string Path;
        public Point3D Minimum, Maximum;
        public double Width { get { return Maximum.X - Minimum.X; } }
        public double Depth { get { return Maximum.Y - Minimum.Y; } }
        public double Height { get { return Maximum.Z - Minimum.Z; } }
        public bool Fits { get { return Width <= 220 && Depth <= 220 && Height <= 250; } }
        public string Dimensions { get { return String.Format(CultureInfo.InvariantCulture,"{0:0.0} × {1:0.0} × {2:0.0} mm", Width, Depth, Height); } }
        public static StlModel Load(string path)
        {
            var info = new FileInfo(path);
            if (info.Length > 200 * 1024 * 1024) throw new InvalidDataException("Please use an STL smaller than 200 MB.");
            var model = new StlModel(); model.Path = System.IO.Path.GetFullPath(path);
            bool binary = false; uint triangles = 0;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (info.Length >= 84) { r.BaseStream.Position=80; triangles=r.ReadUInt32(); binary = 84L + triangles * 50L == info.Length; }
                if (binary)
                {
                    if (triangles > 2000000) throw new InvalidDataException("Please simplify this model to fewer than two million triangles.");
                    model.Vertices.Capacity=checked((int)triangles*3);r.BaseStream.Position=84;
                    for (uint i=0;i<triangles;i++)
                    {
                        r.ReadSingle();r.ReadSingle();r.ReadSingle();
                        for(int v=0;v<3;v++) model.Add(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                        r.ReadUInt16();
                    }
                }
            }
            if (!binary)
            {
                foreach (var line in File.ReadLines(path))
                {
                    string t=line.Trim();
                    if (t.Length<=6 || !t.StartsWith("vertex", StringComparison.OrdinalIgnoreCase) || !Char.IsWhiteSpace(t[6])) continue;
                    string[] p=t.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                    if(p.Length!=4) throw new InvalidDataException("This STL has an invalid vertex.");
                    model.Add(Double.Parse(p[1],CultureInfo.InvariantCulture),Double.Parse(p[2],CultureInfo.InvariantCulture),Double.Parse(p[3],CultureInfo.InvariantCulture));
                    if(model.Vertices.Count>6000000)throw new InvalidDataException("Please simplify this model.");
                }
            }
            if(model.Vertices.Count<3 || model.Vertices.Count%3!=0)throw new InvalidDataException("No complete triangles were found in this STL.");
            double x=Double.PositiveInfinity,y=x,z=x,xx=Double.NegativeInfinity,yy=xx,zz=xx;
            foreach(var p in model.Vertices){x=Math.Min(x,p.X);y=Math.Min(y,p.Y);z=Math.Min(z,p.Z);xx=Math.Max(xx,p.X);yy=Math.Max(yy,p.Y);zz=Math.Max(zz,p.Z);}
            model.Minimum=new Point3D(x,y,z);model.Maximum=new Point3D(xx,yy,zz);
            if(model.Width<=0 || model.Depth<=0 || model.Height<=0)throw new InvalidDataException("This STL has no printable volume.");
            return model;
        }
        private void Add(double x,double y,double z)
        {
            if(Double.IsNaN(x)||Double.IsInfinity(x)||Double.IsNaN(y)||Double.IsInfinity(y)||Double.IsNaN(z)||Double.IsInfinity(z))throw new InvalidDataException("This STL contains invalid coordinates.");
            Vertices.Add(new Point3D(x,y,z));
        }
        public StlModel TransformAndSave(double scale,double rotateX,double rotateY,double rotateZ,string output)
        {
            if(Double.IsNaN(scale)||Double.IsInfinity(scale)||scale<=0||scale>10)throw new ArgumentException("Use a scale above 0% and no more than 1000%.");
            var transform=Matrix3D.Identity;transform.Scale(new Vector3D(scale,scale,scale));
            transform.Rotate(new Quaternion(new Vector3D(1,0,0),rotateX));transform.Rotate(new Quaternion(new Vector3D(0,1,0),rotateY));transform.Rotate(new Quaternion(new Vector3D(0,0,1),rotateZ));
            double minX=Double.PositiveInfinity,minY=minX,minZ=minX,maxX=Double.NegativeInfinity,maxY=maxX;
            foreach(var v in Vertices){var p=transform.Transform(v);minX=Math.Min(minX,p.X);minY=Math.Min(minY,p.Y);minZ=Math.Min(minZ,p.Z);maxX=Math.Max(maxX,p.X);maxY=Math.Max(maxY,p.Y);}
            double cx=(minX+maxX)/2,cy=(minY+maxY)/2;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));
            using(var file=new BinaryWriter(File.Create(output))){
                var header=new byte[80];var label=System.Text.Encoding.ASCII.GetBytes("Cosmic Orbit prepared STL - millimeters");Array.Copy(label,header,label.Length);file.Write(header);file.Write((uint)(Vertices.Count/3));
                for(int i=0;i<Vertices.Count;i+=3){var a=transform.Transform(Vertices[i]);var b=transform.Transform(Vertices[i+1]);var c=transform.Transform(Vertices[i+2]);var normal=Vector3D.CrossProduct(b-a,c-a);if(normal.Length>0)normal.Normalize();file.Write((float)normal.X);file.Write((float)normal.Y);file.Write((float)normal.Z);for(int j=0;j<3;j++){var p=j==0?a:(j==1?b:c);file.Write((float)(p.X-cx));file.Write((float)(p.Y-cy));file.Write((float)(p.Z-minZ));}file.Write((ushort)0);}
            }
            return Load(output);
        }
    }
}
