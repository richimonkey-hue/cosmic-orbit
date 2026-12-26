const sim=window.sim={events:[],prompts:0,opens:0,devices:[],model:'Ender-3 V3 SE',conn:true};
class Device extends EventTarget {
 getInfo(){return {usbVendorId:0x1a86,usbProductId:0x7523}}
 async open(opts){
  if(opts.baudRate!==115200||this.busy)throw Error('Wrong rate or already open');
  sim.opens++;this.busy=true;
  this.readable=new ReadableStream({start:c=>this.c=c});
  this.writable=new WritableStream({write:chunk=>{
   const cmd=new TextDecoder().decode(chunk).trim();sim.events.push(cmd);
   let reply={'M115':'FIRMWARE_NAME:Marlin 2.0 MACHINE_TYPE:'+sim.model+' EXTRUDER_COUNT:1\r\nok','M105':'ok T:208.10 /205 B:60.0 /60','M27':'SD printing byte 250/1000\nok','M27 C':'Current file: SHIELD.GCO\nok'}[cmd];
   if(!reply)throw Error(cmd);
   this.c.enqueue(new TextEncoder().encode(reply.slice(0,5)));this.c.enqueue(new TextEncoder().encode(reply.slice(5)+'\r\n'))
  }})
 }
 async close(){this.busy=false}
}
const bus=new EventTarget(),dev=new Device();
bus.getPorts=async()=>sim.devices;
bus.requestPort=async()=>{sim.prompts++;sim.devices=[dev];return dev};
Object.defineProperty(navigator,'serial',{value:bus});
sim.set=n=>{sim.devices=[dev,new Device()].slice(0,n);let event=new Event(n?'connect':'disconnect');event.port=dev;bus.dispatchEvent(event)};
sim.fault=()=>dev.c.enqueue(new TextEncoder().encode('!! THERMAL RUNAWAY\n'));
if(localStorage.getItem('co3.key'))sim.devices=[dev];
