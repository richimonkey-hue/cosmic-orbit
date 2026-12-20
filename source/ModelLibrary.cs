using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Web.Script.Serialization;

namespace PrintDesk
{
    public sealed class ModelOrigin
    {
        public string SourceUrl { get; set; }
        public string PageTitle { get; set; }
    }
    internal static class ModelLibrary
    {
        public static bool IsModel(string path)
        {
            string extension=Path.GetExtension(path);
            return String.Equals(extension,".stl",StringComparison.OrdinalIgnoreCase)||String.Equals(extension,".3mf",StringComparison.OrdinalIgnoreCase);
        }
        public static string Root { get { return Path.Combine(Program.DataFolder,"Models"); } }
        public static List<string> ImportDownload(string downloaded,string filename,ModelOrigin origin)
        {
            Directory.CreateDirectory(Root);
            string staging=Path.Combine(Program.DataFolder,"incoming",Guid.NewGuid().ToString("N"));
            string destination=Path.Combine(Root,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var relative=new List<string>();
            try
            {
                if(Path.GetExtension(filename).Equals(".zip",StringComparison.OrdinalIgnoreCase))
                {
                    using(var stream=File.OpenRead(downloaded))
                    using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                    {
                        long total=0;
                        if(zip.Entries.Count>2048)throw new InvalidDataException("This archive has too many entries.");
                        foreach(var entry in zip.Entries)
                        {
                            if(!IsModel(entry.Name))continue;
                            if(relative.Count>=200 || entry.Length>200L*1024*1024 || entry.Length>512L*1024*1024-total)
                                throw new InvalidDataException("This model archive is too large to import.");
                            // Flatten archive paths and give duplicate filenames unique prefixes.
                            string name=(relative.Count+1).ToString("000")+"_"+SafeName(entry.Name);
                            using(var source=entry.Open())
                            using(var target=File.Create(Path.Combine(staging,name)))total+=CopyBounded(source,target,Math.Min(200L*1024*1024,512L*1024*1024-total));
                            relative.Add(name);
                        }
                    }
                    if(relative.Count==0)throw new InvalidDataException("This ZIP has no STL or 3MF files.");
                }
                else
                {
                    if(!IsModel(filename))throw new InvalidDataException("Choose an STL, 3MF or ZIP model download.");
                    if(new FileInfo(downloaded).Length>200L*1024*1024)throw new InvalidDataException("Model exceeds 200 MB.");
                    string name=SafeName(filename);
                    File.Copy(downloaded,Path.Combine(staging,name));
                    relative.Add(name);
                }
                File.WriteAllText(Path.Combine(staging,"origin.json"),new JavaScriptSerializer().Serialize(origin));
                Directory.Move(staging,destination);
                return relative.Select(n=>Path.Combine(destination,n)).ToList();
            }
            finally{if(Directory.Exists(staging))Directory.Delete(staging,true);}
        }
        private static long CopyBounded(Stream source,Stream target,long limit)
        {
            var buffer=new byte[65536];int count;long total=0;
            while((count=source.Read(buffer,0,buffer.Length))>0)
            {
                total+=count;if(total>limit)throw new InvalidDataException("Expanded file exceeds the import limit.");
                target.Write(buffer,0,count);
            }
            return total;
        }
        public static string SafeName(string value)
        {
            string name=Path.GetFileName(value);
            foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
            if(String.IsNullOrWhiteSpace(name))name="model.stl";
            if(name.Length>120)name=name.Substring(0,100)+Path.GetExtension(name);
            return name;
        }
        public static ModelOrigin ReadOrigin(string model)
        {
            string path=Path.Combine(Path.GetDirectoryName(model),"origin.json");
            try{return File.Exists(path)?new JavaScriptSerializer().Deserialize<ModelOrigin>(File.ReadAllText(path)):null;}
            catch(IOException){return null;}catch(ArgumentException){return null;}
        }
    }
}
