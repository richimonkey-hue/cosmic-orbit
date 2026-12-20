using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PrintDesk
{
    // Standalone test host; compiled separately from the desktop entry point.
    public static class Program
    {
        public static string DataFolder {get;private set;}
        private static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
        private static void Add(ZipArchive zip,string name,string data)
        {using(var writer=new StreamWriter(zip.CreateEntry(name).Open()))writer.Write(data);}
        private static void Reject(Action action)
        {try{action();}catch(InvalidDataException){return;}throw new Exception("Expected rejected import");}
        public static int Main()
        {
            DataFolder=Path.Combine(Path.GetTempPath(),"CosmicOrbit-import-tests-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataFolder);
            try
            {
                string input=Path.Combine(DataFolder,"sample.stl");
                File.WriteAllText(input,"sample model contents");
                var origin=new ModelOrigin{SourceUrl="https://example.invalid/models/123",PageTitle="A cute model"};
                var files=ModelLibrary.ImportDownload(input,"sample.STL",origin);
                Check(files.Count==1&&File.ReadAllText(files[0])==File.ReadAllText(input),"Direct import changed bytes");
                Check(ModelLibrary.ReadOrigin(files[0]).SourceUrl==origin.SourceUrl,"Source attribution missing");
                var again=ModelLibrary.ImportDownload(input,"sample.STL",origin);
                Check(again[0]!=files[0]&&File.Exists(files[0]),"Repeated download overwrote existing model");
                string zipPath=Path.Combine(DataFolder,"parts.zip");
                using(var zip=new ZipArchive(File.Create(zipPath),ZipArchiveMode.Create))
                {
                    Add(zip,"first/model.stl","one");Add(zip,"other/model.stl","two");
                    Add(zip,"../../escape.3mf","three");Add(zip,"print.gcode","M104 S200");
                }
                files=ModelLibrary.ImportDownload(zipPath,"parts.zip",origin);
                Check(files.Count==3&&files.Distinct().Count()==3,"Archive parts were lost");
                Check(files.All(p=>Path.GetFullPath(p).StartsWith(Path.GetFullPath(ModelLibrary.Root)+Path.DirectorySeparatorChar)),"Archive escaped destination");
                Check(files.Select(File.ReadAllText).OrderBy(x=>x).SequenceEqual(new[]{"one","three","two"}),"Archive content mismatch");
                int count=Directory.GetDirectories(ModelLibrary.Root).Length;
                Reject(()=>ModelLibrary.ImportDownload(input,"bad.zip",origin));
                Reject(()=>ModelLibrary.ImportDownload(input,"unsafe.exe",origin));
                Check(Directory.GetDirectories(ModelLibrary.Root).Length==count,"Failed import left published files");
                Check(Directory.GetDirectories(Path.Combine(DataFolder,"incoming")).Length==0,"Staging cleanup failed");
                string many=Path.Combine(DataFolder,"many.zip");
                using(var zip=new ZipArchive(File.Create(many),ZipArchiveMode.Create))
                    for(int i=0;i<201;i++)Add(zip,i+".stl","x");
                Reject(()=>ModelLibrary.ImportDownload(many,"many.zip",origin));
                string large=Path.Combine(DataFolder,"large.stl");
                using(var stream=File.Create(large))stream.SetLength(201L*1024*1024);
                Reject(()=>ModelLibrary.ImportDownload(large,"large.stl",origin));
                Check(Directory.GetDirectories(ModelLibrary.Root).Length==count,"Limit rejection published partial files");
                Check(ModelLibrary.IsModel("a.3MF")&&!ModelLibrary.IsModel("a.stl.exe"),"Extension filtering failed");
                Console.WriteLine("PASS model imports: byte preservation, origins, repeated names, ZIP parts, traversal flattening, cleanup and size/count limits.");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally{Directory.Delete(DataFolder,true);}
        }
    }
}
