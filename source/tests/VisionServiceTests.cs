using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PrintDesk;

namespace PrintDesk
{
    public static class Program { public static string AppFolder=Path.GetFullPath("work/printdesk/v03/vision-default"); public static string DataFolder=Path.Combine(AppFolder,"Data"); }
    public sealed class CameraFrame { public byte[] Pixels;public int Width,Height,Stride;public DateTime TimestampUtc; }
    public static class TimelapseRecorder { public static void SaveJpeg(CameraFrame f,string p){throw new Exception("Default writer must not run in fake tests");} }
}
sealed class FakeVisionHelper:IVisionHelper
{
    public int Starts,Calls,Stops,Aborts; public bool Disposed;
    public Func<int,CancellationToken,Task<VisionHelperReply>> Analyze;
    public TaskCompletionSource<VisionHelperReply> Pending;
    public Task StartAsync(string path,CancellationToken token){Starts++;return Task.FromResult(0);}
    public Task<VisionHelperReply> AnalyzeAsync(string id,string path,CancellationToken token)
    {
        int call=Interlocked.Increment(ref Calls);
        return Analyze==null?Task.FromResult(new VisionHelperReply{Ok=true,Score=.1}):Analyze(call,token);
    }
    public Task StopAsync(){Stops++;return Task.FromResult(0);}
    public void Abort(){Aborts++;if(Pending!=null)Pending.TrySetCanceled();}
    public void Dispose(){Disposed=true;}
}
sealed class VisionFixture:IDisposable
{
    public readonly string Root,App,Data,Model;
    public readonly byte[] Valid=Encoding.ASCII.GetBytes("verified-model-fixture-v1");
    public readonly ConcurrentQueue<VisionDetection> Detections=new ConcurrentQueue<VisionDetection>();
    public readonly ConcurrentQueue<string> Errors=new ConcurrentQueue<string>();
    public readonly ConcurrentQueue<byte> Saved=new ConcurrentQueue<byte>();
    public readonly ConcurrentQueue<string> SavedPaths=new ConcurrentQueue<string>();
    public Action<CameraFrame,string> BeforeSave;
    public string Frame{get{return SavedPaths.LastOrDefault()??Path.Combine(Data,"Vision","no-frame.jpg");}}
    public readonly List<FakeVisionHelper> Helpers=new List<FakeVisionHelper>();
    public int Downloads,Created;
    public Func<string,CancellationToken,Task> DownloadBody;
    public VisionMonitorService Service;
    public readonly VisionModelSpec Spec;
    public VisionFixture(bool installed=true,int timeoutMs=1000)
    {
        Root=Path.GetFullPath(Path.Combine("work/printdesk/v03/vision-service-tests",Guid.NewGuid().ToString("N")));App=Path.Combine(Root,"app");Data=Path.Combine(Root,"data");
        Directory.CreateDirectory(Path.Combine(App,"Vision"));File.WriteAllText(Path.Combine(App,"Vision","CosmicOrbit.Vision.exe"),"fake-helper");
        Directory.CreateDirectory(Path.Combine(Data,"Vision"));Model=Path.Combine(Data,"Vision","model.onnx");
        Spec=new VisionModelSpec{Url="https://example.invalid/test-model",Bytes=Valid.Length,Sha256=Hash(Valid)};
        if(installed)File.WriteAllBytes(Model,Valid);
        Helpers.Add(new FakeVisionHelper());
        Service=new VisionMonitorService(App,Data,Spec,delegate(string p){int index=Created++;if(index>=Helpers.Count)Helpers.Add(new FakeVisionHelper());return Helpers[index];},
            async delegate(string url,string path,long bytes,Action<double> progress,CancellationToken token){Downloads++;if(DownloadBody!=null)await DownloadBody(path,token);else File.WriteAllBytes(path,Valid);if(progress!=null)progress(1);},
            delegate(CameraFrame f,string path){if(BeforeSave!=null)BeforeSave(f,path);File.WriteAllBytes(path,new[]{f.Pixels[0]});Saved.Enqueue(f.Pixels[0]);SavedPaths.Enqueue(path);},TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(timeoutMs));
        Service.Detection+=delegate(VisionDetection d){Detections.Enqueue(d);};Service.Error+=delegate(string e){Errors.Enqueue(e);};
    }
    public static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
    public static CameraFrame Image(byte id=1){return new CameraFrame{Width=1,Height=1,Stride=3,Pixels=new[]{id,(byte)0,(byte)0},TimestampUtc=DateTime.UtcNow};}
    public void OfferUntil(int expected,CameraFrame frame=null)
    {
        Stopwatch clock=Stopwatch.StartNew();
        while(Detections.Count<expected){if(clock.ElapsedMilliseconds>2500)throw new Exception("No detection "+expected);Service.OfferFrame(frame??Image());Thread.Sleep(5);}
    }
    public void Dispose(){Service.Dispose();}
}
static class VisionServiceTests
{
    static int passed;
    static void Assert(bool yes,string why){if(!yes)throw new Exception(why);}
    static void Wait(Func<bool> condition,string why)
    {Stopwatch timer=Stopwatch.StartNew();while(!condition()){if(timer.ElapsedMilliseconds>3000)throw new Exception("Timeout: "+why);Thread.Sleep(5);}}
    static void Test(string name,Action test){test();passed++;Console.WriteLine("PASS "+name);}
    static void Throws<T>(Action action)where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
    public static int Main()
    {
        try
        {
            Test("construction and disabled frame offers do no inference or frame I/O",delegate{
                using(var f=new VisionFixture()){Assert(f.Service.Available&&!f.Service.Running,"Initial availability wrong");f.Service.OfferFrame(VisionFixture.Image());Thread.Sleep(20);Assert(f.Created==0&&f.Downloads==0&&!File.Exists(f.Frame),"Disabled service performed work");}
            });
            Test("three high checks alert once until explicit reset",delegate{
                using(var f=new VisionFixture()){
                    f.Helpers[0].Analyze=delegate(int n,CancellationToken c){return Task.FromResult(new VisionHelperReply{Ok=true,Score=.8});};f.Service.StartAsync().GetAwaiter().GetResult();
                    f.OfferUntil(4);var values=f.Detections.ToArray();Assert(!values[0].Alert&&!values[1].Alert&&values[2].Alert&&!values[3].Alert&&values[2].ConsecutiveFailures==3,"Sustained evidence/latch wrong");
                    f.Service.ResetEvidence();f.OfferUntil(7);Assert(f.Detections.Count(x=>x.Alert)==2&&f.Detections.Last().ConsecutiveFailures==3,"Reset did not re-arm exactly one alert");
                    f.Service.StopAsync().GetAwaiter().GetResult();Assert(!f.Service.Running&&!File.Exists(f.Frame),"Stop retained frame");
                }
            });
            Test("low confidence breaks consecutive evidence",delegate{
                using(var f=new VisionFixture()){
                    double[] scores={.9,.8,.74,.9,.8,.9};f.Helpers[0].Analyze=delegate(int n,CancellationToken c){return Task.FromResult(new VisionHelperReply{Ok=true,Score=scores[Math.Min(n-1,scores.Length-1)]});};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.OfferUntil(6);var d=f.Detections.ToArray();Assert(d[2].ConsecutiveFailures==0&&!d[4].Alert&&d[5].Alert,"Low score did not break sustained evidence");
                }
            });
            Test("frame-analysis errors reset evidence without fake zero-score detections",delegate{
                using(var f=new VisionFixture()){
                    f.Helpers[0].Analyze=delegate(int n,CancellationToken c){return Task.FromResult(n==3?new VisionHelperReply{Ok=false,Error="bad fixture image"}:new VisionHelperReply{Ok=true,Score=.9});};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.OfferUntil(5);Assert(f.Errors.Count==1&&f.Detections.All(x=>x.Score==.9)&&f.Detections.Last().Alert,"Error handling fabricated score or retained stale evidence");
                }
            });
            Test("reset discards in-flight old-job evidence and retains capture timestamp",delegate{
                using(var f=new VisionFixture()){
                    var h=f.Helpers[0];h.Pending=new TaskCompletionSource<VisionHelperReply>();h.Analyze=delegate(int n,CancellationToken c){return n==1?h.Pending.Task:Task.FromResult(new VisionHelperReply{Ok=true,Score=.9});};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.Service.OfferFrame(VisionFixture.Image());Wait(()=>h.Calls==1,"in-flight request");f.Service.ResetEvidence();h.Pending.SetResult(new VisionHelperReply{Ok=true,Score=.99});Thread.Sleep(30);Assert(f.Detections.Count==0,"Old-session inference survived reset");
                    var stale=VisionFixture.Image();stale.TimestampUtc=DateTime.UtcNow.AddSeconds(-60);
                    f.Service.OfferFrame(stale);Thread.Sleep(200);
                    Assert(h.Calls==1&&f.Detections.Count==0,"A stale frame reached inference");
                    var image=VisionFixture.Image();f.OfferUntil(1,image);
                    Assert(f.Detections.Last().ConsecutiveFailures==1&&f.Detections.Last().TimestampUtc==image.TimestampUtc,"Capture time was replaced with completion time");
                    for(int i=0;i<8;i++){f.Service.OfferFrame(image);Thread.Sleep(20);}
                    Assert(h.Calls==2&&f.Detections.Count==1,"Duplicate frames counted as new evidence");
                }
            });
            Test("capture callback stays nonblocking and only latest pending frame survives",delegate{
                using(var f=new VisionFixture()){
                    var h=f.Helpers[0];h.Pending=new TaskCompletionSource<VisionHelperReply>();h.Analyze=delegate(int n,CancellationToken c){return n==1?h.Pending.Task:Task.FromResult(new VisionHelperReply{Ok=true,Score=.1});};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.Service.OfferFrame(VisionFixture.Image(1));Wait(()=>h.Calls==1,"first pending inference");
                    Stopwatch timer=Stopwatch.StartNew();for(int i=0;i<10000;i++)f.Service.OfferFrame(VisionFixture.Image((byte)(i%200)));timer.Stop();Assert(timer.ElapsedMilliseconds<500&&f.Saved.Count==1,"OfferFrame blocked or wrote files during callback");
                    f.Service.OfferFrame(VisionFixture.Image(250));h.Pending.SetResult(new VisionHelperReply{Ok=true,Score=.1});Wait(()=>h.Calls==2,"latest pending inference");Wait(()=>f.Detections.Count==2,"latest inference completion");
                    Assert(f.Saved.ToArray().Last()==250&&Directory.GetFiles(Path.GetDirectoryName(f.Frame),"*.jpg").Length==1,"Frames accumulated or latest was lost");
                }
            });
            Test("stop cancels an unresponsive owned helper and deletes its temporary frame",delegate{
                using(var f=new VisionFixture()){
                    var h=f.Helpers[0];h.Pending=new TaskCompletionSource<VisionHelperReply>();h.Analyze=delegate(int n,CancellationToken c){return h.Pending.Task;};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.Service.OfferFrame(VisionFixture.Image());Wait(()=>h.Calls==1,"pending inference");Stopwatch timer=Stopwatch.StartNew();f.Service.StopAsync().GetAwaiter().GetResult();
                    Assert(timer.ElapsedMilliseconds<1500&&h.Aborts>0&&h.Disposed&&!File.Exists(f.Frame)&&f.Errors.Count==0&&f.Detections.Count==0,"Stop failed ownership/cancellation cleanup");
                }
            });
            Test("helper timeout stops analysis and restart cleans prior session",delegate{
                using(var f=new VisionFixture(true,80)){
                    var h=f.Helpers[0];h.Pending=new TaskCompletionSource<VisionHelperReply>();h.Analyze=delegate(int n,CancellationToken c){return h.Pending.Task;};
                    f.Service.StartAsync().GetAwaiter().GetResult();f.Service.OfferFrame(VisionFixture.Image());Wait(()=>f.Errors.Count>0,"helper timeout");Assert(!f.Service.Running&&h.Aborts>0,"Timed out helper kept running");
                    f.Service.StartAsync().GetAwaiter().GetResult();f.OfferUntil(1);Assert(f.Created==2&&f.Service.Running&&h.Disposed,"Failed session could not restart cleanly");
                }
            });
            Test("same-size corrupt model never launches helper or saves a frame",delegate{
                using(var f=new VisionFixture()){
                    File.WriteAllBytes(f.Model,new byte[f.Valid.Length]);Throws<InvalidDataException>(()=>f.Service.StartAsync().GetAwaiter().GetResult());Assert(f.Created==0&&!f.Service.Running&&!File.Exists(f.Frame),"Unverified model was used");
                }
            });
            Test("already verified model installation skips download",delegate{
                using(var f=new VisionFixture()){double progress=0;f.Service.InstallModelAsync(x=>progress=x,CancellationToken.None).GetAwaiter().GetResult();Assert(f.Downloads==0&&progress==1,"Existing model downloaded twice");}
            });
            Test("model installation verifies then atomically commits",delegate{
                using(var f=new VisionFixture(false)){double progress=0;f.Service.InstallModelAsync(x=>progress=x,CancellationToken.None).GetAwaiter().GetResult();Assert(f.Downloads==1&&File.ReadAllBytes(f.Model).SequenceEqual(f.Valid)&&f.Service.Available&&progress==1&&Directory.GetFiles(Path.GetDirectoryName(f.Model),"*.tmp").Length==0,"Verified download did not commit cleanly");}
            });
            Test("hash mismatch preserves old model and removes partial download",delegate{
                using(var f=new VisionFixture()){
                    byte[] old=new byte[f.Valid.Length];File.WriteAllBytes(f.Model,old);f.DownloadBody=delegate(string path,CancellationToken c){File.WriteAllBytes(path,old);return Task.FromResult(0);};
                    Throws<InvalidDataException>(()=>f.Service.InstallModelAsync(null,CancellationToken.None).GetAwaiter().GetResult());Assert(File.ReadAllBytes(f.Model).SequenceEqual(old)&&Directory.GetFiles(Path.GetDirectoryName(f.Model),"*.tmp").Length==0,"Hash failure replaced old model or left a partial file");
                }
            });
            Test("canceled installation preserves old file and cleans temporary bytes",delegate{
                using(var f=new VisionFixture())using(var cancel=new CancellationTokenSource()){
                    byte[] old=new byte[f.Valid.Length];File.WriteAllBytes(f.Model,old);var entered=new TaskCompletionSource<int>();
                    f.DownloadBody=async delegate(string path,CancellationToken c){File.WriteAllBytes(path,new byte[]{1,2,3});entered.SetResult(0);await Task.Delay(Timeout.Infinite,c);};
                    Task install=f.Service.InstallModelAsync(null,cancel.Token);entered.Task.GetAwaiter().GetResult();cancel.Cancel();Throws<OperationCanceledException>(()=>install.GetAwaiter().GetResult());
                    Assert(File.ReadAllBytes(f.Model).SequenceEqual(old)&&Directory.GetFiles(Path.GetDirectoryName(f.Model),"*.tmp").Length==0,"Cancellation damaged old model or left partial bytes");
                }
            });
            Test("late blocked writer cannot overwrite or delete a restarted session",delegate{
                using(var entered=new ManualResetEvent(false))using(var release=new ManualResetEvent(false))using(var f=new VisionFixture()){
                    string oldPath=null;
                    f.BeforeSave=delegate(CameraFrame image,string path){if(image.Pixels[0]==1){oldPath=path;entered.Set();release.WaitOne();}};
                    try{
                        f.Service.StartAsync().GetAwaiter().GetResult();f.Service.OfferFrame(VisionFixture.Image(1));
                        Assert(entered.WaitOne(2000),"Old writer did not block");
                        Stopwatch timer=Stopwatch.StartNew();f.Service.StopAsync().GetAwaiter().GetResult();
                        Assert(timer.ElapsedMilliseconds>=2900&&!f.Service.Running,"Stop did not exercise its stalled-writer timeout");
                        f.Service.StartAsync().GetAwaiter().GetResult();f.OfferUntil(1,VisionFixture.Image(2));
                        string newPath=f.SavedPaths.Last();
                        Assert(newPath!=oldPath&&File.Exists(newPath)&&File.ReadAllBytes(newPath)[0]==2,"New run did not own a unique frame");
                        release.Set();Wait(()=>f.SavedPaths.Contains(oldPath),"Old writer eventually completed");
                        Wait(()=>!File.Exists(oldPath),"Old run's own cleanup");
                        Assert(File.Exists(newPath)&&File.ReadAllBytes(newPath)[0]==2&&f.Helpers[0].Calls==0,"Late old write/finally damaged new frame or inferred after stop");
                        f.OfferUntil(2,VisionFixture.Image(3));Assert(File.Exists(newPath)&&File.ReadAllBytes(newPath)[0]==3,"New session stopped working after old cleanup");
                        f.Service.StopAsync().GetAwaiter().GetResult();
                        Wait(()=>Directory.GetFiles(Path.Combine(f.Data,"Vision"),"session-*").Length==0,"Both session JPEG/lock leases cleaned");
                    }finally{release.Set();}
                }
            });
            Console.WriteLine("ALL "+passed+" VISION SERVICE TESTS PASSED. Fake helpers/downloads/frames only; no camera, printer, or network accessed.");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
