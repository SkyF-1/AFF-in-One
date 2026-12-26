// 仅在 UnitySession.ps1 创建的隔离实例中模拟宿主回调异常、保存和退出。
using System;
using System.IO;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Gameplay.Chart;
using BepInEx;
using UnityEngine;
using UnityEngine.InputSystem;

[BepInPlugin("aff.in.one.sessiontest", "AO session test", "0.1.0")]
internal sealed class SaveFixture : BaseUnityPlugin, INoteSelectEvent
{
    private bool failSelection;
    public void OnNoteDeselect(ArcNote note) { }
    public void OnNoteDeselectAll() { }
    public void OnNoteSelect(ArcNote note)
    {
        if (!failSelection) return;
        failSelection = false;
        throw new InvalidOperationException("selection-fault");
    }

    private void FailRegistration(ICommand command, bool undo)
    {
        AdeCommandManager.Instance.onCommandExecuted -= FailRegistration;
        throw new InvalidOperationException("registration-fault");
    }

    private bool startupDialogsClosed;

    // 无图形模式不读取 Windows 键盘。用模拟的物理按键位测试插件与 A+ 原生输入动作。
    private static bool CheckModifiers(AdeInputManager input)
    {
        var sync = Type.GetType("AFFinOne.AoBridge.FocusModifiers, AFFinOne.Bridge.BepInEx5", true)
            .GetMethod("Synchronize", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var keyboard = Keyboard.current;
        int UpdateKeys(int previous, int down) => (int)sync.Invoke(null, new object[] { keyboard, previous, down });
        const int leftCtrl = 1 << 2, rightShift = 1 << 1, leftAlt = 1 << 4;
        int mask = UpdateKeys(0, leftCtrl | rightShift | leftAlt);
        bool held = input.Inputs.MultipleSelection.IsPressed() && input.Inputs.RangeSelection.IsPressed()
            && keyboard.leftCtrlKey.isPressed && keyboard.rightShiftKey.isPressed && keyboard.leftAltKey.isPressed;
        mask = UpdateKeys(mask, leftCtrl);
        bool ctrlOnly = input.Inputs.MultipleSelection.IsPressed() && !input.Inputs.RangeSelection.IsPressed()
            && !keyboard.altKey.isPressed;
        return UpdateKeys(mask, 0) == 0 && !input.Inputs.MultipleSelection.IsPressed() && held && ctrlOnly;
    }

    private void Update()
    {
        if (!Application.isBatchMode ||
            !new DirectoryInfo(Paths.GameRootPath).Name.StartsWith("ao-session-test-", StringComparison.Ordinal)) return;
        // 无界面 Unity 没有硬件设备，A+ 的每帧滚动和播放检查仍需要它们。
        if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
        string folder = Path.Combine(Paths.GameRootPath, "chart");
        var editor = AdeProjectManager.Instance;
        if (editor == null || editor.CurrentProjectFolder != folder) return;
        // 临时副本首次启动的公告等会占据焦点。只收起副本内的弹窗，不执行任何确认按钮。
        var dialogs = AdeDialogManager.Instance;
        if (!startupDialogsClosed && dialogs != null && dialogs.Opening != null)
        {
            startupDialogsClosed = true;
            foreach (var dialog in dialogs.Opening.GetComponentsInChildren<AdeDialog>()) dialog.Close();
        }
        // 无图形模式下 A+ 的播放器过渡动画可能一直不结束，记录编辑器实际接收到的切换动作。
        var input = AdeInputManager.Instance;
        if (input != null && input.CheckHotkeyActionPressed(input.Hotkeys.PlayOrPause))
            File.AppendAllText(Path.Combine(folder, "toggle-playback.txt"), "1");
        var signal = Path.Combine(folder, "save-test.request");
        if (!File.Exists(signal)) return;
        string action;
        try { action = File.ReadAllText(signal); }
        catch (IOException) { return; }
        if (action == "focus-modifiers")
        {
            File.Delete(signal);
            File.WriteAllText(Path.Combine(folder, "modifiers.done"), CheckModifiers(input) ? "ok" : "failed");
            return;
        }
        if (action == "selection-fault" || action == "registration-fault")
        {
            if (action == "selection-fault")
            {
                var listeners = AdeSelectionManager.Instance.NoteEventListeners;
                if (!listeners.Contains(this)) listeners.Add(this);
                failSelection = true;
            }
            else AdeCommandManager.Instance.onCommandExecuted += FailRegistration;
            File.Delete(signal);
            return;
        }
        if (action != "save" && action != "quit") return;
        File.Delete(signal);
        if (action == "save")
        {
            editor.SaveProject();
            File.WriteAllText(Path.Combine(folder, "save-test.done"), "ok");
        }
        if (action == "quit") Application.Quit();
    }
}
