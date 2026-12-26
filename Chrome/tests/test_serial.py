from playwright.sync_api import sync_playwright
from pathlib import Path
import os
os.chdir(Path(__file__).parent)
url=Path('../CosmicOrbit-Chromebook.html').resolve().as_uri()
def browser(s):
 return s.chromium.launch(executable_path=os.environ.get("CHROMIUM_PATH"),args=['--use-fake-device-for-media-stream','--use-fake-ui-for-media-stream'])
with sync_playwright() as s:
 b=browser(s);p=b.new_page(viewport={'width':1150,'height':860});p.set_default_timeout(6500)
 errors=[];p.on("pageerror",lambda e:errors.append(str(e)));p.on('console',lambda m:print(m.text[:140]) if m.type=='error' else None)
 p.add_init_script(path='mock.js');p.goto(url)
 def wait(state):
  for i in range(130):
   if p.evaluate(state):return
   p.wait_for_timeout(50)
  raise Exception((state,errors,p.locator("#status").inner_text(),p.locator("#log").inner_text()))
 def ev(expr):return p.evaluate(expr)
 def ok(state):assert ev(state),state;print("PASS "+state)
 ok('sim.prompts===0 && sim.opens===0')
 p.click('#choose');wait('document.querySelector("#percent").textContent==="25.0%"')
 ok('sim.prompts===1 && sim.opens===1 && sim.events.join(",")==="M115,M105,M27,M27 C"')
 ok('document.querySelector("#nozzle").textContent==="208.1 °C" && document.querySelector("#job").textContent.includes("SHIELD.GCO")')
 p.click('#camera');wait('!document.querySelector("#snap").disabled')
 with p.expect_download() as download:p.click('#snap')
 print("PASS camera and snapshot",download.value.suggested_filename)
 p.click('#camera')
 ev("sim.set(0)");wait('session===null')
 ok('document.querySelector("#nozzle").textContent==="— °C"')
 ev("sim.set(1)");wait('session?.verified');ok('sim.prompts===1 && sim.opens===2')
 p.reload();wait('session?.verified');ok("sim.prompts===0 && sim.opens===1")
 p.click('#disconnect');wait('session===null');p.reload();p.wait_for_timeout(200);ok("sim.opens===0 && sim.prompts===0 && !auto.checked")
 ev('sim.set(2)');p.click('#auto');p.wait_for_timeout(150);ok('sim.opens===0 && sim.prompts===0')
 ev('sim.model="Ender-3 V3 KE";sim.set(1)');wait('sim.opens===1 && session===null');ok('sim.events.join(",")==="M115"')
 ev('sim.model="Ender-3 V3 SE"');p.click('#choose');wait('session?.verified');ev('sim.fault()');wait('session===null');ev('sim.set(1)');ok("paused && sim.opens===2")
 p.set_viewport_size({'width':380,'height':790});ok('document.body.scrollWidth<=380')
 assert not errors,errors
 print("PASS no JS errors")
