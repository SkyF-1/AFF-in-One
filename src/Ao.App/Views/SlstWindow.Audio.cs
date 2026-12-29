using Ao.App.Library;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NAudio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using static Ao.App.Views.PreviewWave;

namespace Ao.App.Views;

public partial class SlstWindow
{
    private readonly CancellationTokenSource _closed = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private PreviewSource? _source;
    private bool _autoPlay, _loading, _whole;
    private PreviewStream? _stream;
    private WaveOutEvent? _output;
    private bool Playing => _output?.PlaybackState == PlaybackState.Playing;
    private int CurrentTime()
    {
        if (_stream == null) return Wave.Playhead;
        try { return _stream.Position(_output?.GetPosition()); }
        catch (MmException) { return _stream.Position(null); }
    }

    private void PrepareAudio(bool preview, PreviewSource? source)
    {
        _source = source;
        _autoPlay = source != null || preview && _song.PreviewEnd > _song.PreviewStart;
        if (source != null) SetFields(source.Range);
        AudioStatus.Text = Loc.Get("Audio.LoadingAudio");
        MarkIn.IsEnabled = MarkOut.IsEnabled = Transport.IsEnabled = FitWave.IsEnabled = false;
        Wave.Snap = SnapTime;
        Wave.RangeChanged += range =>
        {
            SetFields(range);
            SetRange(range);
            if (!Playing) SetCursor(range.Start);
        };
        Wave.Seek += ms =>
        {
            StopAudio();
            SetCursor(ms);
        };
        Begin.TextChanged += OnRangeText;
        End.TextChanged += OnRangeText;
        Opened += (_, _) => ChangeAudioPage();
        Closed += (_, _) =>
        {
            _closed.Cancel();
            StopAudio();
            Wave.Audio = null;
            _closed.Dispose();
        };
        _clock.Tick += (_, _) =>
        {
            if (_stream != null) SetCursor(CurrentTime());
            if (!Playing) StopAudio();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!AudioPage.IsVisible || Raw.IsVisible || Wave.Audio == null ||
                e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
            switch (e.Key)
            {
                case Key.I: OnMarkIn(null, e); break;
                case Key.O: OnMarkOut(null, e); break;
                case Key.Space: TogglePlayback(_output != null && _whole); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void ChangeAudioPage()
    {
        if (!AudioPage.IsVisible || Raw.IsVisible)
        {
            StopAudio();
            return;
        }
        if (!IsVisible) return;
        if (!_loading && Wave.Audio == null) _ = LoadAudioAsync();
        else if (Wave.Audio != null) ReflectFields();
    }

    private async Task LoadAudioAsync()
    {
        _loading = true;
        var token = _closed.Token;
        try
        {
            var clip = await Task.Run(() => PreviewAudio.Load(_song.Folder, token), token);
            if (token.IsCancellationRequested) return;
            Wave.Audio = clip;
            MarkIn.IsEnabled = MarkOut.IsEnabled = Transport.IsEnabled = FitWave.IsEnabled = true;
            AudioStatus.Text = $"{clip.FileName}　{Stamp(clip.Duration)}";
            if (_source != null && _source.Range.End > clip.Duration && _source.Range.Start < clip.Duration)
                SetFields(_source.Range with { End = clip.Duration });
            if (Begin.Text == "0" && End.Text == "0")
            {
                // 浏览试听页填入的默认区间不应让单独换图变成修改 SLST。
                bool pristine = _source == null && !Raw.IsVisible && !MetadataChanged;
                SetFields(new(0, Math.Min(15000, clip.Duration)));
                if (pristine) _initialFields = MetadataFields();
            }
            ReflectFields();
            SetCursor(Wave.Range.Start);
            if (AudioPage.IsVisible && !Raw.IsVisible)
            {
                Wave.Focus();
                if (_autoPlay && ValidFields(out _) && _source?.Playing != true) TogglePlayback(false);
                else if (_source?.Playing == true) AudioHint.Text = Loc.Get("Audio.PausePlaybackInAToPreview");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) AudioStatus.Text = Loc.Format("Audio.PreviewUnavailable", ex.Message);
        }
        finally { _autoPlay = false; _loading = false; }
    }

    private int SnapTime(int ms)
    {
        int length = Wave.Audio!.Duration;
        ms = Math.Clamp(ms, 0, length);
        if (Snap.IsChecked != true || ms == 0 || ms == length) return ms;
        if (_source?.BeatGrid is { Length: > 0 } ticks)
        {
            int i = Array.BinarySearch(ticks, ms);
            if (i >= 0) return ms;
            i = ~i;
            if (i == ticks.Length || i == 0) return ms;
            return ms - ticks[i - 1] <= ticks[i] - ms ? ticks[i - 1] : ticks[i];
        }
        if (Song.ValidBpm(BaseBpm.Text) is not { } bpm) return ms;
        double beat = 60000d / bpm;
        return Math.Clamp((int)Math.Round(Math.Round(ms / beat) * beat), 0, length);
    }

    private void SetFields(PreviewRange range)
    {
        Begin.Text = range.Start.ToString();
        End.Text = range.End.ToString();
    }

    private bool ValidFields(out PreviewRange range)
    {
        range = default;
        if (Wave.Audio == null || !int.TryParse(Begin.Text, out int start) || !int.TryParse(End.Text, out int end) ||
            start < 0 || end <= start || end > Wave.Audio.Duration) return false;
        range = new(start, end);
        return true;
    }

    private void OnRangeText(object? sender, TextChangedEventArgs e)
    {
        if (Wave.Audio != null && !_closed.IsCancellationRequested) ReflectFields();
    }

    private void ReflectFields()
    {
        bool valid = ValidFields(out var range);
        Play.IsEnabled = valid;
        if (valid)
        {
            if (range != Wave.Range || string.IsNullOrEmpty(RangeLabel.Text)) SetRange(range);
        }
        else
        {
            StopAudio();
            RangeLabel.Text = "";
            AudioHint.Text = Loc.Get("Audio.SetBothTimesWithinTheAudio");
            if (Wave.Range.Duration == 0) Wave.Range = new(0, Wave.Audio!.Duration);
        }
    }

    private void SetRange(PreviewRange range)
    {
        Wave.Range = range;
        RangeLabel.Text = Loc.Format("Audio.PreviewRange", Stamp(range.Start), Stamp(range.End), range.Duration / 1000d);
        AudioHint.Text = _source?.BeatGrid.Length > 0 ? Loc.Get("Audio.SnappingToOverviewBeatlines") : Loc.Get("Audio.BeatSnapHint");
        Snap.IsEnabled = _source?.BeatGrid.Length > 0 || Song.ValidBpm(BaseBpm.Text) != null;
        if (!_whole) _stream?.Configure(range, Loops.IsChecked == true, Fade.IsChecked == true);
    }

    private void ValidateAudio()
    {
        if (Wave.Audio == null) return;
        int start = Slst.Number(_data["audioPreview"], Loc.Get("Slst.PreviewStart")), end = Slst.Number(_data["audioPreviewEnd"], Loc.Get("Slst.PreviewEnd"));
        if (start < 0 || start >= end || end > Wave.Audio.Duration)
            throw new InvalidDataException(Loc.Format("Audio.CheckThePreviewRangeAudioDuration", Wave.Audio.Duration));
    }

    private void SetCursor(int ms)
    {
        Wave.Playhead = ms;
        PlayTime.Text = Stamp(ms);
    }

    private void OnFitWave(object? sender, RoutedEventArgs e) => Wave.ResetZoom();
    private void OnMarkIn(object? sender, RoutedEventArgs e) => Mark(true);
    private void OnMarkOut(object? sender, RoutedEventArgs e) => Mark(false);

    private void Mark(bool start)
    {
        int pos = SnapTime(CurrentTime());
        var range = Wave.Range;
        if (start && pos < Wave.Audio!.Duration)
            range = new(pos, pos < range.End ? range.End : Wave.Audio.Duration);
        else if (!start && pos > range.Start) range = range with { End = pos };
        else { AudioHint.Text = Loc.Get("Audio.StartMustBeBeforeEnd"); return; }
        SetFields(range);
        SetRange(range);
    }

    private void OnPlaybackChanged(object? sender, RoutedEventArgs e)
    {
        if (!_whole && ValidFields(out var range)) SetRange(range);
    }

    private void OnPlay(object? sender, RoutedEventArgs e) => TogglePlayback(false);
    private void OnFull(object? sender, RoutedEventArgs e) => TogglePlayback(true);
    private void OnStop(object? sender, RoutedEventArgs e) { StopAudio(); SetCursor(Wave.Range.Start); }

    private void TogglePlayback(bool full)
    {
        if (Wave.Audio is not { } audio || !full && !ValidFields(out _)) return;
        try
        {
            if (_output != null && full == _whole && _output.PlaybackState != PlaybackState.Stopped)
            {
                if (Playing)
                {
                    _output.Pause();
                    _clock.Stop();
                    SetCursor(CurrentTime());
                    (full ? Full : Play).Content = Loc.Get("Audio.Resume");
                }
                else
                {
                    _output.Play();
                    _clock.Start();
                    (full ? Full : Play).Content = Loc.Get("Audio.Pause");
                }
                return;
            }
            int resume = CurrentTime();
            StopAudio();
            _whole = full;
            _stream = new PreviewStream(audio);
            _stream.Configure(full ? new(0, audio.Duration) : Wave.Range, !full && Loops.IsChecked == true,
                !full && Fade.IsChecked == true, full ? resume : Wave.Range.Start);
            _output = new WaveOutEvent { DesiredLatency = 80, NumberOfBuffers = 3 };
            _output.PlaybackStopped += (sender, args) =>
            {
                if (args.Exception is { } error) Dispatcher.UIThread.Post(() =>
                {
                    if (sender == _output) { StopAudio(); AudioHint.Text = error.Message; }
                });
            };
            _output.Init(new SampleToWaveProvider16(_stream));
            _output.Play();
            (full ? Full : Play).Content = Loc.Get("Audio.Pause");
            _clock.Start();
        }
        catch (Exception ex)
        {
            StopAudio();
            AudioHint.Text = Loc.Format("Audio.PlaybackFailed", ex.Message);
        }
    }

    private void StopAudio()
    {
        _clock.Stop();
        var output = _output;
        _output = null;
        _stream = null;
        Play.Content = Loc.Get("Slst.PlayRange");
        Full.Content = Loc.Get("Slst.PlayFromCursor");
        output?.Dispose();
    }
}
