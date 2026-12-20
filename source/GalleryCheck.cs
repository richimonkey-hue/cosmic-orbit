using System;
using System.IO;
using System.IO.Compression;

namespace PrintDesk
{
    internal static class GalleryCheck
    {
        // This check runs before opening the UI and never creates a printer connection.
        public static int Run()
        {
            string folder=Path.Combine(Path.GetTempPath(),"CosmicOrbit-check-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string input=Path.Combine(folder,"sample.3mf"), output=Path.Combine(folder,"sample.stl");
                using(var zip=new ZipArchive(File.Create(input),ZipArchiveMode.Create))
                {
                    Add(zip,"_rels/.rels","<Relationships><Relationship Type='http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel' Target='/3D/main.model'/></Relationships>");
                    Add(zip,"3D/main.model","<model xmlns='http://schemas.microsoft.com/3dmanufacturing/core/2015/02' unit='centimeter'><resources><object id='1'><mesh><vertices><vertex x='0' y='0' z='0'/><vertex x='2' y='0' z='0'/><vertex x='0' y='1' z='3'/></vertices><triangles><triangle v1='0' v2='1' v3='2'/></triangles></mesh></object></resources><build><item objectid='1' transform='1 0 0 0 1 0 0 0 1 4 0 0'/></build></model>");
                }
                ThreeMf.Convert(input,output);
                var model=StlModel.Load(output);
                if(model.Width!=20||model.Depth!=10||model.Height!=30||model.Minimum.X!=40||
                   !AppWindow.IsModel("sample.STL")||!AppWindow.IsModel("sample.3MF")||AppWindow.IsModel("sample.gcode"))
                    throw new InvalidDataException("Gallery import check failed.");
                return 0;
            }
            catch(Exception ex){File.WriteAllText(Path.Combine(Program.DataFolder,"gallery-check-error.txt"),ex.ToString());return 1;}
            finally{Directory.Delete(folder,true);}
        }
        private static void Add(ZipArchive zip,string name,string data)
        {
            using(var writer=new StreamWriter(zip.CreateEntry(name).Open()))writer.Write(data);
        }
    }
}
