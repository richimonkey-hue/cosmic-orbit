using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintDesk;

// This test-only data type lets the recorder be tested without any camera/COM code.
namespace PrintDesk { public sealed class CameraFrame { public byte[] Pixels; public int Width, Height, Stride; public DateTime TimestampUtc; } }

static class TimelapseTests
{
    static string root;
    static readonly List<string> results=new List<string>();
    static void Assert(bool ok,string why){if(!ok)throw new Exception(why);}
    static void Wait(Func<bool> check,string why){var clock=Stopwatch.StartNew();while(!check()){if(clock.ElapsedMilliseconds>6000)throw new Exception("Timeout: "+why);Thread.Sleep(10);}}
    static CameraFrame Frame(byte r,byte g,byte b,int width=160,int height=96)
    {
        int stride=(width*3+3)&~3;var f=new CameraFrame{Width=width,Height=height,Stride=stride,Pixels=new byte[stride*height],TimestampUtc=DateTime.UtcNow};
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){int p=y*stride+x*3;f.Pixels[p]=b;f.Pixels[p+1]=g;f.Pixels[p+2]=r;}
        return f;
    }
    static void CheckJpeg(byte[] bytes,int width,int height,byte r,byte g,byte b)
    {
        using(var data=new MemoryStream(bytes)){
            var image=BitmapDecoder.Create(data,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
            Assert(image.PixelWidth==width&&image.PixelHeight==height,"JPEG dimensions changed");
            var bgr=new FormatConvertedBitmap(image,PixelFormats.Bgr24,null,0);var pixels=new byte[width*height*3];bgr.CopyPixels(pixels,width*3,0);int p=(height/2*width+width/2)*3;
            Assert(Math.Abs(pixels[p]-b)<15&&Math.Abs(pixels[p+1]-g)<15&&Math.Abs(pixels[p+2]-r)<15,"JPEG color/order mismatch");
        }
    }
    sealed class AviData { public List<byte[]> Frames=new List<byte[]>(); public int Width,Height,Fps,HeaderFrames; }
    static string Four(BinaryReader reader){return Encoding.ASCII.GetString(reader.ReadBytes(4));}
    static AviData ReadAvi(string path)
    {
        var movie=new AviData();long moviType=0;var offsets=new List<long>();var lengths=new List<uint>();
        using(var reader=new BinaryReader(File.OpenRead(path))){
            Assert(Four(reader)=="RIFF","Missing RIFF");Assert(reader.ReadUInt32()==reader.BaseStream.Length-8,"RIFF size mismatch");Assert(Four(reader)=="AVI ","Missing AVI type");
            // Independent fixed-header field checks, then walk RIFF's actual chunks.
            reader.BaseStream.Position=32;uint micros=reader.ReadUInt32();Assert(micros>0,"Missing timing");
            reader.BaseStream.Position=48;movie.HeaderFrames=(int)reader.ReadUInt32();
            reader.BaseStream.Position=64;movie.Width=(int)reader.ReadUInt32();movie.Height=(int)reader.ReadUInt32();
            reader.BaseStream.Position=128;uint scale=reader.ReadUInt32(),rate=reader.ReadUInt32();movie.Fps=(int)(rate/scale);
            reader.BaseStream.Position=140;Assert(reader.ReadUInt32()==movie.HeaderFrames,"Stream frame count mismatch");
            reader.BaseStream.Position=188;Assert(Four(reader)=="MJPG","Missing Motion-JPEG codec");
            reader.BaseStream.Position=12;
            while(reader.BaseStream.Position<reader.BaseStream.Length){
                string kind=Four(reader);uint size=reader.ReadUInt32();long content=reader.BaseStream.Position,end=content+size;
                if(kind=="LIST"){
                    string type=Four(reader);
                    if(type=="movi"){
                        moviType=content;
                        while(reader.BaseStream.Position<end){long start=reader.BaseStream.Position;Assert(Four(reader)=="00dc","Unexpected video chunk");uint length=reader.ReadUInt32();offsets.Add(start);lengths.Add(length);movie.Frames.Add(reader.ReadBytes((int)length));if((length&1)!=0)reader.ReadByte();}
                        Assert(reader.BaseStream.Position==end,"movi padding/size mismatch");
                    }
                }else if(kind=="idx1"){
                    Assert(size==movie.Frames.Count*16,"Index entry count mismatch");
                    for(int i=0;i<movie.Frames.Count;i++){Assert(Four(reader)=="00dc","Index chunk mismatch");Assert(reader.ReadUInt32()==16,"Missing keyframe flag");Assert(moviType+reader.ReadUInt32()==offsets[i],"Index offset mismatch");Assert(reader.ReadUInt32()==lengths[i],"Index frame size mismatch");}
                }
                reader.BaseStream.Position=end+(size&1);
            }
            Assert(movie.HeaderFrames==movie.Frames.Count&&movie.Frames.Count>0,"Video frame count mismatch");
        }
        return movie;
    }
    static void Test(string name,Action body){body();results.Add(name);Console.WriteLine("PASS "+name);}
    [STAThread]
    static int Main(string[] args)
    {
        root=Path.GetFullPath(args.Length>0?args[0]:"work/printdesk/webcam-tests");Directory.CreateDirectory(root);
        try{
            Test("Snapshot JPEG decodes with Windows WIC at correct size and BGR color order",delegate{
                string jpg=Path.Combine(root,"snapshot.jpg");TimelapseRecorder.SaveJpeg(Frame(221,40,11),jpg);CheckJpeg(File.ReadAllBytes(jpg),160,96,221,40,11);
            });
            Test("Interval sampling, immediate first frame, pixel copy, final AVI headers/index and JPEG colors",delegate{
                string path=Path.Combine(root,"timelapse.avi");using(var rec=new TimelapseRecorder()){
                    rec.Start(path,1,24);var first=Frame(225,25,15);rec.OfferFrame(first);Array.Clear(first.Pixels,0,first.Pixels.Length);Wait(()=>rec.FrameCount==1,"first frame");
                    for(int i=0;i<20;i++)rec.OfferFrame(Frame(0,0,0));Thread.Sleep(80);Assert(rec.FrameCount==1,"Interval ignored");
                    Thread.Sleep(1030);rec.OfferFrame(Frame(20,220,30));Wait(()=>rec.FrameCount==2,"second frame");Thread.Sleep(1030);rec.OfferFrame(Frame(10,30,230));Wait(()=>rec.FrameCount==3,"third frame");
                    rec.Stop();Assert(!rec.Recording&&!rec.Finalizing,"Recorder stayed active");Assert(rec.Elapsed.TotalSeconds>=2,"Elapsed capture clock missing");
                }
                var avi=ReadAvi(path);Assert(avi.Width==160&&avi.Height==96&&avi.Fps==24&&avi.Frames.Count==3,"AVI metadata mismatch");CheckJpeg(avi.Frames[0],160,96,225,25,15);CheckJpeg(avi.Frames[1],160,96,20,220,30);CheckJpeg(avi.Frames[2],160,96,10,30,230);
            });
            Test("Empty recording does not create an AVI or overwrite an existing destination",delegate{
                string path=Path.Combine(root,"empty-"+Guid.NewGuid().ToString("N")+".avi");using(var rec=new TimelapseRecorder()){rec.Start(path,10,30);rec.Stop();Assert(!File.Exists(path),"Empty recording created a file");File.WriteAllText(path,"keep this file");rec.Start(path,10,30);rec.Stop();Assert(File.ReadAllText(path)=="keep this file","Empty recording overwrote a destination");}
            });
            Test("Invalid buffers and resolution changes stop cleanly and preserve completed frames",delegate{
                string invalid=Path.Combine(root,"invalid-"+Guid.NewGuid().ToString("N")+".avi");using(var rec=new TimelapseRecorder()){var errors=new List<string>();rec.Error+=s=>{lock(errors)errors.Add(s);};rec.Start(invalid,1,30);rec.OfferFrame(new CameraFrame{Width=100,Height=100,Stride=1,Pixels=new byte[10]});rec.Stop();Assert(!rec.Recording&&!File.Exists(invalid),"Invalid frame wrote a video");Assert(errors.Any(s=>s.Contains("invalid")),"Missing frame error");}
                string changed=Path.Combine(root,"resolution-change.avi");using(var rec=new TimelapseRecorder()){rec.Start(changed,1,30);rec.OfferFrame(Frame(40,80,120));Wait(()=>rec.FrameCount==1,"first resolution frame");Thread.Sleep(1030);rec.OfferFrame(Frame(1,2,3,162,96));Wait(()=>!rec.Recording,"resolution fault");rec.Stop();}Assert(ReadAvi(changed).Frames.Count==1,"Completed frame not finalized");
            });
            Test("Bounded AVI size stops before its configured limit and leaves a valid indexed video",delegate{
                byte[] jpg=File.ReadAllBytes(Path.Combine(root,"snapshot.jpg"));string path=Path.Combine(root,"bounded.avi");int count=0;using(var avi=new MjpegAviWriter(path,160,96,30,10000)){while(avi.TryWriteFrame(jpg)){count++;Assert(count<100,"Size cap failed");}}Assert(new FileInfo(path).Length<=10000,"Limit exceeded");Assert(ReadAvi(path).Frames.Count==count,"Capped video corrupted");
            });
            Test("File creation errors report a stopped recording without opening any camera",delegate{
                string path=Path.Combine(root,"directory-target.avi");Directory.CreateDirectory(path);using(var rec=new TimelapseRecorder()){string error=null;rec.Error+=s=>error=s;rec.Start(path,1,24);rec.OfferFrame(Frame(1,2,3));Wait(()=>!rec.Recording,"file creation fault");rec.Stop();Assert(error!=null&&error.Contains("stopped"),"Missing storage error");}
            });
            File.WriteAllText(Path.Combine(root,"timelapse-results.json"),"{\"passed\":true,\"checks\":"+results.Count+",\"camera_accessed\":false,\"video\":\"timelapse.avi\",\"frames\":3,\"fps\":24}");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);File.WriteAllText(Path.Combine(root,"timelapse-error.txt"),ex.ToString());return 1;}
    }
}
