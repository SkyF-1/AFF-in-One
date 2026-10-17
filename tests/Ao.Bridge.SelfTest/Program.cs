using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ao.Aff;
using Ao.Bridge;

// 用假服务器模拟 Arcade-plus 的 AoBridge，验证：
// 协议字段 → BridgeClient → AffFileSession 的整条链路，以及"撤销回推"能把文本改回去。

const string Sample = """
AudioOffset:0
Title:桥接测试
-
timing(0,100.00,4.00);
(1234,2);
arc(0,500,0.50,0.60,s,0.00,0.50,0,none,true);
""";

string folder = Path.Combine(Path.GetTempPath(), "ao-bridge-selftest-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
string affPath = Path.Combine(folder, "2.aff");
byte[] originalBytes = new UTF8Encoding(false).GetBytes(Sample);
File.WriteAllBytes(affPath, originalBytes);

int failures = 0;
void Check(string name, bool ok, string? detail = null)
{
    if (ok)
    {
        Console.WriteLine($"PASS  {name}");
        return;
    }

    failures++;
    Console.WriteLine($"FAIL  {name}{(detail == null ? "" : "  ->  " + detail)}");
}

await using var server = new FakeBridge(folder, affPath);
await server.StartAsync();

await using BridgeClient client = await BridgeClient.ConnectAsync("127.0.0.1", server.Port, CancellationToken.None);

var events = new List<string>();
var changedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
client.EventReceived += (name, data) =>
{
    lock (events) events.Add(name);
    if (name == "chart.changed")
    {
        ChartChanged changed = data.Deserialize<ChartChanged>(Wire.Options)!;
        if (changed.Arcs.Count > 0) changedTcs.TrySetResult(changed.Arcs[0].Ordinal);
    }
};

Pong pong = await client.RequestAsync<Pong>("ping", null, CancellationToken.None);
Check("ping 返回协议版本", pong.Version == Wire.Version, pong.Version);

ProjectInfo info = await client.RequestAsync<ProjectInfo>("project.info", null, CancellationToken.None);
Check("project.info 返回文件夹", info.Folder == folder, info.Folder);
Check("project.info 返回难度", info.Difficulty == 2, info.Difficulty.ToString());
Check("project.info 返回 aff 路径", info.AffPath == affPath, info.AffPath);

var session = new AffFileSession();
var logs = new List<string>();
session.Log += message => { lock (logs) logs.Add(message); };
Check("打开 aff", session.Open(info.AffPath) && session.IsOpen);
Check("可寻址语句 3 条", session.Document!.ByIndex.Count == 3, session.Document.ByIndex.Count.ToString());

SelectionSnapshot selection = await client.RequestAsync<SelectionSnapshot>("selection.get", null, CancellationToken.None);
Check("selection.get 返回 1 个物件", selection.Notes.Count == 1, selection.Notes.Count.ToString());
NoteRef note = selection.Notes[0];
Check("选中物件是第 0 条 arc", note.Kind == "arc" && note.Ordinal == 0, $"{note.Kind} #{note.Ordinal}");
Check("回传初始 X", Math.Abs(note.XStart - 0.50) < 1e-9 && Math.Abs(note.XEnd - 0.60) < 1e-9);

EditResult result = await client.RequestAsync<EditResult>("edit.setArcs", new
{
    Arcs = new[]
    {
        new
        {
            Ordinal = 0, Timing = 0, EndTiming = 500,
            XStart = 0.55, YStart = 0.0, XEnd = 0.65, YEnd = 0.5
        }
    }
}, CancellationToken.None);
Check("edit.setArcs 应用 1 个 arc", result.Applied == 1, result.Applied.ToString());
Check("返回新 X", Math.Abs(result.Arcs[0].XStart - 0.55) < 1e-9 && Math.Abs(result.Arcs[0].XEnd - 0.65) < 1e-9);

bool written = session.ApplyArcValues(
    result.Arcs.Select(a => new ArcX(a.Ordinal, a.Timing, a.EndTiming, a.XStart, a.XEnd)).ToList(),
    out int patched,
    out string? error);
Check("写回成功", written && patched == 1, error);
Check("文件只改了 x",
    File.ReadAllText(affPath) == Sample.Replace("0.50,0.60", "0.55,0.65"),
    File.ReadAllText(affPath));

Task completed = await Task.WhenAny(changedTcs.Task, Task.Delay(3000));
Check("收到 chart.changed 事件", completed == changedTcs.Task);
Check("事件携带 arc 序号", changedTcs.Task.IsCompleted && changedTcs.Task.Result == 0);

// 模拟 A+ 里 Ctrl+Z：桥回推旧值，AO 应把文本改回去。
await server.EmitChartChangedAsync(0, 0.50, 0.60);
await Task.Delay(150);

bool reverted = session.ApplyArcValues(new[] { new ArcX(0, 0, 500, 0.50, 0.60) }, out int patched2, out string? error2);
Check("撤销写回成功", reverted && patched2 == 1, error2);
Check("撤销后字节与原始文件一致", File.ReadAllBytes(affPath).SequenceEqual(originalBytes),
    File.ReadAllText(affPath));

// 外部改写检测
File.WriteAllText(affPath, File.ReadAllText(affPath) + "\n");
bool refused = !session.ApplyArcValues(new[] { new ArcX(0, 0, 500, 0.1, 0.2) }, out _, out string? error3);
Check("外部改写后拒绝写回", refused && session.NeedsResync, error3);

session.Reload("测试重载");
Check("重新同步后恢复可写", !session.NeedsResync && session.IsOpen);

string beforeMismatch = File.ReadAllText(affPath);
bool mismatchRefused = !session.ApplyArcValues(new[] { new ArcX(0, 999, 500, 0.1, 0.2) }, out _, out _);
Check("时间不匹配时拒绝写回（防索引漂移）",
    mismatchRefused && File.ReadAllText(affPath) == beforeMismatch);

Directory.Delete(folder, recursive: true);

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;


internal sealed class FakeBridge : IAsyncDisposable
{
    private readonly string _folder;
    private readonly string _affPath;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private TcpClient? _client;
    private StreamWriter? _writer;
    private readonly object _writeLock = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private int _revision = 1;

    public FakeBridge(string folder, string affPath)
    {
        _folder = folder;
        _affPath = affPath;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public Task StartAsync()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync()
    {
        _client = await _listener.AcceptTcpClientAsync(_cts.Token);
        _client.NoDelay = true;
        NetworkStream stream = _client.GetStream();
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var reader = new StreamReader(stream, new UTF8Encoding(false));

        string? line;
        while ((line = await reader.ReadLineAsync(_cts.Token)) != null)
        {
            if (line.Length == 0) continue;
            Handle(line);
        }
    }

    private void Handle(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        long id = root.GetProperty("Id").GetInt64();
        string method = root.GetProperty("Method").GetString() ?? "";

        switch (method)
        {
            case "ping":
                Respond(id, new { Version = Wire.Version });
                break;

            case "project.info":
                Respond(id, new
                {
                    Folder = _folder,
                    Difficulty = 2,
                    AffPath = _affPath,
                    ChartLoaded = true,
                    Revision = _revision
                });
                break;

            case "selection.get":
                Respond(id, new
                {
                    Revision = _revision,
                    AffPath = _affPath,
                    Difficulty = 2,
                    Notes = new[]
                    {
                        new
                        {
                            Ordinal = 0, Kind = "arc", Timing = 0, EndTiming = 500,
                            Track = -1, XStart = 0.50, XEnd = 0.60, Mapped = true
                        }
                    }
                });
                break;

            case "edit.setArcs":
                JsonElement arcs = root.GetProperty("Params").GetProperty("Arcs");
                Respond(id, new
                {
                    Applied = arcs.GetArrayLength(),
                    Skipped = 0,
                    Arcs = arcs.Clone()
                });
                _ = EmitChartChangedAsync(0, 0.55, 0.65);
                break;

            default:
                Write(new { Id = id, Ok = false, Error = "unknown method" });
                break;
        }
    }

    public Task EmitChartChangedAsync(int index, double xStart, double xEnd)
    {
        Write(new
        {
            Event = "chart.changed",
            Data = new
            {
                Revision = _revision,
                Arcs = new[]
                {
                    new { Ordinal = index, Timing = 0, EndTiming = 500, XStart = xStart, XEnd = xEnd }
                }
            }
        });
        return Task.CompletedTask;
    }

    private void Respond(long id, object result)
    {
        Write(new { Id = id, Ok = true, Result = result });
    }

    private void Write(object envelope)
    {
        if (_writer == null) return;
        string json = JsonSerializer.Serialize(envelope, Wire.Options);
        lock (_writeLock) _writer.WriteLine(json);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _client?.Close();
            _listener.Stop();
            if (_loop != null) await _loop.ConfigureAwait(false);
        }
        catch
        {
        }

        _cts.Dispose();
    }
}
