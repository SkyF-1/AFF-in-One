using NAudio.Wave;
using NVorbis;
using NLayer;

namespace Ao.App.Library;

internal readonly record struct PreviewRange(int Start, int End)
{
    public int Duration => End - Start;
    public static PreviewRange FromChart(int from, int to, int offset, int length)
    {
        if (length <= 0) throw new InvalidDataException(Loc.Get("Audio.CannotDetermineTheAudioDuration"));
        int Clip(int time) => (int)Math.Clamp((long)time + offset, 0, length);
        var range = new PreviewRange(Clip(Math.Min(from, to)), Clip(Math.Max(from, to)));
        if (range.End <= range.Start) throw new InvalidDataException(Loc.Get("Audio.TheSelectionIsOutsideTheAudio"));
        return range;
    }

    public PreviewRange Slide(int delta, int length)
    {
        int shift = Math.Clamp(delta, -Start, length - End);
        return new(Start + shift, End + shift);
    }
}

internal sealed record PreviewSource(string Folder, string ChartId, int Difficulty, PreviewRange Range, int[] BeatGrid, bool Playing);

/// <summary>只在打开试听页时解码。保留按块分配的 PCM，关闭源文件后可任意拖动和无缝循环。</summary>
internal sealed class PreviewAudio
{
    private const int Block = 32768;
    private readonly List<float[]> _samples = [];
    private readonly List<float> _peaks = [];
    public IReadOnlyList<float> Peaks => _peaks;
    public int SampleRate { get; private init; }
    public int Channels { get; private init; }
    public int Frames { get; private set; }
    public int Duration => (int)Math.Ceiling(Frames * 1000.0 / SampleRate);
    public string FileName { get; private init; } = "";
    public float Sample(int i) => _samples[i / Block][i % Block];

    public static PreviewAudio Load(string folder, CancellationToken token)
    {
        var file = new[] { "base.ogg", "base.mp3", "base.wav" }.Select(name => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists) ?? throw new IOException(Loc.Get("Audio.MissingBaseAudio"));
        token.ThrowIfCancellationRequested();
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 256L * 1024 * 1024) throw new IOException(Loc.Get("Audio.TheAudioFileIsTooLarge"));
        switch (Path.GetExtension(file))
        {
            case ".ogg":
                using (var ogg = new VorbisReader(stream, false))
                    return Decode(ogg.SampleRate, ogg.Channels, ogg.ReadSamples);
            case ".mp3":
                using (var mp3 = new MpegFile(stream))
                    return Decode(mp3.SampleRate, mp3.Channels, mp3.ReadSamples);
            default:
                using (var wav = new WaveFileReader(stream))
                {
                    var reader = wav.ToSampleProvider();
                    return Decode(reader.WaveFormat.SampleRate, reader.WaveFormat.Channels, reader.Read);
                }
        }

        PreviewAudio Decode(int rate, int channels, Func<float[], int, int, int> read)
        {
            if (rate is < 8000 or > 192000 || channels is < 1 or > 2)
                throw new InvalidDataException(Loc.Get("Audio.OnlyMonoAndStereoAudioAre"));
            var clip = new PreviewAudio { SampleRate = rate, Channels = channels, FileName = Path.GetFileName(file) };
            while (true)
            {
                var buffer = new float[Block];
                int count = 0;
                while (count < Block)
                {
                    token.ThrowIfCancellationRequested();
                    int n = read(buffer, count, Block - count);
                    if (n == 0) break;
                    count += n;
                }
                if (count == 0) break;
                if (clip._samples.Count >= 3072) throw new InvalidDataException(Loc.Get("Audio.TheAudioIsTooLongEnter"));
                clip._samples.Add(buffer);
                clip.Frames += count / channels;
                const int stride = 256;
                for (int i = 0; i < count; i += stride)
                {
                    float peak = 0;
                    for (int j = i; j < Math.Min(count, i + stride); j++)
                        peak = Math.Max(peak, Math.Abs(buffer[j]));
                    clip._peaks.Add(float.IsFinite(peak) ? Math.Min(peak, 1) : 0);
                }
                if (count < Block) break;
            }
            if (clip.Frames == 0) throw new InvalidDataException(Loc.Get("Audio.TheAudioContainsNoDecodableSamples"));
            return clip;
        }
    }
}

/// <summary>输出线程只读取已解码音频。所有时间按完整采样帧对齐，淡入淡出仅作用于试听。</summary>
internal sealed class PreviewStream(PreviewAudio clip) : ISampleProvider
{
    private readonly object _gate = new();
    private int _start, _end = clip.Frames, _cursor;
    private long _submitted;
    private bool _loop, _fade;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(clip.SampleRate, clip.Channels);
    // WinMM 预先索取若干缓冲区，取点时扣除已提交但尚未播放的采样。
    public int Position(long? playedBytes)
    {
        lock (_gate)
        {
            long queued = playedBytes == null ? 0 : Math.Max(0, _submitted - playedBytes.Value / (2 * clip.Channels));
            long frame = _cursor - queued;
            if (_loop && frame < _start)
                frame = _end - 1 - (_start - 1 - frame) % (_end - _start);
            return (int)(Math.Clamp(frame, _start, _end) * 1000L / clip.SampleRate);
        }
    }
    private int Frame(int ms) => (int)Math.Clamp((ms * (long)clip.SampleRate + 500) / 1000, 0, clip.Frames);

    public void Configure(PreviewRange range, bool loop, bool fade, int? seek = null)
    {
        lock (_gate)
        {
            _start = Frame(range.Start);
            _end = Frame(range.End);
            if (_end <= _start) throw new InvalidDataException(Loc.Get("Audio.InvalidPreviewRange"));
            _loop = loop;
            _fade = fade;
            if (seek != null) _cursor = Frame(seek.Value);
            if (_cursor < _start || _cursor >= _end) _cursor = _start;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            int written = 0, channels = clip.Channels;
            int ramp = _fade ? Math.Min(clip.SampleRate / 2, (_end - _start) / 2) : 0;
            while (written + channels <= count)
            {
                if (_cursor >= _end)
                {
                    if (!_loop) break;
                    _cursor = _start;
                }
                float factor = ramp == 0 ? 1 : Math.Min(1, (float)Math.Min(_cursor - _start, _end - 1 - _cursor) / ramp);
                for (int ch = 0; ch < channels; ch++)
                    buffer[offset + written++] = clip.Sample(_cursor * channels + ch) * factor;
                _cursor++;
            }
            _submitted += written / channels;
            return written;
        }
    }
}
