using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ao.Bridge;
using Ao.Bridge.V6;

/// <summary>菜单交互测试使用的本机桥接替身，不连接用户的 A+。</summary>
internal sealed class SelectionFilterBridge : IDisposable
{
    public string Chart { get; init; } = @"C:\Charts\Aurora\2.aff";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private string _chartId = "filter-ui";
    private long _revision = 1;

    public System.Collections.Concurrent.ConcurrentQueue<long> PreviewVersions { get; } = new();
    public TaskCompletionSource? PausePreviewReply { get; set; }
    public bool RejectPreview { get; set; }
    public void AdvanceRevision()
    {
        lock (_gate) _revision++;
    }

    public Task FailPreviewAsync() => SendAsync(new
    {
        Event = "fingering.failed", Data = new { ChartId = _chartId, ErrorCode = "SkinAssetMissing", ErrorArgs = Array.Empty<string>() }
    });

    public void Reload()
    {
        lock (_gate) _chartId = Guid.NewGuid().ToString("N");
    }
    private readonly List<AffObjectDto> _notes = new()
    {
        Note(1, "arc", 100, 1000), Note(2, "tap", 100),
        Note(3, "tap", 500), Note(4, "hold", 500, 1100),
        Note(5, "arctap", 100, parent: 1), Note(6, "arctap", 1000, parent: 1),
        Note(7, "arctap", 750, parent: 8), Note(8, "arc", 500, 1100)
    };
    private List<long> _selected = new() { 1, 2 };
    private TcpClient? _client;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    public string? UiLanguage { get; private set; }
    public List<ShortcutBindingDto> ShortcutBindings { get; private set; } = new();
    public System.Collections.Concurrent.ConcurrentQueue<string> NativeEvents { get; } = new();
    public List<ShortcutBindingDto> NativeBindings { get; } = new()
    {
        new() { Action = "Play When Holding", Key = "Space" },
        new() { Action = "Preview When Holding", Key = "Space", Shift = true },
        new() { Action = "Play Or Pause", Key = "F8" },
        new() { Action = "Conflicts With Split", Key = "C" },
        new() { Action = "Save", Key = "S", Ctrl = true },
        new() { Action = "Mirror", Key = "M", Ctrl = true },
    };
    private readonly Task _loop;

    public SelectionFilterBridge()
    {
        _listener.Start();
        _loop = Task.Run(RunAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public bool HoldEdits { get; init; }
    public bool RejectEdits { get; set; }
    public TaskCompletionSource<long>? PausePaste { get; set; }
    public Task FinishPasteAsync(int count) =>
        SendAsync(new { Id = PausePaste!.Task.GetAwaiter().GetResult(), Ok = true, Result = new { Count = count, Timing = 500 } });
    public TaskCompletionSource EditReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Disconnected => _loop.IsCompleted;

    public void SelectManually(params long[] ids)
    {
        lock (_gate) _selected = ids.ToList();
    }

    public void AddSelectionOperationNotes()
    {
        lock (_gate) _notes.AddRange(new[]
        {
            Note(9, "tap", -100), Note(10, "tap", 1200), Note(11, "hold", 50, 100),
            Note(12, "hold", 490, 510), Note(13, "arc", -300, 100), Note(14, "arctap", -100, parent: 13),
            Note(15, "arc", 1000, 1300), Note(16, "arctap", 1200, parent: 15)
        });
    }

    public Task InvokeShortcutAsync(string action)
        => SendAsync(new { Event = "shortcut.invoked", Data = new { Action = action, ChartId = _chartId } });

    private async Task SendAsync(object message)
    {
        await _writeGate.WaitAsync();
        try { await _writer!.WriteLineAsync(JsonSerializer.Serialize(message, Wire.Options)); }
        finally { _writeGate.Release(); }
    }

    private static AffObjectDto Note(long id, string kind, int timing, int? end = null, long? parent = null)
        => new() { Id = id, Kind = kind, Timing = timing, EndTiming = end, ParentId = parent,
            Data = JsonSerializer.SerializeToElement(new { Track = 2, XStart = 0.25, XEnd = 0.75 }) };

    private async Task RunAsync()
    {
        try
        {
            _client = await _listener.AcceptTcpClientAsync(_stop.Token);
            using var reader = new StreamReader(_client.GetStream(), Encoding.UTF8);
            using var writer = new StreamWriter(_client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            _writer = writer;
            while (!_stop.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(_stop.Token); }
                // 客户端先执行 DisconnectAsync 时，Windows 也可能用 RST 表示流结束。
                catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
                {
                    break;
                }
                if (line == null) break;
                using var document = JsonDocument.Parse(line);
                var request = document.RootElement;
                string method = request.GetProperty("Method").GetString()!;
                if (RejectPreview && method == "fingering.preview")
                {
                    await SendAsync(new { Id = request.GetProperty("Id").GetInt64(), Ok = false, ErrorCode = "FingeringFailed", ErrorArgs = Array.Empty<string>() });
                    continue;
                }
                if (method == "clipboard.paste" && PausePaste is { } pending)
                {
                    pending.TrySetResult(request.GetProperty("Id").GetInt64());
                    continue;
                }
                if (HoldEdits && method == "edit.transaction")
                {
                    EditReceived.TrySetResult();
                    continue;
                }
                if (RejectEdits && method == "edit.transaction")
                {
                    await SendAsync(new { Id = request.GetProperty("Id").GetInt64(), Ok = false, ErrorCode = "StaleRevision", ErrorArgs = Array.Empty<string>(), TransactionState = "rejected" });
                    continue;
                }
                object result;
                lock (_gate)
                {
                    switch (method)
                    {
                        case "ping": result = new { Version = Wire.Version, Tick = 1L, Ready = true }; break;
                        case "edit.transaction":
                            result = new EditTransactionResult { ChartId = _chartId, Revision = _revision,
                                SelectionIds = _selected.ToList(), Upserted = _notes.Where(n => n.Id == 1).ToList() };
                            break;
                        case "shortcuts.native":
                        case "chart.info":
                            result = new AffChartInfo { ChartId = _chartId, Revision = _revision, ChartLoaded = true, SessionIsolation = true,
                                FingeringPreview = true, TransactionReceipts = true, BatchChildren = true,
                                NativeShortcuts = NativeBindings, AffPath = Chart, Difficulty = 2, AudioOffset = 125, ChartLength = 12125 };
                            break;
                        case "shortcuts.forward":
                            var packet = request.GetProperty("Params");
                            var kind = packet.GetProperty("Kind").GetString();
                            if (packet.GetProperty("ChartId").GetString() != _chartId) throw new InvalidOperationException("旧谱面快捷键");
                            if (kind != "keep")
                                NativeEvents.Enqueue(kind + "/" + (packet.TryGetProperty("Action", out var actionName) ? actionName.GetString() : ""));
                            result = new { };
                            break;
                        case "navigation.state":
                            result = new NavigationState { ChartId = _chartId, Revision = _revision, ChartLoaded = true,
                                NoteVelocity = 150, Length = 12000, Timing = 100, VisibleFrom = 0, VisibleTo = 520 };
                            break;
                        case "fingering.preview":
                            var preview = request.GetProperty("Params");
                            bool enabled = preview.GetProperty("Enabled").GetBoolean();
                            long version = enabled ? preview.GetProperty("BaseRevision").GetInt64() : 0;
                            int count = enabled ? preview.GetProperty("Notes").GetArrayLength() : 0;
                            if (preview.GetProperty("ChartId").GetString() != _chartId ||
                                enabled && (version != _revision || count == 0))
                                throw new InvalidOperationException("手序预览使用了错误的谱面、版本或物件。");
                            PreviewVersions.Enqueue(version);
                            result = new { Enabled = enabled, Count = count };
                            break;
                        case "navigation.snapshot":
                            result = new NavigationSnapshot
                            {
                                ChartId = _chartId, Revision = _revision, Length = 12000, LayoutVersion = 4,
                                Timings = new() { new NavigationTiming { Timing = 0, Bpm = 180 } },
                                Notes = _notes.Where(n => n.Kind != "arctap").Select(n => new NavigationNote
                                {
                                    Id = n.Id, Kind = n.Kind, Timing = n.Timing!.Value, EndTiming = n.EndTiming ?? n.Timing.Value,
                                    Track = 2, XStart = n.Id == 1 ? 0.25 : 1, XEnd = n.Id == 1 ? 0.75 : 0,
                                    Color = n.Id == 1 ? 0 : 1, CurveType = "siso"
                                }).ToList()
                            };
                            break;
                        case "selection.get":
                            result = new SelectionSnapshot { ChartId = _chartId, Revision = _revision, ChartLoaded = true, AffPath = Chart, Difficulty = 2,
                                Ids = _selected.ToList(), Objects = _notes.Where(n => _selected.Contains(n.Id)).ToList() };
                            break;
                        case "objects.query":
                            var kinds = request.GetProperty("Params").GetProperty("Kinds")
                                .EnumerateArray().Select(k => k.GetString()).ToHashSet();
                            result = new QueryObjectsResult { ChartId = _chartId, Revision = _revision,
                                Objects = _notes.Where(n => kinds.Contains(n.Kind)).ToList() };
                            break;
                        case "selection.set":
                            _selected = request.GetProperty("Params").GetProperty("Ids")
                                .EnumerateArray().Select(n => n.GetInt64()).ToList();
                            result = new SelectionSetResult { ChartId = _chartId, Revision = _revision, SelectionIds = _selected.ToList() };
                            break;
                        case "shortcuts.configure":
                            var config = request.GetProperty("Params").Deserialize<ConfigureShortcutsRequest>(Wire.Options)!;
                            ShortcutBindings = config.Bindings;
                            UiLanguage = config.UiLanguage;
                            result = new { };
                            break;
                        case "pointer.tool":
                            result = new { };
                            break;
                        default:
                            result = new { };
                            break;
                    }
                }
                if (method == "fingering.preview" && PausePreviewReply is { } barrier)
                    await barrier.Task.WaitAsync(_stop.Token);
                await SendAsync(new { Id = request.GetProperty("Id").GetInt64(), Ok = true, Result = result });
                if (method is "pointer.tool" or "pointer.endpoint")
                    await SendAsync(new { Event = "pointer.tool", Data = new {
                        ChartId = _chartId,
                        EditingEndpoints = method == "pointer.endpoint",
                        Splitting = method == "pointer.tool" && request.GetProperty("Params").GetProperty("Splitting").GetBoolean() } });
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) when (_stop.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _client?.Dispose();
        _listener.Stop();
        _loop.GetAwaiter().GetResult();
        _writeGate.Dispose();
        _stop.Dispose();
    }
}
