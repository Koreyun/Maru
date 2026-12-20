using System.Text.Json;
using Couch.Core.Audio.Surround;
using Couch.Core.Logging;
using Microsoft.ML.OnnxRuntime;
using Serilog;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>What tools/voice-split wrote beside the model: its numbers and its tensors' names.</summary>
public sealed record VoiceSplitInfo
{
    public int SampleRate { get; init; } = 48000;
    public int FrameLength { get; init; } = 480;
    public int DelaySamples { get; init; }
    public string Input { get; init; } = "input_frame";
    public string States { get; init; } = "states";
    public string AttenuationLimit { get; init; } = "atten_lim_db";
    public string Output { get; init; } = "enhanced_audio_frame";
    public string StatesOut { get; init; } = "out_states";
    public string Snr { get; init; } = "lsnr";
    public string Model { get; init; } = "";
}

/// <summary>
/// DeepFilterNet3 (Hendrik Schröter et al., MIT or Apache-2.0), a model that keeps speech and takes
/// away the rest, as one streaming ONNX graph (made by tools/voice-split from the torchDF port):
/// 480 samples at 48 kHz in, the voice in them out, its memory passed from call to call.
/// Run by ONNX Runtime on the processor, one thread that does not spin: a call is a few hundred
/// microseconds, and the graphics card is left to games. Nothing is allocated per call.
/// </summary>
public sealed class OnnxVoiceSeparator : IVoiceSeparator
{
    public const string ModelFile = "voice-split.onnx", InfoFile = "voice-split.json";

    /// <summary>Where the model ships: beside the program.</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "models");

    private readonly InferenceSession _session;
    private readonly RunOptions _run = new();
    private readonly float[] _in, _states, _limit = [0f], _out, _statesOut, _snr;
    private readonly OrtValue[] _inputs, _outputs;
    private readonly string[] _inputNames, _outputNames;
    private readonly VoiceSplitInfo _info;
    private int _disposed;

    private OnnxVoiceSeparator(InferenceSession session, VoiceSplitInfo info)
    {
        _session = session;
        _info = info;
        int states = checked((int)Size(session.InputMetadata[info.States].Dimensions));
        _in = new float[info.FrameLength];
        _out = new float[info.FrameLength];
        _states = new float[states];
        _statesOut = new float[states];
        _snr = new float[Math.Max(1, (int)Size(session.OutputMetadata[info.Snr].Dimensions))];
        _inputNames = [info.Input, info.States, info.AttenuationLimit];
        _outputNames = [info.Output, info.StatesOut, info.Snr];
        _inputs =
        [
            OrtValue.CreateTensorValueFromMemory(_in, Shape(session.InputMetadata[info.Input].Dimensions, info.FrameLength)),
            OrtValue.CreateTensorValueFromMemory(_states, Shape(session.InputMetadata[info.States].Dimensions, states)),
            // No limit: the model takes away all it does not hear as voice (it goes back into the other speakers).
            OrtValue.CreateTensorValueFromMemory(_limit, Shape(session.InputMetadata[info.AttenuationLimit].Dimensions, 1)),
        ];
        _outputs =
        [
            OrtValue.CreateTensorValueFromMemory(_out, Shape(session.OutputMetadata[info.Output].Dimensions, info.FrameLength)),
            OrtValue.CreateTensorValueFromMemory(_statesOut, Shape(session.OutputMetadata[info.StatesOut].Dimensions, states)),
            OrtValue.CreateTensorValueFromMemory(_snr, Shape(session.OutputMetadata[info.Snr].Dimensions, _snr.Length)),
        ];
    }

    public int SampleRate => _info.SampleRate;
    public int FrameLength => _info.FrameLength;
    public int DelaySamples => _info.DelaySamples;

    /// <summary>The model from <paramref name="folder"/> (default <see cref="Folder"/>), warmed up; null with the reason when it is not there or will not load.</summary>
    public static OnnxVoiceSeparator? TryLoad(ILogger log, out string why, string? folder = null)
    {
        folder ??= Folder;
        string model = Path.Combine(folder, ModelFile), infoPath = Path.Combine(folder, InfoFile);
        if (!File.Exists(model) || !File.Exists(infoPath)) { why = $"the voice split's model is not installed ({model})"; return null; }
        InferenceSession? session = null;
        try
        {
            var info = JsonSerializer.Deserialize<VoiceSplitInfo>(File.ReadAllText(infoPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? throw new InvalidDataException($"{InfoFile} is empty");
            using var options = new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            // A spinning thread would keep a core busy between frames.
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            session = new InferenceSession(model, options);
            var separator = new OnnxVoiceSeparator(session, info);
            session = null;
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            separator.WarmUp();
            log.Line($"surround: voice split loaded ({info.Model}, {info.FrameLength} samples at {info.SampleRate} Hz, {info.DelaySamples} samples late, " +
                     $"{separator._states.Length} numbers of memory); warmed up in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
            why = "";
            return separator;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or JsonException or InvalidDataException or KeyNotFoundException or DllNotFoundException or TypeInitializationException or OverflowException)
        {
            session?.Dispose();
            why = $"the voice split's model would not load ({ex.Message})";
            return null;
        }
    }

    public void Separate(ReadOnlySpan<float> mono, Span<float> voice)
    {
        mono[..FrameLength].CopyTo(_in);
        _session.Run(_run, _inputNames, _inputs, _outputNames, _outputs);
        _statesOut.AsSpan().CopyTo(_states);
        _out.AsSpan().CopyTo(voice);
    }

    /// <summary>The first calls are slow (ONNX Runtime sets itself up): a few on silence, then its memory starts empty.</summary>
    private void WarmUp()
    {
        Span<float> sink = stackalloc float[FrameLength];
        var hum = new float[FrameLength];
        for (int i = 0; i < hum.Length; i++) hum[i] = 0.01f * MathF.Sin(i * 0.05f);
        for (int i = 0; i < 5; i++) Separate(hum, sink);
        Array.Clear(_states);
    }

    private static long Size(int[] dims) => dims.Aggregate(1L, (a, d) => a * Math.Max(1, d));

    // A free dimension (-1) takes the length it is given.
    private static long[] Shape(int[] dims, int length) =>
        dims.Length == 0 ? [] : dims.Count(d => d < 0) == 1 && dims.Length == 1 ? [length] : [.. dims.Select(d => (long)(d < 0 ? 1 : d))];

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var v in _inputs) v.Dispose();
        foreach (var v in _outputs) v.Dispose();
        _run.Dispose();
        _session.Dispose();
    }
}
