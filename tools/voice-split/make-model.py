"""
Makes Maru's voice split model (setting SurroundAiSplit): DeepFilterNet3 as one streaming ONNX graph,
480 samples at 48 kHz per call with its memory passed in and out, plus voice-split.json with its numbers.

The streaming graph comes from the torchDF port in grazder's DeepFilterNet fork (MIT or Apache-2.0,
as DeepFilterNet itself); the weights are upstream DeepFilterNet3's, which that checkout carries in
models/DeepFilterNet3.zip. Nothing here is shipped but the two files it writes.

    git clone --depth 1 -b torchDF-changes https://github.com/grazder/DeepFilterNet.git <checkout>
    python -I make-model.py <checkout> <out folder>

Needs torch, torchaudio, onnx, onnxruntime, numpy and loguru. The Rust libdf is not needed:
the export only asks it for the ERB band widths, which are worked out here as libDF/src/lib.rs does.
"""

import json
import math
import os
import sys
import tempfile
import time
import types
import wave
import zipfile

FRAME = 480
RATE = 48000
PINNED = "1097015d53ced78fb234e7d7071a5dd4446e3952"  # torchDF-changes, 2026-12-19


def stand_in_libdf():
    """libdf's DF state, as far as loading the model needs it (libDF/src/lib.rs erb_fb)."""
    def f2e(f):
        return 9.265 * math.log1p(f / (24.7 * 9.265))

    def e2f(e):
        return 24.7 * 9.265 * (math.exp(e / 9.265) - 1.0)

    class DF:
        def __init__(self, sr, fft_size, hop_size, nb_bands, min_nb_erb_freqs=1):
            self._sr, self._fft, self._hop, self._nb, self._min = sr, fft_size, hop_size, nb_bands, min_nb_erb_freqs

        def sr(self):
            return self._sr

        def fft_size(self):
            return self._fft

        def hop_size(self):
            return self._hop

        def nb_erb(self):
            return self._nb

        def erb_widths(self):
            import numpy as np
            sr, fft, nb, least = self._sr, self._fft, self._nb, self._min
            width = sr / fft
            low, high = f2e(0.0), f2e(sr // 2)
            step = (high - low) / nb
            erb, prev, over = [0] * nb, 0, 0
            for i in range(1, nb + 1):
                fb = int(math.floor(e2f(low + i * step) / width + 0.5))  # Rust rounds half away from zero
                n = fb - prev - over
                if n < least:
                    over, n = least - n, least
                else:
                    over = 0
                erb[i - 1], prev = n, fb
            erb[-1] += 1
            too = sum(erb) - (fft // 2 + 1)
            if too > 0:
                erb[-1] -= too
            return np.array(erb, dtype=np.uint64)

    def missing(*_, **__):
        raise NotImplementedError("not needed for the export")

    def unit_norm_init(num_freq_bins):
        import numpy as np
        # libDF/src/lib.rs UNIT_NORM_INIT, as pyDF hands it over: [1, bins].
        return np.linspace(0.001, 0.0001, num_freq_bins, dtype=np.float32).reshape(1, num_freq_bins)

    module = types.ModuleType("libdf")
    module.DF, module.unit_norm_init = DF, unit_norm_init
    module.erb = module.erb_inv = module.erb_norm = module.unit_norm = missing
    sys.modules["libdf"] = module

    # appdirs only names a download cache, which a model given by its folder never uses.
    try:
        import appdirs  # noqa: F401
    except ImportError:
        cache = types.ModuleType("appdirs")
        cache.user_cache_dir = lambda name: os.path.join(tempfile.gettempdir(), name)
        sys.modules["appdirs"] = cache


def main(checkout, out):
    import numpy as np
    import onnxruntime as ort
    import torch
    import torchaudio

    checkout = os.path.abspath(checkout)
    head = open(os.path.join(checkout, ".git", "HEAD")).read().strip()
    print(f"checkout: {checkout} ({head}; made with {PINNED})")
    sys.path[:0] = [os.path.join(checkout, "torchDF"), os.path.join(checkout, "DeepFilterNet")]
    stand_in_libdf()

    work = os.path.join(tempfile.gettempdir(), "maru-voice-split")
    os.makedirs(work, exist_ok=True)
    weights = os.path.join(work, "DeepFilterNet3")
    if not os.path.isdir(weights):
        with zipfile.ZipFile(os.path.join(checkout, "models", "DeepFilterNet3.zip")) as z:
            z.extractall(os.path.dirname(weights))

    from torch_df_streaming import TorchDFPipeline  # noqa: E402 (needs the paths above)

    torch.manual_seed(0)
    pipeline = TorchDFPipeline(device="cpu", model_base_dir=weights)
    model = pipeline.torch_streaming_model
    states = pipeline.states
    limit = pipeline.atten_lim_db
    frame = torch.zeros(FRAME)
    model(frame, states, limit)

    path = os.path.join(out, "voice-split.onnx")
    torch.onnx.export(torch.jit.script(model), (frame, states, limit), path, verbose=False,
                      input_names=["input_frame", "states", "atten_lim_db"],
                      output_names=["enhanced_audio_frame", "out_states", "lsnr"], opset_version=14)
    print(f"exported {path}: {os.path.getsize(path) / 1e6:.1f} MB, {states.numel()} numbers of memory")

    options = ort.SessionOptions()
    options.intra_op_num_threads = 1
    options.inter_op_num_threads = 1
    options.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    session = ort.InferenceSession(path, options, providers=["CPUExecutionProvider"])

    # Noisy speech from the checkout: how late the voice comes out, and how long a call takes.
    example = os.path.join(checkout, "torchDF", "examples", "A1CIM28ZUCA8RX_M_Street_Near_Regular_SP_Mobile_Primary.wav")
    # Python's own wave module: torchaudio needs a sound library that may not be installed.
    with wave.open(example) as w:
        if w.getsampwidth() != 2:
            sys.exit(f"{example}: 16-bit sound expected")
        rate, channels = w.getframerate(), w.getnchannels()
        audio = np.frombuffer(w.readframes(w.getnframes()), dtype="<i2").astype(np.float32) / 32768
    audio = audio.reshape(-1, channels).mean(axis=1)
    if rate != RATE:
        audio = torchaudio.functional.resample(torch.from_numpy(audio), rate, RATE).numpy()
    audio = audio[: (len(audio) // FRAME) * FRAME].astype(np.float32)
    s = np.zeros(states.numel(), dtype=np.float32)
    lim = np.array(0.0, dtype=np.float32) if limit.ndim == 0 else np.zeros(limit.shape, dtype=np.float32)
    voice, took = [], []
    for i in range(0, len(audio), FRAME):
        t0 = time.perf_counter()
        y, s, _ = session.run(None, {"input_frame": audio[i:i + FRAME], "states": s, "atten_lim_db": lim})
        took.append(time.perf_counter() - t0)
        voice.append(y)
    voice = np.concatenate(voice)

    # The delay: where the voice lines up best with what went in (it is mostly that speech).
    best, delay = -1.0, 0
    for d in range(0, 4 * FRAME + 1):
        a, b = audio[: len(audio) - d], voice[d:]
        c = float(np.dot(a, b) / (np.linalg.norm(a) * np.linalg.norm(b) + 1e-9))
        if c > best:
            best, delay = c, d
    took = sorted(took[50:])
    median, worst = took[len(took) // 2] * 1000, took[int(len(took) * 0.99)] * 1000
    print(f"voice comes out {delay} samples late ({delay / RATE * 1000:.1f} ms; match {best:.2f}); "
          f"a call takes {median:.2f} ms (99% within {worst:.2f} ms) of the {FRAME / RATE * 1000:.0f} ms it may")
    # To listen to by hand: what the model heard as voice, and the rest (lined up), in the work folder.
    rest = audio[: len(audio) - delay] - voice[delay:]
    for name, sound in (("voice.wav", voice[delay:]), ("rest.wav", rest)):
        with wave.open(os.path.join(work, name), "wb") as w:
            w.setnchannels(1)
            w.setsampwidth(2)
            w.setframerate(RATE)
            w.writeframes((np.clip(sound, -1, 1) * 32767).astype("<i2").tobytes())
    info = {
        "model": f"DeepFilterNet3, torchDF streaming export ({PINNED[:7]})",
        "sampleRate": RATE,
        "frameLength": FRAME,
        "delaySamples": delay,
        "input": "input_frame", "states": "states", "attenuationLimit": "atten_lim_db",
        "output": "enhanced_audio_frame", "statesOut": "out_states", "snr": "lsnr",
        "callMs": round(median, 3),
    }
    with open(os.path.join(out, "voice-split.json"), "w") as f:
        json.dump(info, f, indent=2)
    print(json.dumps(info, indent=2))
    print(f"voice.wav and rest.wav to listen to by hand: {work}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    os.makedirs(sys.argv[2], exist_ok=True)
    main(sys.argv[1], sys.argv[2])
