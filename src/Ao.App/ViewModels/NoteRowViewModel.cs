using Ao.Bridge.V6;

namespace Ao.App.ViewModels;

/// <summary>选择列表中的一行。只做显示格式化，不包含业务逻辑。</summary>
public sealed class NoteRowViewModel : ObservableObject
{
    private readonly AffObjectDto _note;
    /// <summary>由 A+ 返回的物件构造一行。</summary>
    /// <param name="note">物件。</param>
    public NoteRowViewModel(AffObjectDto note)
    {
        _note = note;
        IsArc = note.Kind == "arc";

        ObjectId = note.Id.ToString();
        Kind = note.Kind switch
        {
            "arc" => "Arc",
            "hold" => "Hold",
            "tap" => "Tap",
            "arctap" => "ArcTap",
            _ => note.Kind
        };
        Timing = note.Timing?.ToString() ?? "-";
        EndTiming = note.Kind is "arc" or "hold" ? note.EndTiming?.ToString() ?? "-" : "-";
        Track = note.Kind is "tap" or "hold" ? note.GetInt("Track").ToString() : "-";
        XStart = IsArc ? note.GetDouble("XStart").ToString("0.####") : "-";
        XEnd = IsArc ? note.GetDouble("XEnd").ToString("0.####") : "-";
    }

    internal long Id => _note.Id;

    internal bool Matches(AffObjectDto note) => Id == note.Id && _note.Kind == note.Kind &&
        _note.Timing == note.Timing && _note.EndTiming == note.EndTiming &&
        _note.GetInt("Track") == note.GetInt("Track") &&
        _note.GetDouble("XStart") == note.GetDouble("XStart") && _note.GetDouble("XEnd") == note.GetDouble("XEnd");

    /// <summary>窄面板中也能查看完整行信息。</summary>
    public string Detail => $"#{ObjectId}   {Kind}   {Timing} – {EndTiming} ms\n" +
        (IsArc ? $"X  {XStart} → {XEnd}    {Transformable}" : Loc.Format("Overview.Lane", Track));

    /// <summary>物件在 A+ 会话中的稳定 ID。</summary>
    public string ObjectId { get; }

    /// <summary>物件类型显示名。</summary>
    public string Kind { get; }

    /// <summary>起始时间。</summary>
    public string Timing { get; }

    /// <summary>结束时间；非长条为破折号。</summary>
    public string EndTiming { get; }

    /// <summary>轨道；非 tap/hold 为破折号。</summary>
    public string Track { get; }

    /// <summary>起点横坐标；仅 arc 有值。</summary>
    public string XStart { get; }

    /// <summary>终点横坐标；仅 arc 有值。</summary>
    public string XEnd { get; }

    /// <summary>是否可参与变换。</summary>
    public string Transformable => IsArc ? Loc.Get("Selection.Editable") : "—";

    /// <summary>是否是 arc。</summary>
    public bool IsArc { get; }
}
