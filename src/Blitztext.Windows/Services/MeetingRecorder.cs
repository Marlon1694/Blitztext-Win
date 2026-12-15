using System.Diagnostics;
using Blitztext.Speech;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Blitztext.Windows.Services;

/// <summary>
/// Records a meeting: the microphone and, for online meetings, what the PC plays (WASAPI
/// loopback), as two tracks of 16 kHz mono. The audio stays in memory as 16-bit until the
/// meeting is saved encrypted; nothing is written unencrypted to disk.
/// </summary>
public sealed class MeetingRecorder : IDisposable
{
    private const int TargetRate = 16_000;

    /// <summary>One track, resampled to 16 kHz in half-second blocks.</summary>
    private sealed class Track(int deviceRate, bool fillsGaps)
    {
        private readonly List<short[]> _blocks = [];
        private readonly List<float> _pending = [];
        private readonly object _lock = new();
        public long Count { get; private set; }
        public float Level { get; private set; }

        public void Add(float[] mono, double elapsedSeconds)
        {
            lock (_lock)
            {
                if (fillsGaps)
                {
                    // Loopback delivers nothing while the PC is silent: keep both tracks on one timeline.
                    var expected = (long)(elapsedSeconds * TargetRate) - (long)((_pending.Count + mono.Length) * (double)TargetRate / deviceRate);
                    if (expected - Count > TargetRate / 2)
                    {
                        Flush();
                        Append(new float[expected - Count]);
                    }
                }
                _pending.AddRange(mono);
                if (_pending.Count >= deviceRate / 2) Flush();
                float peak = 0;
                foreach (var sample in mono) peak = Math.Max(peak, Math.Abs(sample));
                Level = peak;
            }
        }

        private void Flush()
        {
            if (_pending.Count == 0) return;
            var resampled = deviceRate == TargetRate ? _pending.ToArray() : AudioConversion.Resample(_pending.ToArray(), deviceRate, TargetRate);
            _pending.Clear();
            Append(resampled);
        }

        private void Append(float[] samples)
        {
            var block = new short[samples.Length];
            for (var index = 0; index < samples.Length; index++)
            {
                block[index] = (short)Math.Round(Math.Clamp(samples[index], -1f, 1f) * short.MaxValue);
            }
            _blocks.Add(block);
            Count += block.Length;
        }

        public float[] Samples()
        {
            lock (_lock)
            {
                Flush();
                var result = new float[Count];
                var position = 0;
                foreach (var block in _blocks)
                {
                    for (var index = 0; index < block.Length; index++) result[position++] = block[index] / (float)short.MaxValue;
                }
                return result;
            }
        }
    }

    private readonly Stopwatch _clock = new();
    private WasapiCapture? _microphone;
    private WasapiLoopbackCapture? _loopback;
    private Track? _microphoneTrack;
    private Track? _systemTrack;

    /// <summary>The microphone or the PC sound stopped delivering (unplugged, device error).</summary>
    public event Action<string>? Failed;

    public bool IsRecording { get; private set; }
    public bool IncludesSystemAudio => _loopback is not null;
    public TimeSpan Elapsed => _clock.Elapsed;
    public float Level => Math.Max(_microphoneTrack?.Level ?? 0, _systemTrack?.Level ?? 0);

    public void Start(string? microphoneId, bool includeSystemAudio)
    {
        if (IsRecording) return;
        using var enumerator = new MMDeviceEnumerator();
        var device = !string.IsNullOrEmpty(microphoneId)
            ? TryDevice(enumerator, microphoneId) ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
            : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);

        _microphone = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 100);
        _microphoneTrack = new Track(_microphone.WaveFormat.SampleRate, fillsGaps: false);
        var microphoneFormat = _microphone.WaveFormat;
        _microphone.DataAvailable += (_, e) =>
            _microphoneTrack.Add(Microphone.ToMono(e.Buffer.AsSpan(0, e.BytesRecorded), microphoneFormat), _clock.Elapsed.TotalSeconds);
        _microphone.RecordingStopped += (_, e) => OnStopped(e, "Mikrofon");

        if (includeSystemAudio)
        {
            _loopback = new WasapiLoopbackCapture();
            _systemTrack = new Track(_loopback.WaveFormat.SampleRate, fillsGaps: true);
            var loopbackFormat = _loopback.WaveFormat;
            _loopback.DataAvailable += (_, e) =>
                _systemTrack.Add(Microphone.ToMono(e.Buffer.AsSpan(0, e.BytesRecorded), loopbackFormat), _clock.Elapsed.TotalSeconds);
            _loopback.RecordingStopped += (_, e) => OnStopped(e, "Ton des PCs");
        }

        _clock.Restart();
        IsRecording = true;
        _microphone.StartRecording();
        _loopback?.StartRecording();
        Log.Info($"Meeting recording started: {device.FriendlyName}, {microphoneFormat.SampleRate} Hz"
            + (_loopback is { } loop ? $", PC sound {loop.WaveFormat.SampleRate} Hz" : ""));
    }

    private void OnStopped(StoppedEventArgs e, string source)
    {
        if (e.Exception is { } error && IsRecording)
        {
            Log.Error($"Meeting capture ({source}) stopped: {error.Message}");
            Failed?.Invoke($"{source}: {error.Message}");
        }
    }

    /// <summary>Stops both tracks and returns them; the PC sound is null when it was not recorded.</summary>
    public (float[] Microphone, float[]? System, double Seconds) Stop()
    {
        IsRecording = false;
        _clock.Stop();
        try { _microphone?.StopRecording(); } catch (Exception ex) { Log.Error("Stopping the meeting microphone: " + ex.Message); }
        try { _loopback?.StopRecording(); } catch (Exception ex) { Log.Error("Stopping the PC sound: " + ex.Message); }
        var microphone = _microphoneTrack?.Samples() ?? [];
        var system = _systemTrack?.Samples();
        var seconds = _clock.Elapsed.TotalSeconds;
        DisposeCaptures();
        return (microphone, system, seconds);
    }

    /// <summary>Stops and throws the audio away.</summary>
    public void Discard()
    {
        IsRecording = false;
        _clock.Stop();
        try { _microphone?.StopRecording(); } catch (Exception) { }
        try { _loopback?.StopRecording(); } catch (Exception) { }
        DisposeCaptures();
    }

    private void DisposeCaptures()
    {
        _microphone?.Dispose();
        _loopback?.Dispose();
        _microphone = null;
        _loopback = null;
        _microphoneTrack = null;
        _systemTrack = null;
    }

    private static MMDevice? TryDevice(MMDeviceEnumerator enumerator, string id)
    {
        try
        {
            var device = enumerator.GetDevice(id);
            return device.State == DeviceState.Active ? device : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose() => Discard();
}
