using System;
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
	/// 剪贴板只保存克隆出来的物件，不引用谱面中的活对象；每次粘贴都重新克隆，
	/// 因此可以连续粘贴多次。整个粘贴/剪切通过一个 <see cref="BatchCommand"/> 进入 A+ 撤销栈。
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

		private static readonly List<Entry> entries = new List<Entry>();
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

			ArcNote[] notes = AdeSelectionManager.Instance.SelectedNotes.ToArray();
			var selected = new HashSet<ArcNote>(notes);
			entries.Clear();

			foreach (ArcNote note in notes)
			{
				// 父 Arc 已被选中时，它克隆出的 ArcTaps 已经包含在 Arc 里，不重复保存。
				if (note is ArcArcTap && ((ArcArcTap)note).Arc != null && selected.Contains(((ArcArcTap)note).Arc))
					continue;

				ArcArcTap arcTap = note as ArcArcTap;
				entries.Add(new Entry
				{
					Event = note.Clone(),
					Parent = arcTap != null ? arcTap.Arc : null
				});
			}

			if (entries.Count == 0) return 0;

			int min = entries.Min(entry => entry.Event.Timing);
			foreach (Entry entry in entries) Shift(entry.Event, -min);
			return TotalNoteCount();
		}

		/// <summary>把当前选择剪切到剪贴板，返回涉及的物件总数。</summary>
		public static int CutSelection()
		{
			int count = CopySelection();
			if (count == 0) return 0;

			ArcNote[] notes = AdeSelectionManager.Instance.SelectedNotes.ToArray();
			var selected = new HashSet<ArcNote>(notes);
			var commands = new List<ICommand>();

			foreach (ArcNote note in notes)
			{
				ArcArcTap arcTap = note as ArcArcTap;
				if (arcTap != null)
				{
					if (arcTap.Arc != null && selected.Contains(arcTap.Arc)) continue;
					if (arcTap.Arc != null) commands.Add(new RemoveArcTapCommand(arcTap.Arc, arcTap));
					continue;
				}

				commands.Add(new RemoveArcEventCommand(note));
			}

			if (commands.Count > 0)
			{
				AdeCommandManager.Instance.Add(new BatchCommand(commands.ToArray(), "剪切"));
			}

			return count;
		}

		/// <summary>把剪贴板内容粘贴到 A+ 当前时间轴位置。</summary>
		/// <param name="timing">实际使用的基准时间。</param>
		/// <returns>粘贴的物件总数。</returns>
		public static int Paste(out int timing)
		{
			timing = ArcGameplayManager.Instance.ChartTiming;
			return PasteAt(timing);
		}

		/// <summary>把剪贴板内容粘贴到指定时间。</summary>
		public static int PasteAt(int targetTiming)
		{
			EnsureIdle();
			if (entries.Count == 0) return 0;

			var pasted = new List<ArcNote>();
			var commands = new List<ICommand>();

			foreach (Entry entry in entries)
			{
				ArcNote note = entry.Event.Clone() as ArcNote;
				if (note == null) continue;
				Shift(note, targetTiming);

				ArcArcTap arcTap = note as ArcArcTap;
				if (entry.Parent != null)
				{
					// 单独复制的 ArcTap：只能贴回原来的 Arc；父 Arc 已删除或超出范围时跳过。
					if (arcTap == null) continue;
					if (!AffObjectCodec.IsAlive(entry.Parent, ArcGameplayManager.Instance.Chart)) continue;
					if (arcTap.Timing < entry.Parent.Timing || arcTap.Timing > entry.Parent.EndTiming) continue;
					commands.Add(new AddArcTapCommand(entry.Parent, arcTap));
					pasted.Add(arcTap);
					continue;
				}

				commands.Add(new AddArcEventCommand(note));
				pasted.Add(note);

				ArcArc arc = note as ArcArc;
				if (arc != null) pasted.AddRange(arc.ArcTaps);
			}

			if (commands.Count == 0) return 0;

			AdeCommandManager.Instance.Add(new BatchCommand(commands.ToArray(), "粘贴"));

			AdeSelectionManager selection = AdeSelectionManager.Instance;
			if (selection != null)
			{
				foreach (ArcNote note in pasted) selection.SelectNote(note);
			}

			return pasted.Count;
		}

		/// <summary>调用 A+ 原生的交互复制（副本预览 + 点击落点）。</summary>
		public static void NativeCopy()
		{
			AdeCopyOrCutPasteOperation operation = AdeCopyOrCutPasteOperation.Instance;
			if (operation == null) throw new Exception("A+ 的复制操作不可用");
			operation.ManuallyExecuteCopyOperation();
		}

		/// <summary>调用 A+ 原生的交互剪切（副本预览 + 点击落点）。</summary>
		public static void NativeCut()
		{
			AdeCopyOrCutPasteOperation operation = AdeCopyOrCutPasteOperation.Instance;
			if (operation == null) throw new Exception("A+ 的剪切操作不可用");
			operation.ManuallyExecuteCutOperation();
		}

		/// <summary>每帧由插件在主线程调用：应用模式、接管剪贴版快捷键。</summary>
		public static void Tick()
		{
			AdeInputManager input = AdeInputManager.Instance;
			if (input == null) return;

			// 热键重绑期间不干预 A+ 自己的开关状态。
			if (input.CurrentRebindingButton != null) return;

			if (mode == ClipboardMode.Clipboard)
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

			if (!shift && !alt && keyboard.xKey.wasPressedThisFrame)
			{
				int count = CutSelection();
				ShowToast(count > 0 ? "已剪切 " + count + " 个物件" : "没有选中的物件");
			}
			else if (!shift && !alt && keyboard.cKey.wasPressedThisFrame)
			{
				int count = CopySelection();
				ShowToast(count > 0 ? "已拷贝 " + count + " 个物件" : "没有选中的物件");
			}
			else if (!shift && !alt && keyboard.vKey.wasPressedThisFrame)
			{
				int timing;
				int count = Paste(out timing);
				ShowToast(count > 0 ? "已在 " + timing + " ms 粘贴 " + count + " 个物件" : "剪贴板为空");
			}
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
				throw new Exception("A+ 尚未加载谱面");
			if (AdeSelectionManager.Instance == null || AdeCommandManager.Instance == null)
				throw new Exception("A+ 编辑器尚未就绪");
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
				throw new Exception("operation_busy: cancel the active A+ operation first");
		}

		private static int TotalNoteCount()
		{
			int count = 0;
			foreach (Entry entry in entries)
			{
				ArcArc arc = entry.Event as ArcArc;
				count += 1 + (arc != null ? arc.ArcTaps.Count : 0);
			}

			return count;
		}

		private static void Shift(ArcEvent value, int offset)
		{
			if (offset == 0) return;

			ArcLongNote longNote = value as ArcLongNote;
			if (longNote != null)
			{
				longNote.Timing += offset;
				longNote.EndTiming += offset;

				ArcArc arc = value as ArcArc;
				if (arc != null)
				{
					foreach (ArcArcTap arcTap in arc.ArcTaps) arcTap.Timing += offset;
				}

				return;
			}

			value.Timing += offset;
		}

		private static void ShowToast(string message)
		{
			if (AdeToast.Instance != null) AdeToast.Instance.Show(message);
		}
	}
}
