using System.Globalization;
using Ao.Core.Editing;

namespace Ao.App.ViewModels;

internal static class EditMessages
{
    // 快捷键在没有选择 Arc 时不打扰用户。不要把错误描述用于分类。
    internal static bool ShouldLogStep(EditOutcome outcome) =>
        !outcome.Success && outcome.ErrorCode != EditErrorCode.NoArcSelected;

    internal static string Describe(Exception exception) => exception is EditValidationException validation
        ? Describe(validation.Error) : BridgeText.Describe(exception);

    internal static string Describe(EditError error)
    {
        string template = error.Code switch
        {
            EditErrorCode.Busy => Loc.Get("EditError.Busy"),
            EditErrorCode.NoTransformValues => Loc.Get("EditError.NoTransformValues"),
            EditErrorCode.NoArcSelected => Loc.Get("EditError.NoArcSelected"),
            EditErrorCode.InvalidScaleFactor => Loc.Get("EditError.InvalidScaleFactor"),
            EditErrorCode.InvalidScaleCenter => Loc.Get("EditError.InvalidScaleCenter"),
            EditErrorCode.InvalidTimeRange => Loc.Get("EditError.InvalidTimeRange"),
            EditErrorCode.TimeOverflow => Loc.Get("EditError.TimeOverflow"),
            EditErrorCode.NoSplittableArcs => Loc.Get("EditError.NoSplittableArcs"),
            EditErrorCode.InvalidInterval => Loc.Get("EditError.InvalidInterval"),
            EditErrorCode.InvalidParts => Loc.Get("EditError.InvalidParts"),
            EditErrorCode.NonPositiveDuration => Loc.Get("EditError.NonPositiveDuration"),
            EditErrorCode.ArcTooShort => Loc.Get("EditError.ArcTooShort"),
            EditErrorCode.NoSplitPoint => Loc.Get("EditError.NoSplitPoint"),
            EditErrorCode.MissingArcTapTime => Loc.Get("EditError.MissingArcTapTime"),
            EditErrorCode.ArcTapOutsideParent => Loc.Get("EditError.ArcTapOutsideParent"),
            EditErrorCode.InvalidChildSnapshot => Loc.Get("EditError.InvalidChildSnapshot"),
            EditErrorCode.IncompleteChildPage => Loc.Get("EditError.IncompleteChildPage"),
            EditErrorCode.PointerSnapshotExpired => Loc.Get("EditError.PointerSnapshotExpired"),
            EditErrorCode.NoCrossingNotes => Loc.Get("EditError.NoCrossingNotes"),
            EditErrorCode.NoDockableArcs => Loc.Get("EditError.NoDockableArcs"),
            EditErrorCode.MissingReference => Loc.Get("EditError.MissingReference"),
            EditErrorCode.MissingSecondReference => Loc.Get("EditError.MissingSecondReference"),
            EditErrorCode.ReferenceChartChanged => Loc.Get("EditError.ReferenceChartChanged"),
            EditErrorCode.NoEndpoint => Loc.Get("EditError.NoEndpoint"),
            EditErrorCode.EmptyReference => Loc.Get("EditError.EmptyReference"),
            EditErrorCode.OverlappingReferences => Loc.Get("EditError.OverlappingReferences"),
            EditErrorCode.DiscontinuousReferences => Loc.Get("EditError.DiscontinuousReferences"),
            EditErrorCode.MissingReferenceObjects => Loc.Get("EditError.MissingReferenceObjects"),
            _ => Loc.Get("EditError.UnknownEditingError")
        };
        return string.Format(CultureInfo.CurrentCulture, template, error.Arguments);
    }
}
