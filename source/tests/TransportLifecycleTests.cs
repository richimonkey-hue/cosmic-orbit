using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using PrintDesk;

sealed class LifeClock
{
    readonly object gate=new object(); DateTime now=new DateTime(2026,11,6,8,0,0,DateTimeKind.Utc);
    public DateTime Now {get{lock(gate)return now;}}
    public void Advance(int seconds){lock(gate)now=now.AddSeconds(seconds);}
}
sealed class LifeChannel:IPrinterLineChannel
{
    public readonly BlockingCollection<string> Incoming=new BlockingCollection<string>();
    readonly List<string> writes=new List<string>(); public volatile bool FailRead;
    public void Open(){} public void Close(){} public void Dispose(){}
    public void WriteLine(string line)
    {
        lock(writes)writes.Add(line);
        if(LifeTests.Code(line)=="M105")Incoming.Add("ok T:25 /0 B:25 /0");
    }
    public string ReadLine(){if(FailRead)throw new IOException("simulated cable loss");string line;if(Incoming.TryTake(out line,10))return line;throw new TimeoutException();}
    public string[] Writes{get{lock(writes)return writes.ToArray();}}
    public void Feed(string line){Incoming.Add(line);}
}
sealed class LifeContext:IDisposable
{
    public readonly LifeClock Clock=new LifeClock(); public readonly LifeChannel Wire=new LifeChannel();
    public readonly ConcurrentQueue<PrintJobSnapshot> Events=new ConcurrentQueue<PrintJobSnapshot>();
    public readonly PrinterTransport Host;
    public LifeContext(string report="Not SD printing",string name="(no file)")
    {
        Host=new PrinterTransport(delegate(string p,int b){return Wire;},delegate{return Clock.Now;});
        Host.JobUpdated+=delegate(PrintJobSnapshot job){Events.Enqueue(job);};
        Host.Connect("FAKE",115200);
        LifeTests.Wait(()=>Count("M115")==1,"identity query");Wire.Feed("FIRMWARE_NAME:Marlin Ender-3 V3 SE");Wire.Feed("ok");
        LifeTests.Wait(()=>Count("M27")==1,"initial SD query");Wire.Feed(report);Wire.Feed("ok");
        LifeTests.Wait(()=>Count("M27 C")==1,"initial file query");Wire.Feed("Current file: "+name);Wire.Feed("ok");
        LifeTests.Wait(()=>Host.Connected,"initial connection");
    }
    public int Count(string code){return Wire.Writes.Count(x=>LifeTests.Code(x)==code);}
    public void Pair(string report,string name)
    {
        int status=Count("M27"),file=Count("M27 C");Clock.Advance(6);
        LifeTests.Wait(()=>Count("M27")>status,"poll SD query");Wire.Feed(report);Wire.Feed("ok");
        LifeTests.Wait(()=>Count("M27 C")>file,"poll file query");Wire.Feed("Current file: "+name);Wire.Feed("ok");
        LifeTests.Wait(()=>Host.CardStatusKnown,"completed status pair");
    }
    public void Start(string path)
    {
        int status=Count("M27"),file=Count("M27 C");Host.StartPrint(path);
        LifeTests.Wait(()=>Count("M27")>status,"USB preflight query");Wire.Feed("Not SD printing");Wire.Feed("ok");
        LifeTests.Wait(()=>Count("M27 C")>file,"USB preflight file query");Wire.Feed("Current file: (no file)");Wire.Feed("ok");
        LifeTests.Wait(()=>Count("M110 N0")>0,"USB line reset");Wire.Feed("ok");
        LifeTests.Wait(()=>Host.CurrentJob.Phase==PrintJobPhase.Printing,"USB first file command");
    }
    public void Dispose(){Host.Dispose();}
}
static class LifeTests
{
    static int passed;
    public static string Code(string frame){return Regex.Replace(Regex.Replace(frame,@"^N\d+\s+",""),@"\*\d+$","");}
    public static void Wait(Func<bool> test,string why)
    {Stopwatch sw=Stopwatch.StartNew();while(!test()){if(sw.ElapsedMilliseconds>3000)throw new Exception("Timeout: "+why);Thread.Sleep(3);}}
    static void Assert(bool value,string why){if(!value)throw new Exception(why);}
    static void Test(string name,Action action){action();passed++;Console.WriteLine("PASS "+name);}
    static string FileJob(params string[] lines)
    {string p=Path.Combine(Path.GetFullPath("work/printdesk/v03"),Guid.NewGuid().ToString("N")+".gcode");File.WriteAllLines(p,lines);return p;}
    static int EndEvents(LifeContext c,string id){return c.Events.Count(x=>x.SessionId==id&&x.EndConfirmed);}
    public static int Main()
    {
        Directory.CreateDirectory("work/printdesk/v03");
        try
        {
            Test("idle handshake creates no fake print",delegate{
                using(LifeContext c=new LifeContext())Assert(c.Host.CurrentJob.Source==PrintJobSource.None&&c.Host.CurrentJob.Phase==PrintJobPhase.Idle&&c.Events.Count==0,"Startup fabricated a job");
            });
            Test("USB starts at preflight and completes only after M400",delegate{
                using(LifeContext c=new LifeContext()){
                    string path=FileJob("G1 X10 F600","G1 X20 F600");int s=c.Count("M27"),f=c.Count("M27 C");c.Host.StartPrint(path);
                    PrintJobSnapshot start=c.Host.CurrentJob;string id=start.SessionId;
                    Assert(start.Source==PrintJobSource.Usb&&start.Phase==PrintJobPhase.Starting&&start.TotalUnits==2&&start.CompletedUnits==0&&start.StartTimeKnown&&start.StartedAtUtc==c.Clock.Now&&!start.EndConfirmed,"USB preflight snapshot wrong");
                    Wait(()=>c.Count("M27")>s,"preflight");c.Wire.Feed("Not SD printing");c.Wire.Feed("ok");Wait(()=>c.Count("M27 C")>f,"preflight name");c.Wire.Feed("Current file: (no file)");c.Wire.Feed("ok");Wait(()=>c.Count("M110 N0")==1,"reset");c.Wire.Feed("ok");
                    Wait(()=>c.Count("G1 X10 F600")==1,"first move");Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Printing,"No printing phase");
                    c.Wire.Feed("ok");Wait(()=>c.Count("G1 X20 F600")==1,"second move");Assert(c.Host.CurrentJob.CompletedUnits==1&&c.Host.CurrentJob.ProgressFraction==.5,"Acknowledged command progress wrong");
                    c.Wire.Feed("ok");Wait(()=>c.Count("M400")==1,"motion wait");PrintJobSnapshot finishing=c.Host.CurrentJob;
                    Assert(finishing.Phase==PrintJobPhase.Finishing&&finishing.CompletedUnits==2&&!finishing.CompletionConfirmed&&!finishing.EndConfirmed,"File feed was mistaken for physical completion");
                    c.Wire.Feed("ok");Wait(()=>c.Host.CurrentJob.Phase==PrintJobPhase.Completed,"confirmed completion");
                    PrintJobSnapshot done=c.Host.CurrentJob;Assert(done.SessionId==id&&done.ProgressFraction==1&&done.CompletionConfirmed&&done.EndConfirmed,"USB completion flags wrong");
                    c.Wire.Feed("ok");Thread.Sleep(30);Assert(EndEvents(c,id)==1,"Duplicate completion event");
                }
            });
            Test("snapshot and event consumers cannot mutate transport state",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Host.JobUpdated+=delegate(PrintJobSnapshot j){j.Name="tampered";j.TotalUnits=999;};
                    c.Host.StartPrint(FileJob("G1 X5 F600"));PrintJobSnapshot copy=c.Host.CurrentJob;copy.Name="changed";copy.Phase=PrintJobPhase.Completed;
                    Assert(c.Host.CurrentJob.Name!="changed"&&c.Host.CurrentJob.Name!="tampered"&&c.Host.CurrentJob.TotalUnits==1&&c.Host.CurrentJob.Phase==PrintJobPhase.Starting,"Mutable snapshot escaped");c.Host.CancelPrint();
                }
            });
            Test("USB pause/resume preserves session and never ends a job",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Start(FileJob("G1 X11 F600","G1 X22 F600"));string id=c.Host.CurrentJob.SessionId;
                    c.Host.Pause();Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Paused&&!c.Host.CurrentJob.EndConfirmed,"Pause became end");c.Wire.Feed("ok");Wait(()=>c.Host.CurrentJob.CompletedUnits==1,"paused acknowledgement");
                    Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Paused&&c.Count("G1 X22 F600")==0,"Pause was overwritten by progress");
                    c.Host.Resume();Wait(()=>c.Count("G1 X22 F600")==1,"resume");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Printing,"Resume created another job");c.Host.EmergencyStop();
                }
            });
            Test("USB cancellation ends only after cancellation acknowledgements",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Start(FileJob("M109 S200","G1 X33 F600"));string id=c.Host.CurrentJob.SessionId;c.Host.CancelPrint();
                    Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Finishing&&!c.Host.CurrentJob.EndConfirmed,"Cancel confirmed too soon");
                    c.Wire.Feed("ok");Wait(()=>c.Count("M104 S0")==1,"nozzle off");c.Wire.Feed("ok");Wait(()=>c.Count("M140 S0")==1,"bed off");c.Wire.Feed("ok");Wait(()=>c.Count("M107")==1,"fan off");c.Wire.Feed("ok");
                    Wait(()=>c.Host.CurrentJob.Phase==PrintJobPhase.Canceled,"cancel end");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed&&c.Count("G1 X33 F600")==0,"Cancel flags or stopped feed wrong");
                }
            });
            Test("canceling USB preflight is confirmed cancellation without heater changes",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Host.StartPrint(FileJob("G1 X9 F600"));c.Host.CancelPrint();
                    Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Canceled&&c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed&&c.Count("G1 X9 F600")==0&&c.Count("M104 S0")==0,"Preflight cancellation lifecycle wrong");
                }
            });
            Test("emergency stop never claims a physical end",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Start(FileJob("M109 S200"));c.Host.EmergencyStop();Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted&&!c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed,"Emergency request became confirmed completion");
                }
            });
            Test("cable loss and firmware reset interrupt without completion",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Start(FileJob("G1 X17 F600"));c.Wire.FailRead=true;Wait(()=>!c.Host.Connected,"cable loss");Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted&&!c.Host.CurrentJob.EndConfirmed,"Cable loss claimed end");
                }
                using(LifeContext c=new LifeContext("SD printing byte 100/1000","RESET.GCO")){
                    c.Wire.Feed("start");Wait(()=>c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted,"SD reset interruption");Assert(!c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed,"Reset claimed physical completion");
                }
            });
            Test("SD byte progress and pause retain stable session with unknown start",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 100/1000","A.GCO")){
                    string id=c.Host.CurrentJob.SessionId;Assert(c.Host.CurrentJob.Source==PrintJobSource.StorageCard&&c.Host.CurrentJob.Phase==PrintJobPhase.Printing&&!c.Host.CurrentJob.StartTimeKnown&&!c.Host.CurrentJob.StartedAtUtc.HasValue,"SD start time fabricated");
                    c.Pair("SD printing byte 250/1000","A.GCO");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.CompletedUnits==250&&c.Host.CurrentJob.TotalUnits==1000&&c.Host.CurrentJob.ProgressFraction==.25,"SD progress wrong");
                    c.Pair("Not SD printing","A.GCO");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Paused&&c.Host.CurrentJob.CompletedUnits==250&&!c.Host.CurrentJob.EndConfirmed,"SD pause became end or lost position");
                    c.Pair("SD printing byte 400/1000","A.GCO");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Printing,"SD resume created new job");
                }
            });
            Test("SD closed file gives confirmed end but not success; explicit Done upgrades once",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 900/1000","A.GCO")){
                    string id=c.Host.CurrentJob.SessionId;c.Pair("Not SD printing","(no file)");
                    Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted&&c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed,"Unconfirmed SD end became success");
                    c.Wire.Feed("Done printing file");Wait(()=>c.Host.CurrentJob.Phase==PrintJobPhase.Completed,"late explicit completion");c.Wire.Feed("Done printing file");Thread.Sleep(30);
                    Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.CompletionConfirmed&&c.Events.Count(x=>x.SessionId==id&&x.Phase==PrintJobPhase.Completed)==1,"Explicit completion did not upgrade uniquely");
                }
            });
            Test("SD filename switch and byte rewind create separate stable sessions",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 100/1000","A.GCO")){
                    string first=c.Host.CurrentJob.SessionId;c.Pair("SD printing byte 20/500","B.GCO");string second=c.Host.CurrentJob.SessionId;
                    Assert(second!=first&&c.Host.CurrentJob.Name=="B.GCO"&&c.Events.Any(x=>x.SessionId==first&&x.Phase==PrintJobPhase.Interrupted&&x.EndConfirmed),"SD switch did not close prior session");
                    c.Pair("SD printing byte 30/500","B.GCO");Assert(c.Host.CurrentJob.SessionId==second,"Unchanged SD job got another session");
                    c.Pair("SD printing byte 5/500","B.GCO");Assert(c.Host.CurrentJob.SessionId!=second&&c.Events.Any(x=>x.SessionId==second&&x.EndConfirmed),"Same-file restart was not detected");
                }
            });
            Test("incomplete or unrecognized SD poll is not physical-end evidence",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 100/1000","A.GCO")){
                    string id=c.Host.CurrentJob.SessionId;int count=c.Count("M27");c.Clock.Advance(6);Wait(()=>c.Count("M27")>count,"pending status query");Thread.Sleep(40);
                    Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Printing&&!c.Host.CurrentJob.EndConfirmed,"Transient unknown poll ended job");
                    c.Wire.Feed("echo:Unknown command M27");c.Wire.Feed("ok");Wait(()=>!c.Host.Connected,"unrecognized poll fault");
                    Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted&&!c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed,"Unknown card state claimed physical end");
                }
            });
            Test("late status pair cannot resurrect explicitly completed SD session",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 800/1000","A.GCO")){
                    string id=c.Host.CurrentJob.SessionId;int s=c.Count("M27"),f=c.Count("M27 C");c.Clock.Advance(6);Wait(()=>c.Count("M27")>s,"pending SD query");
                    c.Wire.Feed("SD printing byte 1000/1000");c.Wire.Feed("Done printing file");c.Wire.Feed("ok");Wait(()=>c.Count("M27 C")>f,"late filename query");c.Wire.Feed("Current file: A.GCO");c.Wire.Feed("ok");Wait(()=>c.Host.CardStatusKnown,"late pair acknowledged");
                    Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Completed&&EndEvents(c,id)==1,"Old status resurrected job");
                    c.Pair("Not SD printing","(no file)");Assert(c.Host.CurrentJob.SessionId==id&&c.Host.CurrentJob.Phase==PrintJobPhase.Completed,"Idle poll erased successful completion");
                }
            });
            Test("disconnecting SD monitoring interrupts observation without ending printer job",delegate{
                using(LifeContext c=new LifeContext("SD printing byte 100/1000","A.GCO")){
                    c.Host.Disconnect();Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Interrupted&&!c.Host.CurrentJob.EndConfirmed&&!c.Host.CurrentJob.CompletionConfirmed,"Disconnect fabricated job completion");
                    Assert(c.Wire.Writes.All(x=>new[]{"M115","M105","M27","M27 C"}.Contains(Code(x))),"Lifecycle sent a non-read-only command");
                }
            });
            Test("Done printing file never substitutes for USB M400 acknowledgement",delegate{
                using(LifeContext c=new LifeContext()){
                    c.Start(FileJob("G1 X7 F600"));c.Wire.Feed("Done printing file");Thread.Sleep(30);Assert(c.Host.CurrentJob.Phase==PrintJobPhase.Printing&&!c.Host.CurrentJob.EndConfirmed,"SD message falsely completed USB job");c.Host.EmergencyStop();
                }
            });
            Console.WriteLine("ALL "+passed+" LIFECYCLE TESTS PASSED. Fake channels and clock only; no printer accessed.");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
