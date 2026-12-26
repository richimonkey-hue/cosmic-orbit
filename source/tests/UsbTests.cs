using System;
using System.Linq;
using System.Threading;
using PrintDesk;

static class UsbTests {
    static int checks;
    static void Must(bool ok,string msg) { if(!ok)throw new Exception(msg); Console.WriteLine("PASS "+msg);checks++; }
    static UsbDevice Candidate(string id,string label) {return UsbDevice.Parse(id,label,new[]{"COM7","COM33"});}
    public static int Main() {
        string id=@"USB\VID_1A86&PID_7523\5&7";
        var a=Candidate(id,"USB-SERIAL CH340 (COM33)");
        var b=Candidate(id+"2","USB-SERIAL CH340 (COM7)");
        Must(a!=null && UsbDevice.Choose(new[]{a}).Port=="COM33","USB bridge on a new PC");
        Must(UsbDevice.Choose(new[]{b}).Port=="COM7","renumbered port");
        Must(UsbDevice.Choose(new[]{a,b})==null,"ambiguous bridges stay closed");
        Must(UsbDevice.Choose(new[]{a,Candidate(id+"2","Ender-3 V3 SE (COM7)")}).Port=="COM7","named printer takes priority");
        Must(Candidate(id,"Stale device (COM2)")==null && Candidate(@"BTHENUM\TEST","Ender-3 V3 SE (COM7)")==null &&
            Candidate(@"USB\VID_1234&PID_ABCD\001","GPS (COM7)")==null,"skip stale, Bluetooth and unrelated ports");
        foreach(string model in new[]{"Ender-3 V3 KE","Unknown","Ender-3 V3 SE"}) {
            var f=new LifeChannel();var clock=new LifeClock();
            using(var host=new PrinterTransport(delegate(string p,int rate){if(rate!=115200)throw new Exception();return f;},()=>clock.Now)) {
                host.ConnectEnder("COM33");
                Must(f.Writes.Length==0,"allow boot settling");
                clock.Advance(2);LifeTests.Wait(()=>f.Writes.Length==1,"probe");
                f.Feed("FIRMWARE_NAME:Marlin 2.0 MACHINE_TYPE:"+model+" EXTRUDER_COUNT:1");f.Feed("ok");
                if(model!="Ender-3 V3 SE") {
                    LifeTests.Wait(()=>!host.Connecting,"reject");
                    Must(host.RejectedUsb && !host.Connected && f.Writes.SequenceEqual(new[]{"M115"}),"reject "+model+" without sending other commands");continue;
                }
                LifeTests.Wait(()=>f.Writes.Contains("M27"),"SD");
                f.Feed("Not SD printing");f.Feed("ok"); LifeTests.Wait(()=>f.Writes.Contains("M27 C"),"file");
                f.Feed("Current file: (no file)");f.Feed("ok");LifeTests.Wait(()=>host.Connected,"online");
                Console.WriteLine(String.Join(",",f.Writes));Must(f.Writes.Take(4).SequenceEqual(new[]{"M115","M105","M27","M27 C"}) && f.Writes.Skip(4).All(x=>x=="M105"),"read-only automatic handshake");
                f.FailRead=true;LifeTests.Wait(()=>!host.Connected,"unplug");
                Must(!host.HoldReconnect,"idle unplug permits reconnect");
            }
        }
        using(var ctx=new LifeContext()) {ctx.Host.EmergencyStop();Must(ctx.Host.HoldReconnect,"emergency stop blocks watcher");}
        using(var ctx=new LifeContext()) {ctx.Wire.Feed("!! THERMAL RUNAWAY");LifeTests.Wait(()=>!ctx.Host.Connected,"halt");Must(ctx.Host.HoldReconnect,"thermal fault blocks watcher");}
        Console.WriteLine("ALL "+checks+" USB CHECKS PASSED");return 0;
    }
}
