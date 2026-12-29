using System;
using Ao.Bridge;
using System.Collections.Generic;
using System.Linq;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Compose.Operation;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace AFFinOne.AoBridge
{
	/// <summary>粘贴偏好：A+ 原版交互，或 AO 剪贴板。</summary>
	internal enum ClipboardMode
	{
		Native,
		Clipboard
	}

	/// <summary>
	/// 插件内的剪贴板：拷贝选中物件、粘贴到 A+ 当前时间轴位置，并在剪贴版模式下接管 Ctrl+X/C/V。
	/// </summary>
	/// <remarks>
	/// 克隆保留时间组和独立 ArcTap 的父弧引用，只允许在来源谱面中使用。
	/// 整个粘贴/剪切通过一个 <see cref="AffEditCommand"/> 进入 A+ 撤销栈。
	/// </remarks>
	internal static class AoClipboard
	{
		private sealed class Entry
		{
			/// <summary>归一化到最早时间为 0 的克隆。</summary>
			public ArcEvent Event;

			/// <summary>单独复制的 ArcTap 所属的原 Arc；父 Arc 也被复制时为 null。</summary>
			public ArcArc Parent;
		}

		private static List<Entry> entries = new List<Entry>();
		private static ArcChart sourceChart;

		internal static void Clear()
		{
			entries.Clear();
			sourceChart = null;
		}

		internal static bool CanPaste(ArcChart chart)
		{
			if (chart == null || !ReferenceEquals(sourceChart, chart) || entries.Count == 0) return false;
			return ReferencesAlive(entries, AffObjectCodec.Membership(chart, entries.Count));
		}

		private static bool ReferencesAlive(List<Entry> items, Func<object, bool> alive)
		{
			foreach (Entry entry in items)
			{
				if (entry.Event is IHasTimingGroup grouped && grouped.TimingGroup != null &&
					!alive(grouped.TimingGroup)) return false;
				if (entry.Parent != null && !alive(entry.Parent)) return false;
			}
			return true;
		}
		private static ClipboardMode mode = ClipboardMode.Native;
		private static bool copyCutDisabledByUs;

		/// <summary>当前粘贴偏好。</summary>
		public static ClipboardMode Mode
		{
			get { return mode; }
			set
			{
				mode = value;
				ApplyInputState();
			}
		}

		/// <summary>剪贴板是否为空。</summary>
		public static bool IsEmpty
		{
			get { return entries.Count == 0; }
		}

		/// <summary>把当前选择拷贝到剪贴板，返回涉及的物件总数。</summary>
		public static int CopySelection()
		{
			EnsureIdle();
			int count = Store(ArcGameplayManager.Instance.Chart, AdeSelectionManager.Instance.SelectedNotes.ToArray());
			ShowToast(count > 0 ? PluginText.Format("Copied", count) : PluginText.Get("NothingToCopy"));
			return count;
		}

		internal static int Store(ArcChart chart, ArcNote[] notes)
		{
			return Capture(chart, notes, false);
		}

		/// <summary>把当前选择剪切到剪贴板，返回涉及的物件总数。</summary>
		public static int CutSelection()
		{
			EnsureIdle();
			int count = Capture(ArcGameplayManager.Instance.Chart, AdeSelectionManager.Instance.SelectedNotes.ToArray(), true);
			ShowToast(count > 0 ? PluginText.Format("CutObjects", count) : PluginText.Get("NothingToCut"));
			return count;
		}

		private static int Capture(ArcChart chart, ArcNote[] notes, bool cut)
		{
			if (chart == null || notes.Length == 0) return 0;
			var selected = new HashSet<ArcNote>(notes);
			var alive = AffObjectCodec.Membership(chart, notes.Length);
			var pending = new List<Entry>(notes.Length);
			var roots = cut ? new List<ArcNote>(notes.Length) : null;

			foreach (ArcNote note in notes)
			{
				if (!alive(note)) return 0;
				// 父 Arc 已被选中时，它克隆出的 ArcTaps 已经包含在 Arc 里，不重复保存。
				ArcArcTap arcTap = note as ArcArcTap;
				if (arcTap != null && selected.Contains(arcTap.Arc)) continue;
				roots?.Add(note);
				pending.Add(new Entry
				{
					Event = note.Clone(),
					Parent = arcTap != null ? arcTap.Arc : null
				});
			}

			if (pending.Count == 0 || !ReferencesAlive(pending, alive)) return 0;
			int min = pending.Min(entry => entry.Event.Timing);
			foreach (Entry entry in pending) Shift(entry.Event, -(long)min);
			int count = TotalNoteCount(pending);

			// 空选择、克隆失败或剪切事务回滚都必须保留上一次成功的内容。
			if (cut) AffTransactionPlanner.Clipboard(chart, roots, false).Submit();
			entries = pending;
			sourceChart = chart;
			return count;
		}

		/// <summary>把剪贴板内容粘贴到 A+ 当前时间轴位置。</summary>
		/// <param name="timing">实际使用的基准时间。</param>
		/// <returns>粘贴的物件总数。</returns>
		public static int Paste(out int timing)
		{
			timing = ArcGameplayManager.Instance.ChartTiming;
			int count = PasteAt(timing);
			ShowToast(count > 0 ? PluginText.Format("Pasted", timing, count) : PluginText.Get("NothingToPaste"));
			return count;
		}

		/// <summary>把剪贴板内容粘贴到指定时间。</summary>
		public static int PasteAt(int targetTiming)
		{
			EnsureIdle();
			if (!CanPaste(ArcGameplayManager.Instance.Chart)) return 0;

			var pasted = new List<ArcNote>();

			foreach (Entry entry in entries)
			{
				ArcNote note = entry.Event.Clone() as ArcNote;
				if (note == null) continue;
				Shift(note, targetTiming);

				ArcArcTap arcTap = note as ArcArcTap;
				if (entry.Parent != null)
				{
					if (arcTap == null || arcTap.Timing < entry.Parent.Timing || arcTap.Timing > entry.Parent.EndTiming)
						throw new BridgeFault(BridgeErrorCode.ArcTapOutOfRange);
					arcTap.Arc = entry.Parent;
				}
				pasted.Add(note);
			}

			if (pasted.Count == 0) return 0;
			AffTransactionPlanner.Clipboard(ArcGameplayManager.Instance.Chart, pasted, true).Submit();
			return pasted.Count + pasted.OfType<ArcArc>().Sum(arc => arc.ArcTaps.Count);
		}

		/// <summary>调用 A+ 原生的交互复制（副本预览 + 点击落点）。</summary>
		public static void NativeCopy()
		{
			AdeCopyOrCutPasteOperation operation = AdeCopyOrCutPasteOperation.Instance;
			if (operation == null) throw new BridgeFault(BridgeErrorCode.ClipboardUnavailable);
			operation.ManuallyExecuteCopyOperation();
		}

		/// <summary>调用 A+ 原生的交互剪切（副本预览 + 点击落点）。</summary>
		public static void NativeCut()
		{
			AdeCopyOrCutPasteOperation operation = AdeCopyOrCutPasteOperation.Instance;
			if (operation == null) throw new BridgeFault(BridgeErrorCode.ClipboardUnavailable);
			operation.ManuallyExecuteCutOperation();
		}

		/// <summary>每帧由插件在主线程调用：应用模式、接管剪贴版快捷键。</summary>
		public static void Tick(bool hasClients)
		{
			AdeInputManager input = AdeInputManager.Instance;
			if (input == null) return;

			// 热键重绑期间不干预 A+ 自己的开关状态。
			if (input.CurrentRebindingButton != null) return;

			if (hasClients && mode == ClipboardMode.Clipboard)
			{
				DisableNativeActions(input);
				PollHotkeys(input);
			}
			else
			{
				EnableNativeActions(input);
			}
		}

		private static void PollHotkeys(AdeInputManager input)
		{
			// 只有 A+ 是前台窗口时才接管，避免和 AO 自己的快捷键重复触发。
			if (!Application.isFocused) return;
			if (!CanUseClipboard(input)) return;

			Keyboard keyboard = Keyboard.current;
			if (keyboard == null || !keyboard.ctrlKey.isPressed) return;

			// Ctrl+Shift+C 留给“快速切分”；剪贴板快捷键只接受 Ctrl（不带 Shift/Alt）。
			bool shift = keyboard.shiftKey.isPressed;
			bool alt = keyboard.altKey.isPressed;

			if (shift || alt) return;
			if (keyboard.xKey.wasPressedThisFrame) CutSelection();
			else if (keyboard.cKey.wasPressedThisFrame) CopySelection();
			else if (keyboard.vKey.wasPressedThisFrame) Paste(out _);
		}

		private static bool CanUseClipboard(AdeInputManager input)
		{
			if (ArcGameplayManager.Instance == null || !ArcGameplayManager.Instance.IsLoaded) return false;
			if (AdeSelectionManager.Instance == null || AdeCommandManager.Instance == null) return false;
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation) return false;
			if (IsTextInputFocused(input)) return false;
			return true;
		}

		private static bool IsTextInputFocused(AdeInputManager input)
		{
			EventSystem eventSystem = input.EventSystem != null ? input.EventSystem : EventSystem.current;
			if (eventSystem == null || eventSystem.currentSelectedGameObject == null) return false;

			InputField field = eventSystem.currentSelectedGameObject.GetComponent<InputField>();
			return field != null && field.isFocused;
		}

		private static void ApplyInputState()
		{
			AdeInputManager input = AdeInputManager.Instance;
			if (input == null) return;
			if (input.CurrentRebindingButton != null) return;

			if (mode == ClipboardMode.Clipboard) DisableNativeActions(input);
			else EnableNativeActions(input);
		}

		private static void DisableNativeActions(AdeInputManager input)
		{
			InputAction copy = input.Hotkeys.Copy;
			InputAction cut = input.Hotkeys.Cut;

			if (copy != null && copy.enabled)
			{
				copy.Disable();
				copyCutDisabledByUs = true;
			}

			if (cut != null && cut.enabled)
			{
				cut.Disable();
				copyCutDisabledByUs = true;
			}
		}

		private static void EnableNativeActions(AdeInputManager input)
		{
			if (!copyCutDisabledByUs) return;

			InputAction copy = input.Hotkeys.Copy;
			InputAction cut = input.Hotkeys.Cut;

			if (copy != null && !copy.enabled) copy.Enable();
			if (cut != null && !cut.enabled) cut.Enable();

			copyCutDisabledByUs = false;
		}

		private static void EnsureIdle()
		{
			if (ArcGameplayManager.Instance == null || !ArcGameplayManager.Instance.IsLoaded)
				throw new BridgeFault(BridgeErrorCode.ChartNotLoaded);
			if (AdeSelectionManager.Instance == null || AdeCommandManager.Instance == null)
				throw new BridgeFault(BridgeErrorCode.EditorNotReady);
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
				throw new BridgeFault(BridgeErrorCode.OperationBusy);
		}

		private static int TotalNoteCount(List<Entry> items)
		{
			int count = 0;
			foreach (Entry entry in items)
			{
				ArcArc arc = entry.Event as ArcArc;
				count += 1 + (arc != null ? arc.ArcTaps.Count : 0);
			}

			return count;
		}

		private static void Shift(ArcEvent value, long offset)
		{
			if (offset == 0) return;
			value.Timing = checked((int)(value.Timing + offset));
			if (value is ArcLongNote longNote)
				longNote.EndTiming = checked((int)(longNote.EndTiming + offset));
			if (value is ArcArc arc)
				foreach (var child in arc.ArcTaps) child.Timing = checked((int)(child.Timing + offset));
		}

		private static void ShowToast(string message)
		{
			// 提示失败不能让已提交的编辑被当作失败重试。
			try { AdeToast.Instance?.Show(message); }
			catch (Exception ex) { Debug.LogWarning("AO 剪贴板提示失败：" + ex.Message); }
		}
	}
}
