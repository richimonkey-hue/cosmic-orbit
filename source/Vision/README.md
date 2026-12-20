# Local AI helper

This optional, separate process performs local ONNX inference. It never opens a camera, contacts a printer, uploads an image, or downloads files. The app remains responsible for explicit camera/model setup, monitoring state, alerts, and any separately enabled print action.

The helper requires the official Obico failure model, **202,223,918 bytes**, SHA-256 **0a6ebd8e30dbf6a450c50f9c0a5406f04ba7eb1c99fd5996e888c78bb383b9aa**. Model files are not included in the application archive. The helper verifies the complete file before opening an inference session.

The model has one class, `failure`. It does not detect remaining spool capacity, establish filament runout, guarantee detection of a malfunction, or prove a print is safe when its score is low.

Start the persistent helper:

```
CosmicOrbit.Vision.exe --model "C:\path\to\model-weights-5a6b1be1fa.onnx" --serve
```

Its first stdout line is JSON with `ready: true` after model verification and loading. Each subsequent input line is JSON:

```
{"id":"frame-1","imagePath":"C:\\path\\to\\local-frame.jpg"}
```

Successful responses contain `id`, `ok: true`, `score`, normalized `boxes` (`x1`, `y1`, `x2`, `y2`, `confidence`), and `elapsedMs`. `score` is the largest valid model confidence, not a calibrated probability of print failure. Bounding boxes above 0.05 confidence are reduced by intersection-over-union suppression at 0.45 and capped at 20. Failures return `ok: false` and an error, never an invented zero score. Send `{"operation":"shutdown"}` or close stdin to release the model.

For a single image use `--analyze "C:\path\to\local-frame.jpg"`; `--info` verifies and loads the model without analyzing an image.

The adapter independently implements image decoding, bilinear resizing, BGR-to-RGB conversion, 0–1 float normalization, channels-first tensor layout, and normalized output decoding. It does not incorporate Obico server source code. The model's origin is Obico; do not describe that model as MIT licensed. The upstream server repository is AGPL-3.0, and no separate weight-license statement was identified in its model directory. Preserve the model origin and hash notices when providing the optional download.

Microsoft ONNX Runtime 1.20.1 and its Microsoft-managed dependencies are distributed with their licenses and notices. Native inference uses at most two intra-operation CPU threads. No GPU, Docker, Python, account, or cloud inference is required.

Sources:

- https://github.com/TheSpaghettiDetective/obico-server/tree/release/ml_api/model
- https://github.com/TheSpaghettiDetective/obico-server/blob/release/ml_api/model/model-weights.onnx.url
- https://github.com/TheSpaghettiDetective/obico-server/blob/release/ml_api/model/model-weights.onnx.sha256
- https://onnxruntime.ai/docs/get-started/with-csharp.html

To rebuild, place the required x64 runtime DLLs in the application's `Vision` directory and run `build.ps1`. The main app build does not recursively compile this helper's source.
