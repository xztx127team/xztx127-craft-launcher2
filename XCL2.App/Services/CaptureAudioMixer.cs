using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using XCL2.App.Models;

namespace XCL2.App.Services;

internal sealed class CaptureAudioMixer : IDisposable
{
    internal const int Rate = 48000;
    private readonly List<Input> _inputs = new();
    private readonly int _channels;
    private float[] _mix = Array.Empty<float>();
    private readonly object _gate = new();
    private bool _acceptAudio;
    private bool _ended;
    private Exception? _failure;

    private sealed class Input(WasapiCapture device, BufferedWaveProvider buffer, ISampleProvider samples, float volume)
    {
        internal readonly WasapiCapture Device = device;
        internal readonly BufferedWaveProvider Buffer = buffer;
        internal ISampleProvider Samples = samples;
        internal float[] Scratch = Array.Empty<float>();
        internal readonly float Volume = volume;
    }

    internal CaptureAudioMixer(CaptureSettings settings)
    {
        _channels = settings.MonoAudio ? 1 : 2;
        try
        {
            if (settings.RecordSystemAudio) Add(new WasapiLoopbackCapture(), settings.SystemAudioVolume);
            if (settings.RecordMicrophone && settings.MicrophoneConsent) Add(new WasapiCapture(), settings.MicrophoneVolume);
        }
        catch (Exception ex)
        {
            Dispose();
            throw new IOException("无法打开所选的声音设备。请检查默认播放设备、麦克风和系统隐私设置，也可关闭对应声源后重试。", ex);
        }
    }

    private void Add(WasapiCapture device, int percent)
    {
        try
        {
            var buffer = new BufferedWaveProvider(device.WaveFormat) { BufferDuration = TimeSpan.FromSeconds(2), DiscardOnBufferOverflow = true };
            var input = new Input(device, buffer, SampleProvider(buffer), percent / 100f);
            device.DataAvailable += (_, e) =>
            {
                lock (_gate) if (_acceptAudio) buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };
            device.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) lock (_gate) _failure ??= e.Exception;
            };
            _inputs.Add(input);
            device.StartRecording();
        }
        catch
        {
            if (!_inputs.Any(i => i.Device == device)) device.Dispose();
            throw;
        }
    }

    private static ISampleProvider SampleProvider(BufferedWaveProvider buffer)
    {
        var samples = buffer.ToSampleProvider();
        return samples.WaveFormat.SampleRate == Rate ? samples : new WdlResamplingSampleProvider(samples, Rate);
    }

    internal void AcceptAudio(bool accept)
    {
        lock (_gate)
        {
            if (_ended) return;
            _acceptAudio = accept;
            foreach (var input in _inputs)
            {
                input.Buffer.ClearBuffer();
                input.Samples = SampleProvider(input.Buffer);
            }
        }
    }

    internal byte[] ReadPcm(int frames)
    {
        int length = frames * _channels;
        if (_mix.Length < length) _mix = new float[length];
        else Array.Clear(_mix, 0, length);
        lock (_gate)
        {
            if (_failure != null) throw new IOException("声音设备已断开或系统已停止传送音频，请检查声音设置。", _failure);
            foreach (var input in _inputs)
            {
                var sourceChannels = input.Samples.WaveFormat.Channels;
                int requested = frames * sourceChannels;
                if (input.Scratch.Length < requested) input.Scratch = new float[requested];
                var chunk = input.Scratch;
                int count = input.Samples.Read(chunk, 0, requested);
                for (int i = 0; i < count / sourceChannels; i++)
                {
                    int start = i * sourceChannels;
                    var left = chunk[start];
                    var right = sourceChannels == 1 ? left : chunk[start + 1];
                    // Keep center-channel speech from a surround playback device in a stereo export.
                    if (sourceChannels > 2) { left += .707f * chunk[start + 2]; right += .707f * chunk[start + 2]; }
                    if (_channels == 1) _mix[i] += (left + right) * .5f * input.Volume;
                    else { _mix[2 * i] += left * input.Volume; _mix[2 * i + 1] += right * input.Volume; }
                }
            }
        }
        var pcm = new byte[length * 2];
        for (int i = 0; i < length; i++)
        {
            short sample = (short)(Math.Clamp(_mix[i], -1f, 1f) * short.MaxValue);
            pcm[2 * i] = (byte)sample;
            pcm[2 * i + 1] = (byte)(sample >> 8);
        }
        return pcm;
    }

    internal void StopCapture()
    {
        lock (_gate)
        {
            if (_ended) return;
            _ended = true;
            _acceptAudio = false;
        }
        foreach (var input in _inputs) input.Device.StopRecording();
    }

    public void Dispose()
    {
        lock (_gate) _acceptAudio = false;
        foreach (var input in _inputs) input.Device.Dispose();
        _inputs.Clear();
    }
}
