using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using PrintDesk;
static class CameraTests
{
    static readonly List<string> passed=new List<string>();
    static void Assert(bool yes,string why){if(!yes)throw new Exception(why);}
    static void Reject(Action action,string why){try{action();}catch(ArgumentException){return;}catch(InvalidOperationException){return;}throw new Exception(why);}
    [STAThread] static int Main()
    {
        try {
            Assert(Marshal.SizeOf(typeof(DsMediaType))==(IntPtr.Size==8?88:72),"AM_MEDIA_TYPE ABI size");
            Assert(Marshal.SizeOf(typeof(DsVideoInfo))==88,"VIDEOINFOHEADER ABI size");passed.Add("DirectShow media structures match native x64 layout");
            IntPtr raw=Marshal.AllocHGlobal(24);
            try{
                byte[] source=new byte[24];for(int i=0;i<9;i++){source[i]=(byte)(10+i);source[12+i]=(byte)(40+i);}source[9]=source[10]=source[11]=255;source[21]=source[22]=source[23]=254;
                Marshal.Copy(source,0,raw,source.Length);
                var top=CameraCapture.CopyFrame(raw,24,3,2,12,false);
                Assert(top.Width==3&&top.Height==2&&top.Stride==12,"RGB dimensions/stride");
                Assert(top.Pixels[0]==10&&top.Pixels[12]==40&&top.Pixels[9]==0&&top.Pixels[21]==0,"Top-down copy or padding");
                var bottom=CameraCapture.CopyFrame(raw,24,3,2,12,true);
                Assert(bottom.Pixels[0]==40&&bottom.Pixels[12]==10,"Bottom-up frame was not flipped");
                Assert(bottom.TimestampUtc.Kind==DateTimeKind.Utc,"Frame timestamp not UTC");
                Reject(()=>CameraCapture.CopyFrame(raw,19,3,2,12,true),"Truncated frame accepted");
                Reject(()=>CameraCapture.CopyFrame(IntPtr.Zero,24,3,2,12,false),"Null buffer accepted");
                Reject(()=>CameraCapture.CopyFrame(raw,24,8193,2,12,false),"Invalid dimensions accepted");
                passed.Add("BGR24 top/down orientation, odd-width padding, UTC timestamp, incomplete-buffer guards");
            }finally{Marshal.FreeHGlobal(raw);}
            using(var camera=new CameraCapture()){
                Assert(!camera.Running,"Camera starts automatically");camera.Stop();camera.Stop();
                Reject(()=>camera.Start(null),"Null camera accepted");
                Reject(()=>camera.Start(new CameraDevice{Id="not-an-installed-camera",Name="Missing camera"}),"Missing camera accepted");
                Assert(!camera.Running,"Failed start left camera running");
            }
            passed.Add("Capture stays off by default; stop idempotent; invalid starts do not bind a camera");
            var names=CameraCapture.Enumerate();foreach(var d in names)Console.WriteLine("AVAILABLE CAMERA: "+d.Name);
            passed.Add("Read-only camera enumeration succeeded: "+names.Count+" devices");
            object graph=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("E436EBB3-524F-11CE-9F53-0020AF0BA770"),true));
            object grab=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C1F400A0-3F08-11D3-9F0B-006008039E37"),true));
            object sink=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C1F400A4-3F08-11D3-9F0B-006008039E37"),true));
            try{
                Assert(((DsGraph)graph).AddFilter((DsBaseFilter)grab,"Test grabber")>=0,"Graph filter ABI");
                Assert(((DsGraph)graph).AddFilter((DsBaseFilter)sink,"Test null sink")>=0,"Null renderer ABI");
                Assert(((DsSampleGrabber)grab).SetOneShot(false)>=0&&((DsSampleGrabber)grab).SetBufferSamples(false)>=0,"Sample grabber ABI");
                var type=new DsMediaType{MajorType=new Guid("73646976-0000-0010-8000-00AA00389B71"),SubType=new Guid("E436EB7D-524F-11CE-9F53-0020AF0BA770")};
                Assert(((DsSampleGrabber)grab).SetMediaType(type)>=0,"Media type ABI");
            }finally{Marshal.FinalReleaseComObject(graph);Marshal.FinalReleaseComObject(grab);Marshal.FinalReleaseComObject(sink);}
            passed.Add("Installed native graph, grabber, null renderer and RGB24 media interop verified without opening capture device");
            foreach(string check in passed)Console.WriteLine("PASS "+check);
            File.WriteAllLines("camera-tests.txt",passed);
            Console.WriteLine("ALL CAMERA TESTS PASSED; NO CAMERA WAS OPENED.");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
