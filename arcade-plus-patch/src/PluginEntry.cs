using System;
using BepInEx;
#if BEPINEX6
using BepInEx.Unity.Mono;
#endif

namespace AFFinOne.AoBridge
{
	/// <summary>
	/// BepInEx 插件入口：创建并驱动 <see cref="BridgeCore"/>。
	/// </summary>
	/// <remarks>
	/// 负责创建核心、转发 Unity 更新和焦点事件、在销毁时停掉它。
	/// 所有业务逻辑都在 <see cref="BridgeCore"/> 中，因此核心不依赖 BepInEx，便于单独测试与复用。
	/// <para>启动参数（可选）：<c>--ao-bridge=40513</c> 指定端口（默认 40513）。</para>
	/// </remarks>
	[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
	public sealed class AoBridgePlugin : BaseUnityPlugin
	{
		/// <summary>BepInEx 插件唯一标识。</summary>
		public const string PluginGuid = "aff.in.one.aobridge";

		/// <summary>插件显示名称。</summary>
		public const string PluginName = "AFF in One — AO Bridge";

		/// <summary>插件版本。</summary>
		public const string PluginVersion = "1.17.0";

		private BridgeCore core;

		private void Awake()
		{
			int port = ResolvePort();
			core = new BridgeCore(message => Logger.LogInfo(message), port);
			core.Start();
			Logger.LogInfo("AO bridge plugin loaded (protocol " + BridgeCore.ProtocolVersion + ")");
		}

		private void Update()
		{
			if (core != null) core.Tick();
		}

		private void LateUpdate()
		{
			core?.RefreshFingering();
		}

		private void OnApplicationFocus(bool focused)
		{
			core?.OnFocus(focused);
		}

		/// <summary>退出时尽早停止桥线程，避免 Mono 关闭域时仍有后台线程在运行。</summary>
		private void OnApplicationQuit()
		{
			if (core != null) core.Stop();
		}

		private void OnDestroy()
		{
			if (core != null) core.Stop();
		}

		private static int ResolvePort()
		{
			int port = BridgeCore.DefaultPort;
			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length; i++)
			{
				string arg = args[i];
				if (arg.StartsWith("--ao-bridge=", StringComparison.Ordinal))
				{
					int parsed;
					if (int.TryParse(arg.Substring("--ao-bridge=".Length), out parsed) && parsed > 0 && parsed < 65536)
					{
						port = parsed;
					}
				}
			}

			return port;
		}
	}
}
