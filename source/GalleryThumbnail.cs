using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PrintDesk
{
    internal static class GalleryThumbnail
    {
        public static ImageSource Create(FileInfo file)
        {
            if (file.Extension.Equals(".3mf", StringComparison.OrdinalIgnoreCase))
            {
                using (var stream=file.OpenRead())
                using (var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                {
                    var entry=zip.Entries.Where(e=>e.Length>0 && e.Length<4000000 &&
                        e.FullName.StartsWith("Metadata/",StringComparison.OrdinalIgnoreCase) &&
                        e.Name.EndsWith(".png",StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e=>e.Name.Equals("thumbnail.png",StringComparison.OrdinalIgnoreCase)?0:
                            e.Name.Equals("plate_1.png",StringComparison.OrdinalIgnoreCase)?1:2).FirstOrDefault();
                    if(entry==null)return null;
                    using(var input=entry.Open())
                    {
                        var bitmap=new BitmapImage();
                        bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelWidth=248;
                        bitmap.StreamSource=input;bitmap.EndInit();bitmap.Freeze();return bitmap;
                    }
                }
            }
            using(var reader=new BinaryReader(file.OpenRead()))
            {
                if(file.Length<84)return null;
                reader.BaseStream.Position=80;
                uint count=reader.ReadUInt32();
                if(count==0||84L+count*50L!=file.Length)return null;
                var faces=new List<Point3D[]>();
                int step=Math.Max(1,(int)Math.Ceiling(count/2400.0));
                for(long n=0;n<count;n+=step)
                {
                    reader.BaseStream.Position=84+n*50+12;
                    faces.Add(new[]{ReadPoint(reader),ReadPoint(reader),ReadPoint(reader)});
                }
                return DrawFaces(faces);

            }
        }
        private static Point3D ReadPoint(BinaryReader reader)
        {
            double x=reader.ReadSingle(),y=reader.ReadSingle(),z=reader.ReadSingle();
            if(Double.IsNaN(x+y+z)||Double.IsInfinity(x+y+z))throw new InvalidDataException("Invalid vertex");
            return new Point3D(x,y,z);
        }
        private static ImageSource DrawFaces(IEnumerable<Point3D[]> faces)
        {
            var drawing=new DrawingGroup();
            var light=new Vector3D(-.3,-.5,.8);light.Normalize();
            using(var context=drawing.Open())
            {
                foreach(var face in faces.OrderBy(f=>f.Sum(v=>v.X+v.Y+v.Z)))
                {
                    var normal=Vector3D.CrossProduct(face[1]-face[0],face[2]-face[0]);
                    if(normal.Length>0)normal.Normalize();
                    double shade=.65+.35*Math.Abs(Vector3D.DotProduct(normal,light));
                    var fill=new SolidColorBrush(Color.FromRgb((byte)(170*shade),(byte)(202*shade),(byte)(190*shade)));
                    fill.Freeze();
                    var triangle=new StreamGeometry();
                    using(var shape=triangle.Open())
                    {
                        shape.BeginFigure(Project(face[0]),true,true);
                        shape.LineTo(Project(face[1]),true,false);shape.LineTo(Project(face[2]),true,false);
                    }
                    triangle.Freeze();context.DrawGeometry(fill,null,triangle);
                }
            }
            drawing.Freeze();var image=new DrawingImage(drawing);image.Freeze();return image;
        }
        private static Point Project(Point3D point){return new Point((point.X-point.Y)*.866,(point.X+point.Y)*.5-point.Z);}
    }
}
