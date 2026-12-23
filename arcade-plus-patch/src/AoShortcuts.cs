using System;
using System.Collections.Generic;
using Arcade.Compose;
using Arcade.Gameplay;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;

namespace AFFinOne.AoBridge
{
	/// <summary>
	/// A+ 前台的编辑快捷键捕获：只负责识别按键并把动作标识广播给 AO。
	/// </summary>
	/// <remarks>
	/// 编辑逻辑仍由 AO 执行，插件不重复实现平移/切分；AO 未连接时不拦截任何按键。
	/// </remarks>
	internal static class AoShortcuts
	{
		private struct Binding
		{
			public string Action;
			public Key Key;
			public bool Ctrl;
			public bool Shift;
			public bool Alt;
		}

		private static readonly List<Binding> bindings = new List<Binding>();

		/// <summary>用 AO 推送的绑定列表替换当前配置。</summary>
		public static void Configure(JArray array)
		{
			bindings.Clear();
			if (array == null) return;

			foreach (JToken token in array)
			{
				JObject item = token as JObject;
				if (item == null) continue;

				string action = (string)item["Action"];
				string keyName = (string)item["Key"];
				if (string.IsNullOrEmpty(action) || string.IsNullOrEmpty(keyName)) continue;

				Key key;
				if (!Enum.TryParse(keyName, out key)) continue;

				bindings.Add(new Binding
				{
					Action = action,
					Key = key,
					Ctrl = item.Value<bool?>("Ctrl") ?? false,
					Shift = item.Value<bool?>("Shift") ?? false,
					Alt = item.Value<bool?>("Alt") ?? false
				});
			}
		}

		/// <summary>每帧检查快捷键；命中时调用 <paramref name="invoke"/>。</summary>
		public static void Tick(bool hasClients, Action<string> invoke)
		{
			if (bindings.Count == 0 || !hasClients) return;
			if (!Application.isFocused) return;

			AdeInputManager input = AdeInputManager.Instance;
			if (input == null || input.CurrentRebindingButton != null) return;
			if (ArcGameplayManager.Instance == null || !ArcGameplayManager.Instance.IsLoaded) return;
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation) return;
			if (IsTextInputFocused(input)) return;

			Keyboard keyboard = Keyboard.current;
			if (keyboard == null) return;

			bool ctrl = keyboard.ctrlKey.isPressed;
			bool shift = keyboard.shiftKey.isPressed;
			bool alt = keyboard.altKey.isPressed;

			foreach (Binding binding in bindings)
			{
				if (binding.Action == "splitTool" || binding.Action == "selectTool" || binding.Action == "endpointTool") continue;
				if (ctrl != binding.Ctrl || shift != binding.Shift || alt != binding.Alt) continue;

				KeyControl control = keyboard[binding.Key];
				if (control != null && control.wasPressedThisFrame)
				{
					invoke(binding.Action);
					return;
				}
			}
		}

		internal static bool IsTextInputFocused(AdeInputManager input)
		{
			EventSystem eventSystem = input.EventSystem != null ? input.EventSystem : EventSystem.current;
			if (eventSystem == null || eventSystem.currentSelectedGameObject == null) return false;

			InputField field = eventSystem.currentSelectedGameObject.GetComponent<InputField>();
			return field != null && field.isFocused;
		}

		internal static KeyControl ToolKey(string action, bool pressed)
		{
			Keyboard keyboard = Keyboard.current;
			if (keyboard == null) return null;
			foreach (Binding binding in bindings)
			{
				if (binding.Action != action) continue;
				KeyControl key = keyboard[binding.Key];
				if (!pressed) return key;
				if (keyboard.ctrlKey.isPressed == binding.Ctrl && keyboard.shiftKey.isPressed == binding.Shift &&
					keyboard.altKey.isPressed == binding.Alt && key.wasPressedThisFrame) return key;
			}
			return null;
		}
	}
}
