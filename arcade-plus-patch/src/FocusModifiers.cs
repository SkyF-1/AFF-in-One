using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace AFFinOne.AoBridge
{
	/// <summary>补回 A+ 失焦期间漏掉的修饰键，让原生选择操作在首次点击时读到正确状态。</summary>
	internal sealed class FocusModifiers
	{
		// Windows VK_LSHIFT 到 VK_RMENU，左右分开，保证松键能与原来的按键对应。
		private static readonly Key[] keys =
			{ Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt };

		[DllImport("user32.dll")]
		private static extern short GetAsyncKeyState(int virtualKey);

		private int carried;
		private bool pending;

		internal void OnFocus(bool focused)
		{
			Stop();
			if (!focused || Application.platform != RuntimePlatform.WindowsPlayer || Application.isBatchMode) return;
			pending = true;
			InputSystem.onAfterUpdate += AfterInput;
			// 焦点通知有时晚于本帧的输入更新，立即补齐已启用的键盘。
			if (Application.isFocused) AfterInput();
		}

		internal void Stop()
		{
			if (pending || carried != 0) InputSystem.onAfterUpdate -= AfterInput;
			pending = false;
			carried = 0;
		}

		private void AfterInput()
		{
			if (!Application.isFocused) { Stop(); return; }
			var keyboard = Keyboard.current;
			if (keyboard == null || !keyboard.enabled) return;
			int down = 0;
			for (int i = 0; i < keys.Length; i++)
				if ((pending || (carried & (1 << i)) != 0) && GetAsyncKeyState(0xA0 + i) < 0)
					down |= 1 << i;

			int next = Synchronize(keyboard, carried, down);
			if (next == 0) { Stop(); return; }
			pending = false;
			carried = next;
		}

		private static int Synchronize(Keyboard keyboard, int previous, int down)
		{
			int pressed = 0;
			for (int i = 0; i < keys.Length; i++)
				if (keyboard[keys[i]].isPressed) pressed |= 1 << i;

			// 此后只跟踪切回窗口时仍按住且 Unity 漏报的键。松开后完全交还 Unity。
			int next = previous == 0 ? down & ~pressed : previous & down;
			int changed = (next ^ pressed) & (previous | next);
			if (changed == 0) return next;
			// 复制当前设备状态，只改修饰键位。立即更新，不能排队等到下一帧才生效。
			using (StateEvent.From(keyboard, out var state))
			{
				for (int i = 0; i < keys.Length; i++)
					if ((changed & (1 << i)) != 0)
						keyboard[keys[i]].WriteValueIntoEvent((next & (1 << i)) != 0 ? 1f : 0f, state);
				InputState.Change(keyboard, state);
			}
			return next;
		}
	}
}
