namespace Ao.Bridge
{
    /// <summary>AO 和补丁共享的协议错误码。线上传输名称，不能根据诊断文本推断错误码。</summary>
    public enum BridgeErrorCode
    {
        /// <summary>桥接未能分类的异常。</summary>
        Unknown,
        /// <summary>协议版本不一致，参数为期望版本和可选的实际版本。</summary>
        ProtocolMismatch,
        /// <summary>请求参数缺失或不合法。</summary>
        InvalidRequest,
        /// <summary>不支持的请求方法，参数为方法名。</summary>
        UnknownMethod,
        /// <summary>传输中断或超时。</summary>
        TransportFailure,
        /// <summary>响应格式或字段无效。</summary>
        InvalidResponse,
        /// <summary>AO 未连接桥接服务。</summary>
        NotConnected,
        /// <summary>A+ 编辑器尚未准备好接收操作。</summary>
        EditorNotReady,
        /// <summary>AO 正在同步谱面。</summary>
        Synchronizing,
        /// <summary>A+ 正在加载谱面。</summary>
        ChartLoading,
        /// <summary>A+ 没有加载谱面。</summary>
        ChartNotLoaded,
        /// <summary>谱面身份已变化。</summary>
        ChartChanged,
        /// <summary>同一谱面的修改版本已变化。</summary>
        StaleRevision,
        /// <summary>选择集合已变化。</summary>
        SelectionChanged,
        /// <summary>回滚不完整，操作结果无法确认。</summary>
        RollbackFailed,
        /// <summary>宿主命令异常，撤销历史可能已变更。</summary>
        HistoryChanged,
        /// <summary>相同事务编号已用于不同请求。</summary>
        TransactionConflict,
        /// <summary>请求在开始执行前已过期。</summary>
        RequestExpired,
        /// <summary>有未完成的宿主操作。</summary>
        OperationBusy,
        /// <summary>主线程请求队列已满。</summary>
        BridgeBusy,
        /// <summary>无法核对操作是否已生效。</summary>
        ResultUnconfirmed,
        /// <summary>编辑被拒绝或已完整回滚。</summary>
        EditFailed,
        /// <summary>手序预览处理失败。</summary>
        FingeringFailed,
        /// <summary>另一个 AO 连接正在预览手序。</summary>
        FingeringBusy,
        /// <summary>载入目标谱面失败。</summary>
        ChartOpenFailed,
        /// <summary>谱面目录不存在，参数为目录路径。</summary>
        ChartFolderMissing,
        /// <summary>谱面文件不存在，参数为文件路径。</summary>
        ChartFileMissing,
        /// <summary>难度编号不合法，参数为难度编号。</summary>
        InvalidDifficulty,
        /// <summary>宿主无法从外部打开谱面。</summary>
        ChartOpenUnsupported,
        /// <summary>谱面语法或解析错误。</summary>
        ChartParseFailed,
        /// <summary>找不到可用的谱面音频。</summary>
        AudioMissing,
        /// <summary>项目元数据无效。</summary>
        InvalidProject,
        /// <summary>无法确认现有谱面的保存位置。</summary>
        SaveTargetUnknown,
        /// <summary>当前谱面或偏移与磁盘内容不一致。</summary>
        UnsavedChanges,
        /// <summary>无法安全关闭当前谱面。</summary>
        ChartCloseFailed,
        /// <summary>物件不存在或已删除，可选参数为物件编号。</summary>
        ObjectNotFound,
        /// <summary>实弧结束时间早于开始时间。</summary>
        InvalidArcDuration,
        /// <summary>长条结束时间未晚于开始时间。</summary>
        InvalidHoldDuration,
        /// <summary>天键时间不在所属音弧时间范围内。</summary>
        ArcTapOutOfRange,
        /// <summary>天键的父弧缺失或失效。</summary>
        InvalidArcParent,
        /// <summary>目标选择无效。</summary>
        InvalidSelection,
        /// <summary>选择时间范围为空或无效。</summary>
        InvalidTimeRange,
        /// <summary>时间组不存在或类型错误，参数为时间组编号。</summary>
        InvalidTimingGroup,
        /// <summary>鼠标切分已取消。</summary>
        PointerCancelled,
        /// <summary>宿主原生复制或剪切工具不可用。</summary>
        ClipboardUnavailable,
        /// <summary>另一个连接正在转发原生快捷键。</summary>
        ShortcutBusy,
        /// <summary>宿主暂时不能接收快捷键。</summary>
        ShortcutUnavailable,
        /// <summary>当前原生快捷键绑定已变化。</summary>
        ShortcutChanged,
        /// <summary>导览皮肤版本已变化。</summary>
        SkinChanged,
        /// <summary>请求的皮肤资源不存在。</summary>
        SkinAssetMissing
    }

    /// <summary>回执和直接失败响应共用的事务状态。缺失、矛盾或无法解读的状态不表示已拒绝。</summary>
    public enum TransactionState
    {
        /// <summary>无法确认。</summary>
        Unknown,
        /// <summary>已提交。</summary>
        Committed,
        /// <summary>明确拒绝。</summary>
        Rejected
    }
}
