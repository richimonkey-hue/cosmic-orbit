const sim=window.sim={events:[],wire:[],prompts:0,opens:0,devices:[],model:'Ender-3 V3 SE',n:0,b:0,num:0,selected:'',running:false,wakes:0,drops:0,pos:{X:110,Y:110,Z:10}};
class FakeLock extends EventTarget{
 async release(){this.released=true;sim.drops++;this.dispatchEvent(new Event('release'))}
}
Object.defineProperty(navigator,'wakeLock',{value:{request:async k=>{sim.wakes++;if(sim.deny||k!=='screen')throw Error('Denied');return sim.lock=new FakeLock()}}});
class Device extends EventTarget {
 getInfo(){return {usbVendorId:0x1a86,usbProductId:0x7523}}
 async open(opts){
  if(opts.baudRate!==115200||this.busy)throw Error('Wrong rate or already open');
  sim.opens++;this.busy=true;
  this.readable=new ReadableStream({start:c=>this.c=c});
  this.writable=new WritableStream({write:chunk=>{
   let cmd=new TextDecoder().decode(chunk).trim();sim.wire.push(cmd);
   let no=cmd.match(/^N(\d+) (.+)\*(\d+)$/);
   if(no){
    let cs=0;for(const c of cmd.split('*')[0])cs^=c.charCodeAt(0);
    if(cs!==+no[3]||+no[1]!==sim.num+1||cmd.length>94){sim.bad=true;throw Error('Invalid sequence')}
    if(sim.rs==+no[1]){sim.rs=0;return this.emit('Error:checksum mismatch, Last Line: '+sim.num+'\nResend: '+(+no[1])+'\nok')}
    sim.num++;cmd=no[2]
   }
   sim.events.push(cmd);
   if(cmd==='M110 N0')sim.num=0;
   if(sim.hold&&cmd.startsWith(sim.hold))return;
   if(cmd==='M112')return;
   if(sim.old&&no)return this.emit('Resend: 0\nok');
   if(cmd==='M24')sim.running=true;
   if(cmd==='M25')sim.running=false;
   if(cmd==='M524'){sim.running=false;sim.selected=''}
   if(cmd==='M23 /BOB.GCO')sim.selected=sim.swap?'X.GCO':'BOB.GCO';
   let m;
   if(m=cmd.match(/^M(104|109|190|140) S(\d+)/))sim[+m[1]<140?'n':'b']=+m[2];
   if(m=cmd.match(/^G1 ([XYZ])([\d.]+)/))sim.pos[m[1]]=+m[2];
   let reply={
   'M115':'FIRMWARE_NAME:Marlin V1.0.6 MACHINE_TYPE:'+sim.model+' EXTRUDER_COUNT:1\r\nok',
   'M105':'ok T:23.1 /'+sim.n+' B:22.5 /'+sim.b,
   'M27':sim.unknown?'weird\nok':sim.running?'SD printing byte 100/1000\nok':'Not SD printing\nok',
   'M27 C':'Current file: '+(sim.selected||'(no file)')+'\nok',
   'M114':'X:'+sim.pos.X+' Y:'+sim.pos.Y+' Z:'+sim.pos.Z+' E:0 Count X:0\nok',
   'M20':'Begin file list\nBOB.GCO 1000\nF/A.GCO 123\nBAD;T.GCO 34\nEnd file list\nok',
   'M23 /BOB.GCO':'File opened: BOB.GCO Size: 1000\nFile selected\nok'
   }[cmd]||'ok';
   setTimeout(()=>{if(this.busy)this.emit(reply)},sim.delay||1)
  }})
 }
 emit(reply){this.c.enqueue(new TextEncoder().encode(reply.slice(0,2)));this.c.enqueue(new TextEncoder().encode(reply.slice(2)+'\r\n'))}
 async close(){this.busy=false}
}
const bus=new EventTarget(),dev=new Device();
bus.getPorts=async()=>sim.devices;
bus.requestPort=async()=>{sim.prompts++;sim.devices=[dev];return dev};
Object.defineProperty(navigator,'serial',{value:bus});
sim.set=n=>{sim.devices=[dev,new Device()].slice(0,n);let event=new Event(n?'connect':'disconnect');event.port=dev;bus.dispatchEvent(event)};
sim.say=t=>dev.emit(t);
