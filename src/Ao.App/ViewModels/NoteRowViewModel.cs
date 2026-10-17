using Ao.Bridge;

namespace Ao.App.ViewModels;

/// <summary>选择列表中的一行。只做显示格式化，不包含业务逻辑。</summary>
public sealed class NoteRowViewModel
{
    /// <summary>由 A+ 返回的物件构造一行。</summary>
    /// <param name="note">物件。</param>
    public NoteRowViewModel(NoteRef note)
    {
        IsArc = note.Kind == "arc";

        Ordinal = note.Ordinal >= 0 ? note.Ordinal.ToString() : "—";
        Kind = note.Kind switch
        {
            "arc" => "Arc",
            "hold" => "Hold",
            "tap" => "Tap",
            "arctap" => "ArcTap",
            _ => note.Kind
        };
        Timing = note.Timing.ToString();
        EndTiming = note.Kind is "arc" or "hold" ? note.EndTiming.ToString() : "-";
        Track = note.Kind is "tap" or "hold" ? note.Track.ToString() : "-";
        XStart = IsArc ? note.XStart.ToString("0.####") : "-";
        XEnd = IsArc ? note.XEnd.ToString("0.####") : "-";
        Transformable = IsArc ? "可变换" : "—";
    }

    /// <summary>arc 在 A+ 列表中的下标。</summary>
    public string Ordinal { get; }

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
    public string Transformable { get; }

    /// <summary>是否是 arc。</summary>
    public bool IsArc { get; }
}
