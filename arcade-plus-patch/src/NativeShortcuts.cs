using System;
using Ao.Bridge;
using System.Collections.Generic;
using Arcade.Compose;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;

namespace AFFinOne.AoBridge
{
	// 只接入 Unity 的输入动作。物理键盘保持 current，避免把 AO 的快捷键再送回 AO。
	[InputControlLayout(canRunInBackground = true)]
	internal sealed class AoShortcutKeyboard : Keyboard
	{
		public override void MakeCurrent() { }
	}

	/// <summary>将已绑定的 Arcade Hotkey 动作交给原生 Input System 进行按住、连发及释放判断。</summary>
	internal sealed class NativeShortcuts
	{
		private AoShortcutKeyboard keyboard;
		private readonly List<Key> held = new List<Key>();
		private readonly Queue<KeyboardState> frames = new Queue<KeyboardState>();
		private float expires;
		private string chart;
		private object owner;
		private Func<bool> disconnected;
		private static bool registered;

		internal static JArray Bindings()
		{
			var result = new JArray();
			AdeInputManager manager = AdeInputManager.Instance;
			if (manager == null || manager.Controls == null || Keyboard.current == null) return result;
			foreach (InputAction action in manager.Hotkeys.Get().actions)
			{
				JObject binding = ReadBinding(action);
				if (binding != null) result.Add(binding);
			}
			return result;
		}

		private static JObject ReadBinding(InputAction action)
		{
			if (action == null || !action.enabled || action.bindings.Count != 5 || !action.bindings[0].isComposite) return null;
			string interaction = action.bindings[0].effectiveInteractions ?? "";
			var result = new JObject { ["Action"] = action.name, ["Ctrl"] = false, ["Shift"] = false, ["Alt"] = false };
			for (int i = 1; i < 5; ++i)
			{
				var part = action.bindings[i];
				string path = part.effectivePath;
				if (string.IsNullOrEmpty(path)) return null;
				if (part.name == "key")
				{
					var control = InputControlPath.TryFindControl<KeyControl>(Keyboard.current, path);
					if (control == null || control.keyCode == Key.None) return null;
					result["Key"] = control.keyCode.ToString();
				}
				else if (interaction.IndexOf("need" + part.name + "=true", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					switch (path.ToLowerInvariant())
					{
						case "<keyboard>/ctrl": result["Ctrl"] = true; break;
						case "<keyboard>/alt": result["Alt"] = true; break;
						case "<keyboard>/shift": result["Shift"] = true; break;
						default: return null;
					}
				}
			}
			return result["Key"] == null ? null : result;
		}

		private static bool AcceptingInput()
		{
			var input = AdeInputManager.Instance;
			var dialogs = AdeDialogManager.Instance;
			return input != null && input.Controls != null && input.CurrentRebindingButton == null &&
				(dialogs == null || dialogs.Opening == null || dialogs.Opening.childCount == 0) &&
				!AoShortcuts.IsTextInputFocused(input) && (AoPointerTool.Instance == null || !AoPointerTool.Instance.DraggingEndpoint);
		}

		public JObject Forward(object client, Func<bool> closed, string chartId, JObject request)
		{
			string kind = (string)request["Kind"];
			if (owner != null && owner != client) throw new BridgeFault(BridgeErrorCode.ShortcutBusy);
			if (kind == "reset") { Reset(); return new JObject(); }
			if (kind == "keep")
			{
				if (owner == client) expires = Time.realtimeSinceStartup + 1.5f;
				return new JObject();
			}
			if (kind == "up")
			{
				if (owner == client && Enum.TryParse((string)request["Key"], out Key key) && held.Remove(key))
					frames.Enqueue(new KeyboardState(held.ToArray()));
				return new JObject();
			}
			if (kind != "down" || !AcceptingInput()) throw new BridgeFault(BridgeErrorCode.ShortcutUnavailable);
			// 仅接受匹配当前生效绑定的动作；重绑或禁用后，不执行旧组合对应的新动作。
			var action = AdeInputManager.Instance.Hotkeys.Get().FindAction((string)request["Action"]);
			JObject binding = ReadBinding(action);
			if (binding == null || (string)binding["Key"] != (string)request["Key"] ||
				(bool)binding["Ctrl"] != (bool?)request["Ctrl"] || (bool)binding["Shift"] != (bool?)request["Shift"] ||
				(bool)binding["Alt"] != (bool?)request["Alt"]) throw new BridgeFault(BridgeErrorCode.ShortcutChanged);
			Key main = (Key)Enum.Parse(typeof(Key), (string)binding["Key"]);
			if (held.Contains(main)) return new JObject();
			if (keyboard == null)
			{
				if (!registered) { InputSystem.RegisterLayout<AoShortcutKeyboard>(); registered = true; }
				keyboard = InputSystem.AddDevice<AoShortcutKeyboard>();
			}
			owner = client;
			disconnected = closed;
			chart = chartId;
			expires = Time.realtimeSinceStartup + 1.5f;
			held.Add(main);
			var keys = new List<Key>(held);
			if ((bool)binding["Ctrl"]) keys.Add(Key.LeftCtrl);
			if ((bool)binding["Shift"]) keys.Add(Key.LeftShift);
			if ((bool)binding["Alt"]) keys.Add(Key.LeftAlt);
			frames.Enqueue(new KeyboardState(keys.ToArray()));
			return new JObject();
		}

		internal void Tick(string current)
		{
			if (keyboard == null) return;
			if (current != chart || disconnected() || Time.realtimeSinceStartup >= expires || !AcceptingInput())
			{
				Reset();
				return;
			}
			// 每次输入更新只提交一个变化，确保一次很短的点击也能被 A+ 的 Update 观察到。
			if (frames.Count > 0) InputSystem.QueueStateEvent(keyboard, frames.Dequeue());
			else if (held.Count == 0) Reset();
		}

		internal void Reset()
		{
			held.Clear();
			frames.Clear();
			owner = null;
			disconnected = null;
			if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
			keyboard = null;
		}
	}
}
