# Browser checks

Use Python 3, Playwright for Python and a Chromium headless shell. Set CHROMIUM_PATH to your shell executable if you use a custom browser. From the repository root run the following.

```sh
python -m pip install playwright
python -m playwright install chromium
python Chromebook/tests/test_controller.py
python Chromebook/tests/test_wake.py
```

The controller checks use a fake serial device, simulated permission responses and fake camera. The wake test uses demo mode and the Chromium screen wake-lock API with a test permission grant. Its denial check expects a headless shell that defaults to denial when that grant is cleared. These tests do not measure real screen power, print quality or physical printer behavior.
