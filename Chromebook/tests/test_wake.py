from pathlib import Path
import os
HERE = Path(__file__).resolve().parent
from playwright.sync_api import sync_playwright
with sync_playwright() as pw:
 b=pw.chromium.launch(executable_path=os.environ.get("CHROMIUM_PATH"))
 c=b.new_context()
 c.grant_permissions(['screen-wake-lock'])
 p=c.new_page();p.set_default_timeout(5000)
 p.goto((HERE.parent/'CosmicOrbit-Chromebook-Controller.html').as_uri())
 p.click('#demo');p.click('#open');p.click('#start');p.click('#yes')
 p.get_by_text('✓ Keeping screen awake').wait_for();assert p.evaluate('lock && !lock.released')
 print('Native lock active in local file')
 p.click('#pause');p.get_by_text('USB print paused').wait_for();assert p.evaluate('!lock.released')
 print('Held in pause')
 p.click('#cancel');p.click('#yes');p.get_by_text('Automatic during USB prints').wait_for();assert p.evaluate('!lock && !manualWake')
 print('Released on stop')
 p.click('#awake');p.get_by_text('✓ Keeping screen awake').wait_for()
 p.click('#disconnect');p.get_by_text('Automatic during USB prints').wait_for();assert p.evaluate('!lock && manualWake')
 print('Manual lock released after disconnect')
 c.clear_permissions();p.click('#awake');p.click('#demo');p.click('#open');p.click('#start');p.click('#yes')
 p.get_by_text('Demo · Chrome could not keep the screen awake').wait_for()
 assert p.evaluate('s.usb.sent===0 && !lock')
 print('Denied permission prevented print until explicit override')
 p.click('#back');p.get_by_text('Automatic during USB prints').wait_for()
