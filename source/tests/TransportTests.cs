using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using PrintDesk;

sealed class FakeChannel : IPrinterLineChannel
{
    public readonly BlockingCollection<string> Incoming = new BlockingCollection<string>();
    readonly List<string> written = new List<string>();
    public int Opens;
    public bool FailStopWrite;
    public void Open() { Opens++; }
    public void Close() { }
    public void Dispose() { }
    public void WriteLine(string text) { if(FailStopWrite && text=="M112") throw new IOException("simulated unplug"); lock(written) written.Add(text); }
    public string ReadLine() { string line; if(Incoming.TryTake(out line, 30)) return line; throw new TimeoutException(); }
    public string[] Written { get { lock(written) return written.ToArray(); } }
    public void Feed(string line) { Incoming.Add(line); }
}

static class TransportTests
{
    static int passed;
    static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData");
    static void Assert(bool yes, string why) { if(!yes) throw new Exception(why); }
    static void Wait(Func<bool> condition, string why)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while(!condition()) { if(clock.ElapsedMilliseconds>2500) throw new Exception("Timeout: "+why); Thread.Sleep(5); }
    }
    static string Code(string frame) { return Regex.Replace(Regex.Replace(frame,@"^N\d+\s+", ""), @"\*\d+$", ""); }
    static bool Has(FakeChannel fake,string code) { return fake.Written.Any(x=>Code(x)==code); }
    static string Gcode(params string[] lines)
    {
        string file = Path.Combine(Root, Guid.NewGuid().ToString("N")+".gcode");
        File.WriteAllLines(file,lines); return file;
    }
    static PrinterTransport Connect(FakeChannel fake)
    { return Connect(fake,"Not SD printing","(no file)"); }
    static PrinterTransport Connect(FakeChannel fake,string cardReport,string currentFile)
    {
        PrinterTransport host = new PrinterTransport(delegate(string p,int b){return fake;});
        Assert(fake.Opens==0,"Constructor touched a channel");
        host.Connect("FAKE",115200);
        Wait(()=>Has(fake,"M115"),"M115 handshake");
        Assert(!host.Connected && host.Connecting,"Premature connection readiness");
        Assert(fake.Written.Length==1,"More than one command before ack");
        fake.Feed("FIRMWARE_NAME:Marlin 2.0.8.3 MACHINE_TYPE:Ender-3 V3 SE");
        fake.Feed("ok");
        Wait(()=>Has(fake,"M105"),"initial temperature query");
        fake.Feed("ok T:24.50 /0.00 B:25.00 /0.00 @:0 B@:0");
        Wait(()=>Has(fake,"M27"),"initial SD check");
        Assert(!host.Connected && host.Connecting,"Enabled before SD status verification");
        fake.Feed(cardReport); fake.Feed("ok");
        Wait(()=>Has(fake,"M27 C"),"initial open SD file check");
        fake.Feed("Current file: "+currentFile); fake.Feed("ok");
        Wait(()=>host.Connected,"verified connection");
        Assert(!host.Connecting,"Connecting flag remained set");
        return host;
    }
    static void AckCardCheck(FakeChannel fake,int previousStatus,int previousFile,string report,string currentFile)
    {
        Wait(()=>fake.Written.Count(x=>Code(x)=="M27")>previousStatus,"SD preflight query");
        fake.Feed(report); fake.Feed("ok");
        Wait(()=>fake.Written.Count(x=>Code(x)=="M27 C")>previousFile,"open SD file preflight query");
        fake.Feed("Current file: "+currentFile); fake.Feed("ok");
    }
    static void IdlePreflight(FakeChannel fake,Action action)
    {
        int status=fake.Written.Count(x=>Code(x)=="M27"),file=fake.Written.Count(x=>Code(x)=="M27 C");
        action(); AckCardCheck(fake,status,file,"Not SD printing","(no file)");
    }
    static void ResetAck(PrinterTransport host, FakeChannel fake, string file)
    {
        IdlePreflight(fake,delegate{host.StartPrint(file);});
        Wait(()=>Has(fake,"M110 N0"),"line number reset");
        string reset=fake.Written.First(x=>Code(x)=="M110 N0");
        Assert(reset.StartsWith("N0 "),"Reset wasn't numbered zero");
        int star=reset.LastIndexOf('*'), checksum=0;
        foreach(char c in reset.Substring(0,star)) checksum^=(byte)c;
        Assert(Int32.Parse(reset.Substring(star+1))==checksum,"Incorrect checksum");
        fake.Feed("ok");
    }
    static void Test(string name,Action body) { body(); passed++; Console.WriteLine("PASS "+name); }
    static void Expect<T>(Action body) where T:Exception
    { try { body(); } catch(T) { return; } throw new Exception("Expected "+typeof(T).Name); }

    public static int Main(string[] args)
    {
        Directory.CreateDirectory(Root);
        try
        {
            Test("offset read, bounded update, readback and save",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    Expect<InvalidOperationException>(()=>h.ApplyProbeOffset(-1.5));
                    IdlePreflight(f,()=>h.ReadProbeOffset());
                    Wait(()=>Has(f,"M503"),"offset query");
                    f.Feed("echo:  M851 X-24 Y-16 Z-1.50");
                    f.Feed("ok");
                    Wait(()=>!h.Busy && h.ProbeOffset==-1.50,"offset readback");
                    Expect<InvalidOperationException>(()=>h.ApplyProbeOffset(-1.8));
                    Expect<InvalidOperationException>(()=>h.ApplyProbeOffset(Double.NaN));
                    IdlePreflight(f,()=>h.ApplyProbeOffset(-1.52));
                    Wait(()=>Has(f,"M851 Z-1.52"),"offset apply");
                    f.Feed("ok");
                    Wait(()=>f.Written.Count(x=>Code(x)=="M503")==2,"second readback");
                    f.Feed("echo: M851 Z-1.52");f.Feed("ok");
                    Wait(()=>!h.Busy && h.ProbeOffset==-1.52,"applied offset");
                    IdlePreflight(f,()=>h.SaveProbeOffset());
                    Wait(()=>Has(f,"M500"),"save command");f.Feed("ok");
                    Wait(()=>f.Written.Count(x=>Code(x)=="M503")==3,"save readback");
                    f.Feed("echo: M851 Z-1.52");f.Feed("ok");Wait(()=>!h.Busy,"save complete");
                    h.Disconnect();Assert(h.ProbeOffset==null,"stale offset after disconnect");
                }
            });
            Test("offset writes rejected during storage-card printing",delegate {
                FakeChannel f=new FakeChannel();using(PrinterTransport h=Connect(f,"SD printing byte 10/100","test.gcode")) {
                    Expect<InvalidOperationException>(()=>h.ApplyProbeOffset(-1));
                    Expect<InvalidOperationException>(()=>h.SaveProbeOffset());
                    Assert(!Has(f,"M500"),"save during SD print");
                }
            });
            Test("constructor and handshake send only identity and telemetry",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    Assert(f.Written.Length==4,"Unexpected startup commands");
                    Assert(!Has(f,"G28") && !f.Written.Any(x=>Code(x).StartsWith("M104")),"Unsafe auto-action");
                }
            });
            Test("one outstanding command, pause/resume, final motion wait",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    double progress=0; h.Progress+=x=>progress=x;
                    ResetAck(h,f,Gcode("; comment","G1 X10 F600","G1 X20 F600"));
                    Wait(()=>Has(f,"G1 X10 F600"),"first file line");
                    Assert(!Has(f,"G1 X20 F600"),"Unacknowledged line overrun");
                    h.Pause(); f.Feed("ok N1"); Thread.Sleep(180);
                    Assert(h.Paused && !Has(f,"G1 X20 F600"),"Pause leaked next file command");
                    h.Resume(); Wait(()=>Has(f,"G1 X20 F600"),"resumed file line"); f.Feed("ok N2");
                    Wait(()=>Has(f,"M400"),"final motion wait");
                    Assert(h.Printing && progress<1,"Completed before motion wait ack");
                    f.Feed("ok N3"); Wait(()=>!h.Printing,"print completion");
                    Wait(()=>progress==1,"final progress");
                }
            });
            Test("resend checksum frame and trailing stale ok drain",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("G1 X11 F600","G1 X22 F600"));
                    Wait(()=>Has(f,"G1 X11 F600"),"first line");
                    string first=f.Written.Last(); f.Feed("Resend: 1"); f.Feed("ok");
                    Thread.Sleep(70);
                    Assert(!Has(f,"G1 X22 F600"),"Resend's trailing ok advanced the file");
                    Wait(()=>f.Written.Count(x=>x==first)==2,"resend actual frame");
                    Assert(!Has(f,"G1 X22 F600"),"No acknowledgement for retransmission yet");
                    f.Feed("ok N1"); Wait(()=>Has(f,"G1 X22 F600"),"post-resend advance");
                    h.EmergencyStop();
                }
            });
            Test("cancel stops file feed and waits before heater off",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("M109 S200","G1 X33 F600"));
                    Wait(()=>Has(f,"M109 S200"),"blocking heat command"); h.CancelPrint(); Thread.Sleep(130);
                    Assert(!Has(f,"G1 X33 F600") && !Has(f,"M104 S0"),"Cancel bypassed pending acknowledgement");
                    Assert(h.Printing && h.Status.StartsWith("Canceling"),"Cancel completed prematurely");
                    f.Feed("ok"); Wait(()=>Has(f,"M104 S0"),"nozzle off"); f.Feed("ok");
                    Wait(()=>Has(f,"M140 S0"),"bed off"); f.Feed("ok");
                    Wait(()=>Has(f,"M107"),"fan off"); f.Feed("ok"); Wait(()=>!h.Printing,"canceled state");
                    Assert(!Has(f,"G1 X33 F600"),"Canceled file command escaped");
                }
            });
            Test("old resend request faults instead of replaying acknowledged motion",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("G1 X44 F600","G1 X55 F600"));
                    Wait(()=>Has(f,"G1 X44 F600"),"first line"); f.Feed("ok N1");
                    Wait(()=>Has(f,"G1 X55 F600"),"second line"); f.Feed("Resend:1");
                    Wait(()=>!h.Connected,"fault for stale resend");
                    Assert(f.Written.Count(x=>Code(x)=="G1 X44 F600")==1,"Replayed old motion");
                }
            });
            Test("explicit M112 bypasses blocked normal queue",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("M109 S200","G1 X66 F600")); Wait(()=>Has(f,"M109 S200"),"heat command");
                    h.EmergencyStop();
                    Assert(f.Written.Last()=="M112" && !h.Connected && !h.Printing,"Emergency request did not bypass queue");
                    Assert(!Has(f,"G1 X66 F600"),"File continued after emergency stop");
                }
            });
            Test("temperature parsing and target limits",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    TemperatureUpdate temperature=null; h.Temperatures+=x=>temperature=x;
                    f.Feed("T:201.25 /205.00 B:59.50 /60.00 @:11 B@:33");
                    Wait(()=>temperature!=null,"temperature event");
                    Assert(temperature.Nozzle==201.25 && temperature.NozzleTarget==205 && temperature.Bed==59.5 && temperature.BedTarget==60,"Incorrect temperatures");
                    int before=f.Written.Length;
                    Expect<ArgumentOutOfRangeException>(()=>h.SetTemperatures(261,60));
                    Expect<ArgumentOutOfRangeException>(()=>h.SetTemperatures(200,101));
                    Assert(f.Written.Length==before,"Invalid target wrote to transport");
                    IdlePreflight(f,delegate{h.SetTemperatures(200,60);}); Wait(()=>Has(f,"M104 S200"),"explicit nozzle target");
                    f.Feed("ok"); Wait(()=>Has(f,"M140 S60"),"explicit bed target"); f.Feed("ok");
                }
            });
            Test("file validation rejects temperature and firmware/storage commands",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    int before=f.Written.Length;
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M109 S261")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M190 S101")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M500")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M28 hacked.gcode")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M24")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M25")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M524")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M110 N0")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M303 S300")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M104 S2e3")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M104 SNaN")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M109 S200 B300 F1")));
                    Expect<InvalidDataException>(()=>h.StartPrint(Gcode("M104 S200 T1")));
                    Assert(!h.Printing && f.Written.Length==before,"Invalid file caused printer I/O");
                }
            });
            Test("advanced stale ack is ignored",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("G1 X77 F600","G1 X88 F600")); Wait(()=>Has(f,"G1 X77 F600"),"first line");
                    f.Feed("ok N0 P15 B3"); Thread.Sleep(100);
                    Assert(!Has(f,"G1 X88 F600"),"Stale ack advanced next line");
                    f.Feed("ok N1 P15 B3"); Wait(()=>Has(f,"G1 X88 F600"),"matching ack advance"); h.EmergencyStop();
                }
            });
            Test("unknown firmware never becomes ready",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=new PrinterTransport(delegate(string p,int b){return f;})) {
                    h.Connect("FAKE",115200); Wait(()=>Has(f,"M115"),"identity query");
                    f.Feed("FIRMWARE_NAME:RepRapFirmware"); f.Feed("ok");
                    Wait(()=>!h.Connecting,"handshake fault");
                    Assert(!h.Connected && f.Written.Length==1,"Unsupported firmware was enabled");
                }
            });
            Test("active job blocks disconnect and unrelated controls",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("M109 S200","G1 X99 F600")); Wait(()=>Has(f,"M109 S200"),"active job");
                    Expect<InvalidOperationException>(()=>h.Disconnect());
                    Expect<InvalidOperationException>(()=>h.Home());
                    Expect<InvalidOperationException>(()=>h.SetTemperatures(200,60));
                    Expect<InvalidOperationException>(()=>h.Cooldown());
                    Assert(h.Connected && h.Printing,"Busy command guard changed job state"); h.EmergencyStop();
                }
            });
            Test("printer reset ends active stream without replay",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    ResetAck(h,f,Gcode("G1 X100 F600","G1 X110 F600")); Wait(()=>Has(f,"G1 X100 F600"),"first line");
                    f.Feed("start"); Wait(()=>!h.Connected,"reset fault");
                    Assert(!h.Printing && !Has(f,"G1 X110 F600"),"Continued after printer reset");
                }
            });
            Test("failed emergency write is reported as not delivered",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    f.FailStopWrite=true; h.EmergencyStop();
                    Assert(!h.Connected && h.Status.StartsWith("Stop not delivered"),"Failed stop reported as delivered");
                }
            });
            Test("cancel during preflight sends no heater or motion commands",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    int status=f.Written.Count(x=>Code(x)=="M27"),open=f.Written.Count(x=>Code(x)=="M27 C");
                    h.StartPrint(Gcode("G1 X10 F600"));
                    Wait(()=>f.Written.Count(x=>Code(x)=="M27")>status,"preflight query"); h.CancelPrint();
                    AckCardCheck(f,status,open,"Not SD printing","(no file)");
                    Wait(()=>h.CardStatusKnown && !h.Printing,"early cancel complete");
                    Assert(!Has(f,"G1 X10 F600") && !Has(f,"M104 S0") && !Has(f,"M110 N0"),"Early cancellation sent a heater/motion/reset command");
                }
            });
            Test("routine telemetry does not block idle controls or start",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    Wait(()=>f.Written.Count(x=>Code(x)=="M105")>=2,"routine temperature poll");
                    Assert(!h.Busy && h.Connected,"Telemetry marked printer busy");
                    int status=f.Written.Count(x=>Code(x)=="M27"),open=f.Written.Count(x=>Code(x)=="M27 C");
                    h.StartPrint(Gcode("G1 X12 F600"));
                    Assert(h.Busy && h.Printing,"Pending poll blocked a valid start");
                    Assert(!Has(f,"M110 N0"),"Reset bypassed pending telemetry acknowledgement");
                    f.Feed("ok T:25 /0 B:25 /0"); AckCardCheck(f,status,open,"Not SD printing","(no file)");
                    Wait(()=>Has(f,"M110 N0"),"reset after telemetry and SD preflight");
                    f.Feed("ok"); Wait(()=>Has(f,"G1 X12 F600"),"file command after reset"); h.EmergencyStop();
                }
            });
            Test("active SD print is read-only and may disconnect",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f,"SD printing byte 123/456","JOB.GCO")) {
                    Assert(h.CardPrinting && h.CardStatusKnown && h.Busy && h.Connected,"SD job was not detected");
                    Expect<InvalidOperationException>(()=>h.Home());
                    Expect<InvalidOperationException>(()=>h.SetTemperatures(200,60));
                    Expect<InvalidOperationException>(()=>h.Cooldown());
                    Expect<InvalidOperationException>(()=>h.StartPrint(Gcode("G1 X10 F600")));
                    Assert(f.Written.Length==4,"SD monitor sent an unexpected control");
                    h.Disconnect(); Assert(!h.Connected,"Read-only SD connection would not disconnect");
                }
            });
            Test("paused or selected open SD file stays read-only",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f,"Not SD printing","PAUSED.GCO")) {
                    Assert(h.CardPrinting && h.Busy,"Open paused SD file was mistaken for idle");
                    Expect<InvalidOperationException>(()=>h.Home());
                    Assert(!Has(f,"G28"),"Homing was allowed during a paused SD job");
                }
            });
            Test("unrecognized SD status never enables live control",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=new PrinterTransport(delegate(string p,int b){return f;})) {
                    h.Connect("FAKE",115200); Wait(()=>Has(f,"M115"),"identity query");
                    f.Feed("FIRMWARE_NAME:Marlin"); f.Feed("ok"); Wait(()=>Has(f,"M105"),"temperature query");
                    f.Feed("ok T:25 /0 B:25 /0"); Wait(()=>Has(f,"M27"),"SD query");
                    Assert(!h.Connected,"Ready before SD response");
                    f.Feed("echo:Unknown command: M27"); f.Feed("ok"); Wait(()=>!h.Connecting,"SD-state fault");
                    Assert(!h.Connected && !h.CardStatusKnown && !Has(f,"G28"),"Unknown SD state was enabled");
                }
            });
            Test("homing preflight detects an SD job started since last poll",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    int status=f.Written.Count(x=>Code(x)=="M27"),open=f.Written.Count(x=>Code(x)=="M27 C");
                    h.Home(); AckCardCheck(f,status,open,"SD printing byte 10/900","NEWJOB.GCO");
                    Wait(()=>h.CardPrinting && h.CardStatusKnown,"new SD job detection");
                    Assert(!Has(f,"G28") && h.Connected,"Homing escaped SD preflight or connection failed");
                }
            });
            Test("USB-start preflight leaves an existing SD job untouched",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    int status=f.Written.Count(x=>Code(x)=="M27"),open=f.Written.Count(x=>Code(x)=="M27 C");
                    h.StartPrint(Gcode("M104 S200","G1 X15 F600"));
                    AckCardCheck(f,status,open,"SD printing byte 20/900","NEWJOB.GCO");
                    Wait(()=>h.CardPrinting && !h.Printing,"USB preflight blocked by SD job");
                    Assert(!Has(f,"M110 N0") && !Has(f,"M104 S200") && !Has(f,"M104 S0") && !Has(f,"G1 X15 F600"),"USB preflight modified the SD job");
                }
            });
            Test("five-second idle SD polling detects physical-screen print",delegate {
                FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                    int read=4; Stopwatch clock=Stopwatch.StartNew();
                    while(f.Written.Count(x=>Code(x)=="M27")<2)
                    {
                        if(clock.ElapsedMilliseconds>6500)throw new Exception("No routine SD status poll");
                        string[] writes=f.Written;
                        while(read<writes.Length) { string command=Code(writes[read++]); if(command=="M105")f.Feed("ok T:25 /0 B:25 /0"); }
                        Thread.Sleep(10);
                    }
                    Assert(h.Busy && !h.CardStatusKnown,"Unfinished SD recheck did not guard controls");
                    f.Feed("SD printing byte 30/900"); f.Feed("ok");
                    Wait(()=>f.Written.Count(x=>Code(x)=="M27 C")>=2,"routine open-file query");
                    f.Feed("Current file: SCREEN.GCO"); f.Feed("ok");
                    Wait(()=>h.CardPrinting && h.CardStatusKnown,"screen print detected");
                    Assert(h.Status.StartsWith("SD card print detected") && h.Busy,"SD monitor state incorrect");
                    Assert(f.Written.All(x=>new[]{"M115","M105","M27","M27 C"}.Contains(Code(x))),"Routine monitor sent more than read-only queries");
                }
            });
            foreach(string actualFile in args)
            {
                string selected=actualFile;
                Test("accept actual slicer output: "+Path.GetFileName(selected),delegate {
                    FakeChannel f=new FakeChannel(); using(PrinterTransport h=Connect(f)) {
                        ResetAck(h,f,selected);
                        Wait(()=>f.Written.Length>=4,"first real-file command");
                        Assert(h.Printing,"Real slicer output did not start"); h.EmergencyStop();
                    }
                });
            }
            Console.WriteLine("ALL "+passed+" TRANSPORT TESTS PASSED. Fake channels only; no printer accessed.");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
