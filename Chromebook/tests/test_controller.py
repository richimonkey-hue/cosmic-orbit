from playwright.sync_api import sync_playwright
from pathlib import Path
import os
HERE = Path(__file__).resolve().parent
import json,re
cases=0
with sync_playwright() as pw:
 b=pw.chromium.launch(executable_path=os.environ.get("CHROMIUM_PATH"),args=['--use-fake-device-for-media-stream','--use-fake-ui-for-media-stream'])
 p=b.new_page(viewport={'width':1120,'height':770});p.set_default_timeout(7000)
 errors=[];p.on('pageerror',lambda e:errors.append(str(e)))
 p.add_init_script(path=str(HERE/'mock.js'))
 p.goto((HERE.parent/'CosmicOrbit-Chromebook-Controller.html').as_uri())
 ev=p.evaluate
 def wait(expr):
  try:
   for i in range(320):
    if ev(expr):return
    p.wait_for_timeout(25)
   raise TimeoutError(expr)
  except:
   print('FAIL',expr,errors,ev('[s?.busy,s?.card,s?.usb?.stage,sim.events.slice(-16),$("notice").textContent,$("hint").textContent]'));raise
 def ok(expr,label):
  global cases
  assert ev(expr),(label,expr,errors,ev('sim.events.slice(-12)'),ev('$("notice").textContent'))
  cases+=1;print('PASS',label,flush=True)
 def click(id):p.click('#'+id)
 def yes(id):click(id);click('yes')
 def ready():wait('s?.ready && !s.busy && !s.poll')
 def conn():click('choose');ready()
 def load(data):
  p.set_input_files('#file',{'name':'Test.gcode','mimeType':'text/plain','buffer':data.encode()})
  wait('!busyFile')
 m=json.load(open(HERE.parents[1]/'Profiles/ender3-v3-se-machine.json'))
 sample=m['machine_start_gcode'].replace('[bed_temperature_initial_layer_single]','60').replace('[nozzle_temperature_initial_layer]','205')+'\nG92 E0\nG1 X10 Y10 Z0.28 E1\n'+m['machine_end_gcode']
 longfile=sample.replace('G1 X10 Y10 Z0.28 E1','G1 X10 Y10 Z0.28 E1\n'*160)
 ok('!sim.events.length && !sim.prompts','offline')
 click('demo');ready();click('open');yes('start');wait('s?.usb?.sent>1');click('pause');wait('s?.usb?.paused');yes('cancel');ready()
 ok('sim.opens===0 && !file?.real','demo USB isolation')
 click('disconnect');wait('!s');ok('file===null','demo sample cleared')
 conn();ok('sim.events.join(",")==="M115,M105,M27,M27 C"','read-only handshake')
 click('awake');wait('lock!==null');ev('sim.lock.release()');wait('sim.wakes>=3 && lock!==null');click('awake');wait('!lock')
 ok('sim.drops===sim.wakes','wake lock release and recovery')
 yes('pla');ready();ok('sim.n===205 && sim.b===60','PLA')
 yes('petg');ready();ok('sim.n===235 && sim.b===80','PETG')
 click('cool');ready();ok('!sim.b&&!sim.n','cooldown')
 p.get_by_text('Custom temperatures & fan').click();p.fill('#hot','300');click('setHeat');ok('!sim.n && !$("dialog").open','overtemp blocked')
 p.fill('#fan','50');click('setFan');ready();ok('sim.events.includes("M106 S128")','fan')
 ok('document.querySelector("[data-axis]").disabled','jog lock')
 yes('home');ready();p.click('[data-axis="Z+"]');ready();ok('s.pos.Z===11','homing and Z')
 click('sd');click('list');ready();ok('s.entries.length===1','safe SD listing')
 p.select_option('#files','BOB.GCO');yes('start');wait('s?.card.state==="printing" && !s.busy')
 ok('$("home").disabled && $("pla").disabled && $("percent").textContent==="10.0%"','SD print and control interlock')
 click('pause');ready();ok('s.held==="BOB.GCO"','SD pause');yes('resume');ready();ok('sim.running','SD resume');yes('cancel');ready();ok('!sim.running&&!sim.selected','SD cancel')
 click('usb')
 for bad in ['M112','M104 S280','M109 R999','G1 Z-50','M502','M24','M302 S0','G1 X5 M112','M104 S110 S999','G1 X999','M92 E100','M110 N0']:
  load(sample+'\n'+bad);ok('!file && $("start").disabled','blocked '+bad)
 load(sample);ok('!!file','Creality start and end G-code')
 ev('sim.rs=4');yes('start');wait('!s?.busy && $("notice").textContent.includes("finished")')
 ready()
 ok('!sim.bad && sim.wire.filter(v=>v.startsWith("N4 ")).length===2 && sim.events.join(",").includes("M104 S0,M140 S0,M107,G90,M82,M400") && !lock','numbered stream, current-line resend, motion drain, release')
 load(longfile);yes('start');wait('s?.usb?.sent>3');click('pause');wait('s?.usb?.paused')
 ok('!!lock && $("disconnect").disabled && $("awake").disabled','awake during USB pause')
 yes('resume');wait('s?.usb?.sent>25');yes('cancel');ready();ok('sim.events.includes("M400")&&!sim.n&&!sim.b&&!lock','resume, cancel, heaters off')
 ev('sim.deny=true');yes('start');wait('$("dialog").open && $("question").textContent.includes("awake")');click('back');ready();ok('!s.usb&&!lock','denied wake request asks before sending')
 ev('sim.deny=false;sim.selected="OTHER.GCO"');yes('start');ready();ok('s.card.state==="open" && !s.usb && $("resume").hidden','preflight catches externally selected file')
 ev('sim.selected="";sim.unknown=true;poll(s)');ready();ok('$("home").disabled && $("start").disabled','unrecognized SD response locks controls')
 ev('sim.unknown=false;poll(s)');ready();ev('sim.hold="M109"');yes('start');wait('s?.pending?.cmd.startsWith("M109")');click('estop');wait('!s');ok('sim.events.at(-1)==="M112" && !lock && paused','emergency bypasses blocked queue')
 ev('sim.hold=""');conn();yes('start');wait('s?.usb?.sent>2');ev('sim.set(0)');wait('!s');ev('sim.set(1)');p.wait_for_timeout(200);ok('!s && paused && !lock','no automatic reconnect during USB interruption')
 conn();ev('sim.old=true');yes('start');wait('!s');ok('paused && !lock','resend of old command rejected')
 ev('sim.old=false');conn();ev('sim.say("start")');wait('!s');ok('paused','printer reset')
 ev('sim.model="Ender-3 V3 KE"');click('choose');wait('!s');ok('sim.events.at(-1)==="M115"','wrong device rejected')
 ev('sim.model="Ender-3 V3 SE"');conn();ev('sim.say("!! THERMAL RUNAWAY")');wait('!s');ok('paused','thermal fault')
 conn();ev('sim.set(0)');wait('!s');ev('sim.set(1)');ok('paused && !s','hot reconnect blocked')
 ev('sim.n=0;sim.b=0');conn();ev('sim.set(0)');wait('!s');ev('sim.set(1)');ready();ok('s.verified','idle USB reconnect')
 click('camera');wait('!$("snap").disabled')
 with p.expect_download() as dl:click('snap')
 assert dl.value.suggested_filename.endswith('.png');click('camera')
 for width in (1366,1024,800,768,375):
  p.set_viewport_size({'width':width,'height':768});ok('document.body.scrollWidth<=innerWidth','fits '+str(width))
 assert not errors,errors
 print(cases,'checks plus camera snapshot and no JS errors')
