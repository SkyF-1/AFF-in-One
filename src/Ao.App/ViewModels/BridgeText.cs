using Ao.Bridge;
using Ao.Core;
using Ao.Core.Session;

namespace Ao.App.ViewModels;

/// <summary>桥接结果在展示时才转为文案。原始诊断可用于排障，不参与分类。</summary>
internal static class BridgeText
{
    internal static string Describe(Exception error) => error switch
    {
        UnknownEditResultException { Code: BridgeErrorCode.ResultUnconfirmed } => Loc.Get("Bridge.UnconfirmedOpen"),
        UnknownEditResultException pending => Loc.Format("Bridge.UnconfirmedResult", Describe(pending.Failure)),
        BridgeTransportException { TimedOut: true } => Loc.Get("Bridge.BridgeRequestTimedOut"),
        BridgeException bridge => Describe(bridge.Failure),
        _ => error.Message
    };

    internal static string Describe(BridgeFailure failure)
    {
        string detail = failure.ErrorArgs?.FirstOrDefault() is { Length: > 0 } value ? Loc.Format("Bridge.Detail", value) : "";
        return failure.ErrorCode switch
        {
            BridgeErrorCode.ProtocolMismatch => Loc.Format("Bridge.ProtocolMismatch", Wire.Version),
            BridgeErrorCode.UnknownMethod => Loc.Format("Bridge.UnknownMethod", detail),
            BridgeErrorCode.InvalidRequest => Loc.Get("Bridge.InvalidRequest"),
            BridgeErrorCode.TransportFailure => Loc.Get("Bridge.TransportFailure"),
            BridgeErrorCode.InvalidResponse => Loc.Get("Bridge.InvalidResponse"),
            BridgeErrorCode.NotConnected => Loc.Get("Bridge.NotConnected"),
            BridgeErrorCode.EditorNotReady => Loc.Get("Bridge.EditorNotReady"),
            BridgeErrorCode.Synchronizing => Loc.Get("Bridge.Synchronizing"),
            BridgeErrorCode.ChartLoading => Loc.Get("Bridge.ChartLoading"),
            BridgeErrorCode.ChartNotLoaded => Loc.Get("Bridge.ChartNotLoaded"),
            BridgeErrorCode.ChartChanged => Loc.Get("Bridge.ChartChanged"),
            BridgeErrorCode.StaleRevision => Loc.Get("Bridge.StaleRevision"),
            BridgeErrorCode.SelectionChanged => Loc.Get("Bridge.SelectionChanged"),
            BridgeErrorCode.RollbackFailed => Loc.Get("Bridge.RollbackFailed"),
            BridgeErrorCode.HistoryChanged => Loc.Get("Bridge.HistoryChanged"),
            BridgeErrorCode.TransactionConflict => Loc.Get("Bridge.TransactionConflict"),
            BridgeErrorCode.RequestExpired => Loc.Get("Bridge.RequestExpired"),
            BridgeErrorCode.OperationBusy => Loc.Get("Bridge.OperationBusy"),
            BridgeErrorCode.BridgeBusy => Loc.Get("Bridge.BridgeBusy"),
            BridgeErrorCode.ResultUnconfirmed => Loc.Get("Bridge.ResultUnconfirmed"),
            BridgeErrorCode.EditFailed => Loc.Get("Bridge.EditFailed"),
            BridgeErrorCode.FingeringFailed => Loc.Get("Bridge.FingeringFailed"),
            BridgeErrorCode.FingeringBusy => Loc.Get("Bridge.FingeringBusy"),
            BridgeErrorCode.ChartOpenFailed => Loc.Get("Bridge.ChartOpenFailed"),
            BridgeErrorCode.ChartFolderMissing => Loc.Format("Bridge.ChartFolderMissing", detail),
            BridgeErrorCode.ChartFileMissing => Loc.Format("Bridge.ChartFileMissing", detail),
            BridgeErrorCode.InvalidDifficulty => Loc.Format("Bridge.InvalidDifficulty", detail),
            BridgeErrorCode.ChartOpenUnsupported => Loc.Get("Bridge.ChartOpenUnsupported"),
            BridgeErrorCode.ChartParseFailed => Loc.Get("Bridge.ChartParseFailed"),
            BridgeErrorCode.AudioMissing => Loc.Format("Bridge.AudioMissing", detail),
            BridgeErrorCode.InvalidProject => Loc.Get("Bridge.InvalidProject"),
            BridgeErrorCode.SaveTargetUnknown => Loc.Get("Bridge.SaveTargetUnknown"),
            BridgeErrorCode.UnsavedChanges => Loc.Get("Bridge.UnsavedChanges"),
            BridgeErrorCode.ChartCloseFailed => Loc.Get("Bridge.ChartCloseFailed"),
            BridgeErrorCode.ObjectNotFound => Loc.Format("Bridge.ObjectNotFound", detail),
            BridgeErrorCode.InvalidArcDuration => Loc.Get("Bridge.InvalidArcDuration"),
            BridgeErrorCode.InvalidHoldDuration => Loc.Get("Bridge.InvalidHoldDuration"),
            BridgeErrorCode.ArcTapOutOfRange => Loc.Get("Bridge.ArcTapOutOfRange"),
            BridgeErrorCode.InvalidArcParent => Loc.Get("Bridge.InvalidArcParent"),
            BridgeErrorCode.InvalidSelection => Loc.Get("Bridge.InvalidSelection"),
            BridgeErrorCode.InvalidTimeRange => Loc.Get("Bridge.InvalidTimeRange"),
            BridgeErrorCode.InvalidTimingGroup => Loc.Format("Bridge.InvalidTimingGroup", detail),
            BridgeErrorCode.PointerCancelled => Loc.Get("Bridge.PointerCancelled"),
            BridgeErrorCode.ClipboardUnavailable => Loc.Get("Bridge.ClipboardUnavailable"),
            BridgeErrorCode.ShortcutBusy => Loc.Get("Bridge.ShortcutBusy"),
            BridgeErrorCode.ShortcutUnavailable => Loc.Get("Bridge.ShortcutUnavailable"),
            BridgeErrorCode.ShortcutChanged => Loc.Get("Bridge.ShortcutChanged"),
            BridgeErrorCode.SkinChanged => Loc.Get("Bridge.SkinChanged"),
            BridgeErrorCode.SkinAssetMissing => Loc.Get("Bridge.SkinAssetMissing"),
            _ => Loc.Get("Bridge.UnknownError")
        };
    }

    internal static string Describe(SessionNotice notice)
    {
        string reason = notice.Error == null ? "" : Describe(notice.Error);
        return notice.Kind switch
        {
            SessionEvent.Connected => Loc.Format("Session.Connected", notice.Value, notice.Number, Wire.Version),
            SessionEvent.RefreshRequired => Loc.Get("Session.RefreshRequired"),
            SessionEvent.Synchronized => Loc.Get("Session.Synchronized"),
            SessionEvent.ProjectChanged => Loc.Format("Session.ProjectChanged", notice.Value ?? Loc.Get("Session.NoneOpen"), ProjectState.DescribeDifficulty(notice.Number)),
            SessionEvent.ChartOpenFailed => Loc.Format("Session.ChartOpenFailed", notice.Value, notice.Number, reason),
            SessionEvent.EventSyncFailed => Loc.Format("Session.EventSyncFailed", reason),
            SessionEvent.Synchronizing => Loc.Format("Session.Synchronizing", reason),
            SessionEvent.ReceiptUnavailable => Loc.Format("Session.ReceiptUnavailable", reason),
            SessionEvent.CommitConfirmed => Loc.Get("Session.CommitConfirmed"),
            SessionEvent.AwaitingSelection => Loc.Get("Session.AwaitingSelection"),
            SessionEvent.PreviousChartUnavailable => Loc.Get("Session.PreviousChartUnavailable"),
            SessionEvent.PreviousCommitted => Loc.Get("Session.PreviousCommitted"),
            SessionEvent.PreviousRejected => Loc.Format("Session.PreviousRejected", reason),
            SessionEvent.PreviousUnknown => Loc.Get("Session.PreviousUnknown"),
            SessionEvent.ConnectionLost => Loc.Get("Session.ConnectionLost"),
            SessionEvent.ReconnectFailed => Loc.Format("Session.ReconnectFailed", reason),
            _ => throw new ArgumentOutOfRangeException(nameof(notice))
        };
    }
}
