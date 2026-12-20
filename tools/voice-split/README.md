# Voice split model

Makes `voice-split.onnx` and `voice-split.json` for the AI voice split (Settings, Surround: upmix style, AI voice split). They go in `src/Couch.Platform.Windows/Models/`, which ships them beside the
program as `models\`.

```powershell
git clone --depth 1 -b torchDF-changes https://github.com/grazder/DeepFilterNet.git $env:TEMP\dfn
python -I tools\voice-split\make-model.py $env:TEMP\dfn src\Couch.Platform.Windows\Models
```

Needs Python with torch, torchaudio, onnx, onnxruntime, numpy and loguru; no Rust. It
prints how late the voice comes out (written as `delaySamples`) and how long one 10 ms call takes,
and leaves `voice.wav` and `rest.wav` from the checkout's noisy speech example in
`%TEMP%\maru-voice-split` to listen to by hand.
