using System.Drawing;
using System.IO;
using System.Text;

namespace XCL2.App.Services;

// AVI 1.0 with independently decodable JPEG frames and optional interleaved PCM.
internal sealed class LegacyAviWriter : IDisposable
{
    private readonly BinaryWriter _writer;
    private readonly List<(uint Id, int Offset, int Size)> _index = new();
    private readonly long _riff, _movi, _totalFrames, _videoLength, _audioLength;
    private readonly int _alignment;
    private int _frames, _samples;
    private long Position => _writer.BaseStream.Position;
    public bool NearLimit => Position + 16L * _index.Count >= 1_900_000_000L;
    private static uint Id(string code) => (uint)(code[0] | code[1] << 8 | code[2] << 16 | code[3] << 24);

    internal LegacyAviWriter(string path, Size size, int fps, int channels)
    {
        _writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read), Encoding.ASCII);
        _alignment = channels * 2;
        try
        {
            _riff = Begin("RIFF"); Four("AVI ");
            var header = Begin("LIST"); Four("hdrl");
            var main = Begin("avih");
            Int(1_000_000 / fps); Int(0); Int(0); Int(0x110);
            _totalFrames = Position; Int(0); Int(0); Int(channels == 0 ? 1 : 2); Int(0);
            Int(size.Width); Int(size.Height); Int(0); Int(0); Int(0); Int(0);
            End(main);
            var video = Begin("LIST"); Four("strl");
            _videoLength = StreamHeader("vids", Id("MJPG"), 1, fps, 0, size);
            var format = Begin("strf"); Int(40); Int(size.Width); Int(size.Height);
            Short(1); Short(24); Four("MJPG"); Int(checked(size.Width * size.Height * 3));
            Int(0); Int(0); Int(0); Int(0); End(format); End(video);
            if (channels > 0)
            {
                var audio = Begin("LIST"); Four("strl");
                _audioLength = StreamHeader("auds", 0, _alignment, CaptureAudioMixer.Rate * _alignment, _alignment, Size.Empty);
                format = Begin("strf"); Short(1); Short(channels); Int(CaptureAudioMixer.Rate);
                Int(CaptureAudioMixer.Rate * _alignment); Short(_alignment); Short(16);
                End(format); End(audio);
            }
            End(header);
            _movi = Begin("LIST"); Four("movi");
        }
        catch { _writer.Dispose(); throw; }
    }

    private long StreamHeader(string type, uint handler, int scale, int rate, int sampleSize, Size size)
    {
        var chunk = Begin("strh"); Four(type); _writer.Write(handler); Int(0);
        Short(0); Short(0); Int(0); Int(scale); Int(rate); Int(0);
        var length = Position; Int(0); Int(0); Int(-1); Int(sampleSize);
        Short(0); Short(0); Short(size.Width); Short(size.Height); End(chunk);
        return length;
    }
    private void Int(int value) => _writer.Write(value);
    private void Short(int value) => _writer.Write((short)value);
    private void Four(string value) => _writer.Write(Id(value));
    private long Begin(string code) { Four(code); var offset = Position; Int(0); return offset; }
    private void Patch(long offset, int value)
    {
        var end = Position; _writer.BaseStream.Position = offset; Int(value); _writer.BaseStream.Position = end;
    }
    private void End(long offset) => Patch(offset, checked((int)(Position - offset - 4)));
    private void Packet(string tag, byte[] data, int size)
    {
        var offset = checked((int)(Position - _movi - 4));
        Four(tag); Int(size); _writer.Write(data, 0, size);
        if ((size & 1) != 0) _writer.Write((byte)0);
        _index.Add((Id(tag), offset, size));
    }
    internal void Video(byte[] data, int size) { Packet("00dc", data, size); _frames++; }
    internal void Audio(byte[] data) { Packet("01wb", data, data.Length); _samples += data.Length / _alignment; }
    public void Dispose()
    {
        try
        {
            End(_movi);
            var entries = Begin("idx1");
            foreach (var item in _index)
            {
                _writer.Write(item.Id); Int(0x10); Int(item.Offset); Int(item.Size);
            }
            End(entries); End(_riff); Patch(_totalFrames, _frames); Patch(_videoLength, _frames);
            if (_alignment > 0) Patch(_audioLength, _samples);
        }
        finally { _writer.Dispose(); }
    }
}
