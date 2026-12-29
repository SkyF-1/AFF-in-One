using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using Ao.Bridge;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Compose.Editing;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AFFinOne.AoBridge
{
	/// <summary>
	/// AO 桥的核心：在 Arcade-plus 进程内监听回环端口，把 AO 的请求翻译成 A+ 的公开操作。
	/// </summary>
	/// <remarks>
	/// <para>
	/// 它不做任何 Harmony 补丁，也不改写 aff 文件。打开工程需调用 A+ 的私有加载步骤。
	/// 读取选择集、读取 <c>Chart.Arcs</c>、通过命令系统执行修改。
	/// </para>
	/// <para>
	/// Unity 的 API 只能在主线程访问，因此网络线程只负责收发与 JSON 解析，
	/// 真正的处理都排到 <see cref="Tick"/>（由插件的 Update 调用）。
	/// </para>
	/// </remarks>
	public sealed class BridgeCore
	{
		/// <summary>默认监听端口。</summary>
		public const int DefaultPort = 40513;

		/// <summary>协议版本号，需与 AO 端一致。</summary>
		public const string ProtocolVersion = "ao-bridge-6";

		private readonly Action<string> log;
		private readonly int port;
		private readonly ObjectIdentityMap objectIds = new ObjectIdentityMap();
		private readonly NativeShortcuts nativeShortcuts = new NativeShortcuts();
		private readonly FocusModifiers focusModifiers = new FocusModifiers();
        private readonly NavigationBuilder navigation = new NavigationBuilder();
		private FingeringPreview fingering;
		private Session previewOwner;

		// A+ 没有公开“按路径打开谱面”的 API；加载流程是私有的，只能反射调用。
		// 版本不匹配时这些字段为 null，chart.open 会给出明确错误。
		private static readonly MethodInfo CreateDirectoriesMethod = typeof(AdeProjectManager).GetMethod(
			"CreateArcadeDirectories", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
		private static readonly MethodInfo LoadMetadataMethod = typeof(AdeProjectManager).GetMethod(
			"LoadMetadata", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
		private static readonly MethodInfo LoadDifficultyMethod = typeof(AdeProjectManager).GetMethod(
			"LoadDifficulty",
			BindingFlags.Instance | BindingFlags.NonPublic,
			null,
			new[] { typeof(int) },
			null);
		private static readonly FieldInfo LoadingCoroutineField = typeof(AdeProjectManager).GetField(
			"loadingCoroutine",
			BindingFlags.Instance | BindingFlags.NonPublic);

		private TcpListener listener;
		private Thread acceptThread;
		private volatile bool running;
		private readonly List<Session> sessions = new List<Session>();
		private readonly ConcurrentQueue<Action> mainThreadQueue = new ConcurrentQueue<Action>();

		private string chartId = Guid.NewGuid().ToString("N");
		private long revision;
		private ArcChart sessionChart;
		private bool chartLoadObserved;
		private bool wasLoading;
		private int sessionDifficulty = -1;
		private string sessionFolder;
		private bool Loading => AdeProjectManager.Instance != null &&
			LoadingCoroutineField?.GetValue(AdeProjectManager.Instance) != null;
		private long lastPublishedRevision = -1;
		private long tickCount;
		private ArcGameplayManager subscribedManager;
		private AdeCommandManager subscribedCommandManager;
		private readonly TransactionReceipts receipts = new TransactionReceipts();
		private int queued;

		/// <summary>创建桥核心。</summary>
		/// <param name="log">日志输出回调（通常转发到 BepInEx 日志）。</param>
		/// <param name="port">监听端口。</param>
		public BridgeCore(Action<string> log, int port)
		{
			this.log = log ?? (message => { });
			this.port = port;
		}

		/// <summary>启动监听；失败（例如端口被占用）时只记录日志，不抛出。</summary>
		public void Start()
		{
			try
			{
				listener = new TcpListener(IPAddress.Loopback, port);
				listener.Start(4);
				running = true;
				acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "AoBridgeAccept" };
				acceptThread.Start();
				log("[AO] bridge listening on 127.0.0.1:" + port);
			}
			catch (Exception ex)
			{
				log("[AO] bridge failed to start on port " + port + ": " + ex.Message);
			}
		}

		/// <summary>停止监听并关闭所有客户端会话。</summary>
		public void Stop()
		{
			ClearFingering();
			focusModifiers.Stop();
			nativeShortcuts.Reset();
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
			AoClipboard.Clear();
			if (!running && listener == null) return;
			running = false;

			try
			{
				if (listener != null) listener.Stop();
			}
			catch (Exception)
			{
			}
			listener = null;

			// 先停掉接收线程，确保 Stop 之后不会再产生新会话。
			Thread accept = acceptThread;
			acceptThread = null;
			if (accept != null && accept != Thread.CurrentThread)
			{
				try { accept.Join(500); }
				catch (Exception) { }
			}

			Session[] snapshot;
			lock (sessions)
			{
				snapshot = sessions.ToArray();
				sessions.Clear();
			}

			for (int i = 0; i < snapshot.Length; i++) snapshot[i].Close();

			// 等待读线程真正退出，避免 Mono 关闭域时仍有线程在托管代码里。
			for (int i = 0; i < snapshot.Length; i++) snapshot[i].Join(500);

			// 退出阶段不再处理残留请求，避免触碰已经销毁的 Unity 对象。
			Action pending;
			while (mainThreadQueue.TryDequeue(out pending))
			{
				Interlocked.Decrement(ref queued);
			}

			if (subscribedManager != null)
			{
				try
				{
					subscribedManager.OnChartLoad.RemoveListener(OnChartLoad);
				}
				catch (Exception)
				{
				}

				subscribedManager = null;
			}
			if (subscribedCommandManager != null)
			{
				try
				{
					subscribedCommandManager.onCommandExecuted -= OnCommandExecuted;
				}
				catch (Exception)
				{
				}

				subscribedCommandManager = null;
			}

			log("[AO] bridge stopped");
		}

		internal void OnFocus(bool focused)
		{
			focusModifiers.OnFocus(focused && running && HasClients && sessionChart != null && !Loading && !chartLoadObserved);
		}

		/// <summary>每帧由插件在主线程调用：处理排队请求并推送谱面变化。</summary>
		public void Tick()
		{
			if (!running) return;

			tickCount++;
			EnsureSubscribed();
			EnsureCommandSubscription();
			SyncChartSession();
			AoPointerTool.Ensure(() => HasClients && !Loading && !chartLoadObserved, SelectionSnapshot, () => revision, () => chartId, Broadcast);
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Poll();
			if (!Loading && (AoPointerTool.Instance == null || !AoPointerTool.Instance.DraggingEndpoint))
			{
				bool connected = HasClients;
				if (!connected) focusModifiers.Stop();
				AoClipboard.Tick(connected);
				AoShortcuts.Tick(connected, action => Broadcast("shortcut.invoked", new JObject
				{
					["Action"] = action
				}));
			}

			Action action;
			// 单条命令不可拆分，帧预算只限制相邻请求之间的调度。
			var budget = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < 8 && budget.ElapsedMilliseconds < 4 && mainThreadQueue.TryDequeue(out action); i++)
			{
				Interlocked.Decrement(ref queued);
				try
				{
					action();
				}
				catch (Exception ex)
				{
					log("[AO] request failed: " + ex);
				}
			}

			nativeShortcuts.Tick(Loading || chartLoadObserved ? null : chartId);
			if (Loading || revision == lastPublishedRevision) return;
			long from = lastPublishedRevision;
			lastPublishedRevision = revision;
			Broadcast("chart.delta", new JObject
			{
				["ChartId"] = chartId,
				["FromRevision"] = from < 0 ? revision : from,
				["ToRevision"] = revision,
				["SelectionIds"] = SelectionIds(),
				["FullRefresh"] = true
			});
		}

		/// <summary>场景里的管理器可能晚于插件出现，所以在这里延迟订阅 <c>OnChartLoad</c>。</summary>
		private void EnsureSubscribed()
		{
			ArcGameplayManager manager = ArcGameplayManager.Instance;
			if (manager == null || manager == subscribedManager) return;

			if (subscribedManager != null)
			{
				try
				{
					subscribedManager.OnChartLoad.RemoveListener(OnChartLoad);
				}
				catch (Exception)
				{
				}
			}

			subscribedManager = manager;
			manager.OnChartLoad.AddListener(OnChartLoad);
			chartLoadObserved = true;
			log("[AO] attached to Arcade-plus chart manager");
		}

		private void OnChartLoad()
		{
			// LoadChart 在事件返回后才更新 CurrentDifficulty，不能在回调内发布路径。
			ClearFingering();
			chartLoadObserved = true;
			focusModifiers.Stop();
			AoClipboard.Clear();
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
		}

		private void SyncChartSession()
		{
			if (Loading)
			{
				if (!wasLoading)
				{
					ClearFingering();
					wasLoading = true;
					if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
					Broadcast("chart.loading", new JObject { ["ChartId"] = chartId });
				}
				return;
			}

			AdeProjectManager manager = AdeProjectManager.Instance;
			ArcChart current = IsChartLoaded ? ArcGameplayManager.Instance.Chart : null;
			bool changed = chartLoadObserved || !ReferenceEquals(current, sessionChart);
			if (!changed && !wasLoading) return;
			wasLoading = false;
			if (changed)
			{
				ClearFingering();
				if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
				AoClipboard.Clear();
				chartLoadObserved = false;
				sessionChart = current;
				sessionFolder = manager != null ? manager.CurrentProjectFolder : null;
				sessionDifficulty = manager != null ? manager.CurrentDifficulty : -1;
				chartId = Guid.NewGuid().ToString("N");
				revision++;
				lastPublishedRevision = revision;
				objectIds.Reset();
				receipts.Clear();
			}
			else if (current != null && manager != null && manager.CurrentProjectFolder == sessionFolder &&
				manager.CurrentDifficulty != sessionDifficulty)
			{
				// A+ 原生切难度解析失败时可能只改了难度字段，保留原谱对应的保存目标。
				manager.CurrentDifficulty = sessionDifficulty;
			}
			Broadcast("pointer.tool", new JObject { ["Splitting"] = false, ["EditingEndpoints"] = false });
			Broadcast("chart.reloaded", new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["AffPath"] = current != null ? CurrentAffPath() : null,
				["Difficulty"] = current != null ? sessionDifficulty : -1
			});
		}

		private void EnsureCommandSubscription()
		{
			AdeCommandManager manager = AdeCommandManager.Instance;
			if (manager == null || manager == subscribedCommandManager) return;

			if (subscribedCommandManager != null)
			{
				try
				{
					subscribedCommandManager.onCommandExecuted -= OnCommandExecuted;
				}
				catch (Exception)
				{
				}
			}

			manager.onCommandExecuted += OnCommandExecuted;
			subscribedCommandManager = manager;
		}

		private void OnCommandExecuted(ICommand command, bool undo)
		{
			revision++;
			ClearFingering();
		}

		private void ClearFingering()
		{
			var previous = fingering;
			fingering = null;
			previewOwner = null;
			try { previous?.Dispose(); }
			catch (Exception ex) { log("[AO] 清除手序预览失败 " + ex); }
		}

		internal void RefreshFingering()
		{
			if (fingering == null) return;
			if (previewOwner.IsClosed || chartLoadObserved || Loading)
			{
				ClearFingering();
				return;
			}
			try { fingering.Refresh(); }
			catch (Exception ex)
			{
				Session owner = previewOwner;
				ClearFingering();
				log("[AO] 手序预览已停止 " + ex);
				owner.Send(new JObject
				{
					["Event"] = "fingering.failed",
					["Data"] = Failure.From(ex, BridgeErrorCode.FingeringFailed)
						.WriteTo(new JObject { ["ChartId"] = chartId })
				});
			}
		}

		private JObject SetFingering(Session session, JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			bool enabled = (bool)parameters["Enabled"];
			if (previewOwner != null && previewOwner != session && !previewOwner.IsClosed)
				throw new BridgeFault(BridgeErrorCode.FingeringBusy);
			if (enabled && parameters.Value<long?>("BaseRevision") != revision)
				throw new BridgeFault(BridgeErrorCode.StaleRevision);
			ClearFingering();
			if (enabled)
			{
				try
				{
					fingering = new FingeringPreview();
					fingering.Apply(sessionChart, objectIds, parameters["Notes"] as JArray);
					previewOwner = session;
				}
				catch (Exception ex)
				{
					ClearFingering();
					log("[AO] 无法开启手序预览 " + ex);
					throw new BridgeFault(Failure.From(ex, BridgeErrorCode.FingeringFailed), ex);
				}
			}
			return new JObject { ["Enabled"] = enabled, ["Count"] = fingering?.Count ?? 0 };
		}

		// ------------------------------------------------------------ 传输

		private void AcceptLoop()
		{
			while (running)
			{
				TcpClient client;
				try
				{
					client = listener.AcceptTcpClient();
				}
				catch (Exception)
				{
					break;
				}

				Session session = new Session(client);
				lock (sessions) sessions.Add(session);
				session.StartReading(
					line => OnLine(session, line),
					() =>
					{
						lock (sessions) sessions.Remove(session);
					});
			}
		}

		private void OnLine(Session session, string line)
		{
			long id = 0;
			string method = null;
			JObject parameters;
			long? deadline;
			try
			{
				var request = JObject.Parse(line);
				id = request.Value<long?>("Id") ?? 0L;
				method = request.Value<string>("Method");
				if (request.Value<string>("Version") != ProtocolVersion)
				{
					session.Send(ErrorJson(id, method, new Failure(BridgeErrorCode.ProtocolMismatch,
						args: new[] { ProtocolVersion })));
					return;
				}
				parameters = request["Params"] as JObject ?? new JObject();
				deadline = request.Value<long?>("DeadlineUtcMs");
			}
			catch (Exception ex)
			{
				session.Send(ErrorJson(id, method, new Failure(BridgeErrorCode.InvalidRequest, ex.Message)));
				return;
			}
			session.Compatible = true;
			if (Interlocked.Increment(ref queued) > 128)
			{
				Interlocked.Decrement(ref queued);
				session.Send(ErrorJson(id, method, new Failure(BridgeErrorCode.BridgeBusy)));
				return;
			}
			mainThreadQueue.Enqueue(() =>
			{
				try
				{
					if (session.IsClosed) return;
					bool expired = deadline.HasValue && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= deadline.Value;
					JObject result = Dispatch(session, method, parameters, expired);
					session.Send(ResponseJson(id, result));
				}
				catch (Exception ex)
				{
					session.Send(ErrorJson(id, method, Failure.From(ex, BridgeErrorCode.Unknown)));
				}
			});
		}

		private static bool UsesReceipts(string method) =>
			method is "edit.transaction" or "clipboard.cut" or "clipboard.paste" or "undo" or "redo";

		private JObject Dispatch(Session session, string method, JObject parameters, bool expired)
		{
			JObject Run()
			{
				if (expired) throw new BridgeFault(BridgeErrorCode.RequestExpired);
				return DispatchCore(session, method, parameters);
			}
			if (UsesReceipts(method))
			{
				RequireChartId(parameters);
				return receipts.Execute(method, parameters, Run);
			}
			return Run();
		}

		private JObject DispatchCore(Session session, string method, JObject parameters)
		{
			if (method == "edit.status")
			{
				RequireChartId(parameters);
				return receipts.Status(chartId, (string)parameters["TransactionId"]);
			}
			if (Loading && method != "ping" && method != "chart.info" && method != "selection.get" &&
				method != "clipboard.configure" && method != "shortcuts.configure")
				throw new BridgeFault(BridgeErrorCode.ChartLoading);

			// 拖动期间 A+ 正在预备同一条撤销命令，不让其他写入读到中间坐标再提交。
			if (AoPointerTool.Instance != null && AoPointerTool.Instance.DraggingEndpoint &&
				(method == "edit.transaction" || method == "chart.open" || method == "undo" || method == "redo" ||
				 method == "clipboard.cut" || method == "clipboard.paste" || method == "clipboard.nativeCut" ||
				 method == "clipboard.nativeCopy" || method == "selection.range"))
				throw new BridgeFault(BridgeErrorCode.OperationBusy);

			switch (method)
			{
				case "ping":
					return new JObject
					{
						["Version"] = ProtocolVersion,
						["Tick"] = tickCount,
						["Ready"] = IsEditorReady
					};

				case "project.info":
					return ProjectInfo();

				case "chart.info":
					return ChartInfo();

				case "chart.statistics":
					return ChartStatistics(parameters);

				case "fingering.preview":
					return SetFingering(session, parameters);

				case "selection.get":
					return SelectionSnapshot();

				case "objects.get":
					return GetObjects(parameters);

				case "objects.query":
					return QueryObjects(parameters);

				case "grid.beatlines":
					return Beatlines(parameters);

				case "selection.set":
					return SetSelection(parameters);

				case "selection.range":
					return SelectRange(parameters);

				case "edit.transaction":
					return EditTransaction(parameters);

                case "navigation.state":
                    return NavigationBuilder.State(chartId, revision);
                case "navigation.seek":
                    RequireChart();
                    return NavigationBuilder.Seek(chartId, parameters);
                case "navigation.velocity":
                    RequireChart();
                    return NavigationBuilder.SetVelocity(chartId, parameters);
                case "navigation.snapshot":
                    RequireChart();
                    return NavigationBuilder.Snapshot(chartId, revision, objectIds);
                case "navigation.skin":
                    return navigation.Skin((string)parameters["Version"]);
                case "navigation.asset":
                    return navigation.Export(parameters);
				case "chart.open":
					return OpenChart(parameters);

				case "clipboard.configure":
					return ConfigureClipboard(parameters);

				case "clipboard.copy":
					return ClipboardCopy(parameters);

				case "clipboard.cut":
					return ClipboardCut(parameters);

				case "clipboard.paste":
					return ClipboardPaste(parameters);

				case "clipboard.nativeCopy":
					return ClipboardNativeCopy(parameters);

				case "clipboard.nativeCut":
					return ClipboardNativeCut(parameters);

				case "shortcuts.configure":
					return ConfigureShortcuts(parameters);

				case "shortcuts.native":
					return new JObject { ["NativeShortcuts"] = NativeShortcuts.Bindings() };

				case "shortcuts.forward":
					RequireChartId(parameters);
					RequireChart();
					return nativeShortcuts.Forward(session, () => session.IsClosed, chartId, parameters);
				case "pointer.tool":
				case "pointer.endpoint":
					RequireChartId(parameters);
					RequireChart();
					if (AoPointerTool.Instance == null) throw new BridgeFault(BridgeErrorCode.EditorNotReady);
					if (AdeOperationManager.Instance.HasOngoingOperation) throw new BridgeFault(BridgeErrorCode.OperationBusy);
					AoPointerTool.Instance.SetTool(method == "pointer.endpoint" ? MouseTool.Endpoint :
						parameters.Value<bool>("Splitting") ? MouseTool.Split : MouseTool.Select);
					return new JObject { ["Ok"] = true };
				case "pointer.complete":
					RequireChartId(parameters);
					if (AoPointerTool.Instance != null)
						AoPointerTool.Instance.Complete((string)parameters["RequestId"],
							(string)parameters["ErrorCode"], (string)parameters["DisplayMessage"]);
					return new JObject { ["Ok"] = true };

				case "undo":
				case "redo":
					RequireChartId(parameters);
					RequireChart();
					EnsureCommandCallbacks();
					if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
						throw new BridgeFault(BridgeErrorCode.OperationBusy);
					AffEditCommand.NavigateHistory(method == "undo");
					return new JObject { ["Ok"] = true, ["ChartId"] = chartId, ["Revision"] = revision };

				default:
					throw new BridgeFault(BridgeErrorCode.UnknownMethod, null, method ?? "");
			}
		}

		// ------------------------------------------------------------ 方法

		private static bool IsChartLoaded
		{
			get { return ArcGameplayManager.Instance != null && ArcGameplayManager.Instance.Chart != null; }
		}

		/// <summary>
		/// 编辑场景是否已经就绪。主菜单阶段这些管理器可能还不存在；
		/// AO 用它判断“A+ 已能响应请求”还是“编辑器也准备好了”。
		/// </summary>
		private static bool IsEditorReady
		{
			get
			{
				return AdeProjectManager.Instance != null &&
					AdeSelectionManager.Instance != null &&
					AdeCommandManager.Instance != null;
			}
		}

		private static void RequireChart()
		{
			if (!IsChartLoaded) throw new BridgeFault(BridgeErrorCode.ChartNotLoaded);
		}

		/// <summary>
		/// AdeCommandManager.onCommandExecuted 在无人订阅时是 null，Add() 会直接调用它。
		/// 场景里通常由 AdeValueEditor 订阅；这里补一个空回调，避免 NRE。
		/// </summary>
		private static void EnsureCommandCallbacks()
		{
			if (AdeCommandManager.Instance != null && AdeCommandManager.Instance.onCommandExecuted == null)
			{
				AdeCommandManager.Instance.onCommandExecuted = (command, undo) => { };
			}
		}

		private JObject ProjectInfo()
		{
			AdeProjectManager project = AdeProjectManager.Instance;
			string folder = project != null ? project.CurrentProjectFolder : null;
			int difficulty = project != null ? project.CurrentDifficulty : -1;

			return new JObject
			{
				["Folder"] = folder,
				["Difficulty"] = difficulty,
				["AffPath"] = CurrentAffPath(),
				["ChartLoaded"] = IsChartLoaded,
				["Revision"] = revision
			};
		}

		/// <summary>
		/// 让 A+ 打开指定文件夹下的 <c>{difficulty}.aff</c>。
		/// 加载在 Unity 协程里完成，本方法只负责校验与启动，结果通过事件通知 AO。
		/// </summary>
		private JObject OpenChart(JObject parameters)
		{
			if (!IsEditorReady) throw new BridgeFault(BridgeErrorCode.EditorNotReady);

			AdeProjectManager manager = AdeProjectManager.Instance;
			if (manager == null) throw new BridgeFault(BridgeErrorCode.EditorNotReady);

			string folder = (string)parameters["Folder"];
			int difficulty = parameters.Value<int?>("Difficulty") ?? -1;
			if (string.IsNullOrWhiteSpace(folder)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "missing Folder");
			folder = Path.GetFullPath(folder);
			if (!Directory.Exists(folder)) throw new BridgeFault(BridgeErrorCode.ChartFolderMissing, null, folder);
			if (difficulty < 0 || difficulty >= AdeProjectManager.DIFFICULTY_COUNT)
			{
				throw new BridgeFault(BridgeErrorCode.InvalidDifficulty, null, difficulty.ToString(System.Globalization.CultureInfo.InvariantCulture));
			}

			string affPath = Path.Combine(folder, difficulty + ".aff");
			if (!File.Exists(affPath)) throw new BridgeFault(BridgeErrorCode.ChartFileMissing, null, affPath);

			if (CreateDirectoriesMethod == null || LoadMetadataMethod == null || LoadDifficultyMethod == null || LoadingCoroutineField == null)
			{
				throw new BridgeFault(BridgeErrorCode.ChartOpenUnsupported);
			}

			if (LoadingCoroutineField.GetValue(manager) != null)
			{
				throw new BridgeFault(BridgeErrorCode.ChartLoading);
			}

			RequireChartId(parameters);
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
				throw new BridgeFault(BridgeErrorCode.OperationBusy);
			Coroutine coroutine = manager.StartCoroutine(OpenChartRoutine(manager, folder, difficulty, chartId, parameters));
			if (coroutine == null) throw new BridgeFault(BridgeErrorCode.ChartOpenFailed);
			LoadingCoroutineField.SetValue(manager, coroutine);
			SyncChartSession();

			log("[AO] chart.open requested: " + affPath);
			return new JObject
			{
				["SupportsBaseBpm"] = true,
				["Accepted"] = true,
				["Loading"] = true,
				["Folder"] = folder,
				["Difficulty"] = difficulty,
				["AffPath"] = affPath
			};
		}

		private IEnumerator OpenChartRoutine(AdeProjectManager manager, string folder, int difficulty, string sourceId, JObject request)
		{
			yield return null; // 等待 StartCoroutine 返回并设置 loadingCoroutine。
			AdeShutterManager shutter = AdeShutterManager.Instance;
			Failure error = null;
			try
			{
				if (shutter != null) yield return shutter.CloseCoroutine();
				try
				{
					if (chartId != sourceId || chartLoadObserved || ArcGameplayManager.Instance == null ||
						!ReferenceEquals(ArcGameplayManager.Instance.Chart, sessionChart))
						throw new BridgeFault(BridgeErrorCode.ChartChanged);
					LoadTarget(manager, folder, difficulty);
					// 可选的工程设置失败时保持已载入的谱面，不执行半加载清理。
					try { ApplyLibraryBpm(manager, difficulty, request); }
					catch (Exception ex) { log("[AO] 基准 BPM 未同步: " + ex.GetBaseException().Message); }
				}
				catch (Exception ex)
				{
					error = Failure.From(ex, BridgeErrorCode.ChartOpenFailed);
				}
				if (shutter != null) yield return shutter.OpenCoroutine();
			}
			finally
			{
				LoadingCoroutineField.SetValue(manager, null);
				SyncChartSession();
				if (error != null)
				{
					log("[AO] chart.open failed: " + error.Code + " " + error.Diagnostic);
					Broadcast("chart.open.failed", error.WriteTo(new JObject
					{
						["Folder"] = folder, ["Difficulty"] = difficulty
					}));
				}
			}
		}

		private static readonly FieldInfo OverrideAudio = typeof(AdeProjectManager).GetField("audioOverrided",
			BindingFlags.Instance | BindingFlags.NonPublic);

		private void ApplyLibraryBpm(AdeProjectManager manager, int difficulty, JObject request)
		{
			float bpm = request.Value<float?>("BaseBpm") ?? 0;
			if (!(bpm > 0) || float.IsInfinity(bpm) || OverrideAudio == null) return;
			var project = manager.CurrentProjectMetadata;
			bool separate = (bool)OverrideAudio.GetValue(manager);
			float saved = separate ? project.Difficulties[difficulty]?.BaseBpm ?? 0 : project.BaseBpm;
			if (saved == bpm) return;
			float? replace = request.Value<float?>("ReplaceBpm");
			if (replace.HasValue)
			{
				if (saved != replace.Value || separate != request.Value<bool>("SeparateAudio"))
				{
					log("[AO] 工程 BPM 或音频已更改，跳过替换。");
					return;
				}
			}
			else if (saved != 0) return;
			manager.BaseBpm.text = bpm.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
			manager.OnBaseBpmEdited();
			log("[AO] SLST BPM " + bpm + (separate ? " / difficulty " + difficulty : " / project"));
		}

		private void LoadTarget(AdeProjectManager manager, string folder, int difficulty)
		{
			ArcGameplayManager gameplay = ArcGameplayManager.Instance;
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
				throw new BridgeFault(BridgeErrorCode.OperationBusy);

			// 校验和实际加载在同一主线程步骤内完成，期间禁止目标文件被替换、改写或删除。
			using (File.Open(Path.Combine(folder, difficulty + ".aff"), FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				ChartOpenGuard.ValidateTarget(folder, difficulty);
				ChartOpenGuard.RequireSaved(gameplay.Chart, gameplay.ChartAudioOffset, CurrentAffPath());

				// 仅执行 LoadProject 的工程初始化步骤，跳过 LastWorkingDifficulty 的隐式加载。
				// 旧谱还在内存时绝不切换保存路径。
				manager.CleanProject();
				if (gameplay.Chart != null) throw new BridgeFault(BridgeErrorCode.ChartCloseFailed);
				try
				{
					manager.CurrentProjectMetadata = null;
					manager.CurrentProjectFolder = folder;
					CreateDirectoriesMethod.Invoke(manager, new object[] { folder });
					LoadMetadataMethod.Invoke(manager, null);
					manager.CurrentDifficulty = difficulty;
					LoadDifficultyMethod.Invoke(manager, new object[] { difficulty });
					if (!chartLoadObserved || gameplay.Chart == null || ReferenceEquals(gameplay.Chart, sessionChart) ||
						manager.CurrentProjectFolder != folder || manager.CurrentDifficulty != difficulty)
						throw new BridgeFault(BridgeErrorCode.ChartOpenFailed);
				}
				catch
				{
					// A+ 退出时会保存。加载中途出错时必须解除半成品与目标路径的关联。
					try { manager.CleanProject(); }
					finally
					{
						gameplay.Chart = null;
						manager.CurrentProjectMetadata = null;
						manager.CurrentProjectFolder = null;
					}
					throw;
				}
			}
		}

		private JObject ChartInfo()
		{
			ArcChart chart = !Loading && IsChartLoaded ? ArcGameplayManager.Instance.Chart : null;
			AdeProjectManager project = AdeProjectManager.Instance;
			JObject metadata = new JObject();
			if (chart != null && chart.AdditionalMetadata != null)
			{
				foreach (KeyValuePair<string, string> pair in chart.AdditionalMetadata)
				{
					metadata[pair.Key] = pair.Value;
				}
			}

			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["SessionIsolation"] = true,
				["TransactionReceipts"] = true,
				["BatchChildren"] = true,
				["FingeringPreview"] = true,
				["NativeShortcuts"] = NativeShortcuts.Bindings(),
				["Loading"] = Loading,
				["AffPath"] = chart != null ? CurrentAffPath() : null,
				["Difficulty"] = chart != null && project != null ? project.CurrentDifficulty : -1,
				["ChartLoaded"] = chart != null,
				["AudioOffset"] = chart != null ? ArcGameplayManager.Instance.ChartAudioOffset : 0,
				["SeparateAudio"] = chart != null && project != null && OverrideAudio != null
					? (JToken)(bool)OverrideAudio.GetValue(project) : null,
				["TimingPointDensityFactor"] = chart != null ? chart.TimingPointDensityFactor : 1f,
				["ChartLength"] = chart != null ? ArcGameplayManager.Instance.Length : 0,
				["AdditionalMetadata"] = metadata
			};
		}

		private static string CurrentAffPath()
		{
			AdeProjectManager project = AdeProjectManager.Instance;
			if (project == null || string.IsNullOrEmpty(project.CurrentProjectFolder)) return null;
			return Path.Combine(project.CurrentProjectFolder, project.CurrentDifficulty.ToString() + ".aff");
		}

		/// <summary>
		/// 返回当前谱面的统计快照。物量所需的判定点由 A+ 计算，
		/// AO 只负责汇总；必要时补齐判定点缓存，不改变谱面内容。
		/// </summary>
		private JObject ChartStatistics(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			ArcGameplayManager manager = ArcGameplayManager.Instance;
			AdeProjectManager project = AdeProjectManager.Instance;
			return ChartStatisticsBuilder.Build(
				manager.Chart,
				manager,
				chartId,
				revision,
				CurrentAffPath(),
				project != null ? project.CurrentDifficulty : -1);
		}

		private JObject SelectionSnapshot()
		{
			JArray ids = new JArray();
			JArray objects = new JArray();
			AdeSelectionManager selection = AdeSelectionManager.Instance;
			ArcChart chart = !Loading && IsChartLoaded ? ArcGameplayManager.Instance.Chart : null;
			if (selection != null && chart != null)
			{
				var alive = AffObjectCodec.Membership(chart, selection.SelectedNotes.Count);
				for (int i = 0; i < selection.SelectedNotes.Count; i++)
				{
					ArcNote note = selection.SelectedNotes[i];
					if (!alive(note)) continue;
					long objectId = objectIds.EnsureId(note);
					ids.Add(objectId);
					objects.Add(AffObjectCodec.ToJson(note, chart, objectIds));
				}
			}

			AdeProjectManager project = AdeProjectManager.Instance;
			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["Loading"] = Loading,
				["ChartLoaded"] = chart != null,
				["AffPath"] = chart != null ? CurrentAffPath() : null,
				["Difficulty"] = chart != null && project != null ? project.CurrentDifficulty : -1,
				["Ids"] = ids,
				["Objects"] = objects
			};
		}

		private JObject GetObjects(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			JArray requested = parameters["Ids"] as JArray ?? new JArray();
			JArray objects = new JArray();
			JArray missing = new JArray();
			var timings = new AffObjectCodec.TimingIndex();
			ArcChart chart = ArcGameplayManager.Instance.Chart;

			var alive = AffObjectCodec.Membership(chart, requested.Count);
			foreach (JToken token in requested)
			{
				long id = (long)token;
				object value;
				if (!objectIds.TryGetObject(id, out value) || !alive(value))
				{
					missing.Add(id);
					continue;
				}

				objects.Add(AffObjectCodec.ToJson(value, chart, objectIds, timings));
			}

			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["Objects"] = objects,
				["MissingIds"] = missing
			};
		}

		private JObject QueryObjects(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			return BuildQueryPage(ArcGameplayManager.Instance.Chart, parameters);
		}

		private JObject BuildQueryPage(ArcChart chart, JObject parameters)
		{
			List<string> kinds = null;
			JArray kindArray = parameters["Kinds"] as JArray;
			if (kindArray != null && kindArray.Count > 0)
			{
				kinds = kindArray.Select(v => ((string)v ?? "").ToLowerInvariant()).ToList();
			}

			int? timingFrom = parameters["TimingFrom"] != null ? (int?)parameters["TimingFrom"] : null;
			int? timingTo = parameters["TimingTo"] != null ? (int?)parameters["TimingTo"] : null;
			long? parentId = parameters["ParentId"] != null ? (long?)parameters["ParentId"] : null;
			long? timingGroupId = parameters["TimingGroupId"] != null ? (long?)parameters["TimingGroupId"] : null;
			int limit = parameters["Limit"] != null ? (int)parameters["Limit"] : 2000;
			limit = Math.Max(1, Math.Min(limit, 10000));

			JObject after = parameters["After"] as JObject;
			int afterTiming = after != null ? (int)after["Timing"] : int.MinValue;
			int afterRank = after != null ? (int)after["KindRank"] : int.MinValue;
			long afterId = after != null ? (long)after["Id"] : long.MinValue;
			bool hasAfter = after != null;

			var timings = new AffObjectCodec.TimingIndex();
			List<QueryEntry> entries = new List<QueryEntry>();
			IEnumerable<object> candidates = AffObjectCodec.AllObjects(chart);
			if (parameters["ParentIds"] != null && (parentId.HasValue || !(parameters["ParentIds"] is JArray)))
				throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid ParentIds");
			if (parameters["ParentIds"] is JArray || parentId.HasValue)
			{
				var requestedParents = parentId.HasValue ? new[] { parentId.Value } :
					((JArray)parameters["ParentIds"]).Values<long>().Distinct().ToArray();
				var arcs = new List<ArcArc>(requestedParents.Length);
				var live = new HashSet<ArcArc>(chart.Arcs);
				foreach (long id in requestedParents)
				{
					if (!objectIds.TryGetObject(id, out var value) || !(value is ArcArc arc) || !live.Contains(arc))
						throw new BridgeFault(BridgeErrorCode.InvalidArcParent);
					arcs.Add(arc);
				}
				candidates = arcs.SelectMany(arc => arc.ArcTaps.Where(tap => tap.Arc == arc));
			}
			foreach (object value in candidates)
			{
				string kind = AffObjectCodec.KindOf(value);
				if (kinds != null && !kinds.Contains(kind)) continue;

				int? timing = AffObjectCodec.TimingOf(value);
				if (timingFrom.HasValue || timingTo.HasValue)
				{
					if (!timing.HasValue) continue;
					if (timingFrom.HasValue && timing.Value < timingFrom.Value) continue;
					if (timingTo.HasValue && timing.Value > timingTo.Value) continue;
				}

				if (timingGroupId.HasValue && AffObjectCodec.TimingGroupIdOf(value, chart, objectIds, timings) != timingGroupId) continue;

				int time = timing ?? int.MinValue;
				int rank = AffObjectCodec.SortRank(value);
				if (hasAfter && (time < afterTiming || (time == afterTiming && rank < afterRank))) continue;
				long id = objectIds.EnsureId(value);
				if (hasAfter && time == afterTiming && rank == afterRank && id <= afterId) continue;
				entries.Add(new QueryEntry
				{
					Value = value,
					Timing = time,
					Rank = rank,
					Id = id
				});
			}

			entries.Sort((a, b) =>
			{
				int result = a.Timing.CompareTo(b.Timing);
				if (result != 0) return result;
				result = a.Rank.CompareTo(b.Rank);
				return result != 0 ? result : a.Id.CompareTo(b.Id);
			});

			bool hasMore = entries.Count > limit;
			List<QueryEntry> page = entries.Take(limit).ToList();
			JArray objects = new JArray();
			foreach (QueryEntry entry in page)
			{
				objects.Add(AffObjectCodec.ToJson(entry.Value, chart, objectIds, timings));
			}

			JObject result = new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["Objects"] = objects
			};
			if (hasMore && page.Count > 0)
			{
				QueryEntry last = page[page.Count - 1];
				result["Next"] = new JObject
				{
					["Timing"] = last.Timing,
					["KindRank"] = last.Rank,
					["Id"] = last.Id
				};
			}

			return result;
		}

		private struct QueryEntry
		{
			public object Value;
			public int Timing;
			public int Rank;
			public long Id;
		}

		private JObject Beatlines(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			AdeGridManager grid = AdeGridManager.Instance;
			AdeTimingEditor timingEditor = AdeTimingEditor.Instance;
			ArcTimingManager timingManager = ArcTimingManager.Instance;
			ArcChart chart = ArcGameplayManager.Instance.Chart;
			if (grid == null || timingManager == null)
			{
				throw new BridgeFault(BridgeErrorCode.EditorNotReady);
			}

			bool useCurrent = parameters.Value<bool?>("Current") ?? false;
			ArcTimingGroup group = null;
			if (useCurrent)
			{
				group = timingEditor != null ? timingEditor.currentTimingGroup : null;
			}
			else
			{
				JToken groupToken = parameters["TimingGroupId"];
				if (groupToken != null && groupToken.Type != JTokenType.Null)
				{
					long groupId = (long)groupToken;
					object value;
					if (!objectIds.TryGetObject(groupId, out value) || !AffObjectCodec.IsAlive(value, chart))
					{
						throw new BridgeFault(BridgeErrorCode.InvalidTimingGroup, null, groupId.ToString(System.Globalization.CultureInfo.InvariantCulture));
					}
					group = value as ArcTimingGroup;
					if (group == null) throw new BridgeFault(BridgeErrorCode.InvalidTimingGroup, null, groupId.ToString(System.Globalization.CultureInfo.InvariantCulture));
				}
			}

			int chartLength = ArcGameplayManager.Instance.Length;
			float density = grid.BeatlineDensity;
			List<BeatlineProperty> markers = CalculateBeatlineMarkers(
				timingManager.GetTiming(group), chartLength, density);

			JArray resultMarkers = new JArray();
			foreach (BeatlineProperty marker in markers)
			{
				resultMarkers.Add(new JObject
				{
					["Timing"] = marker.Timing,
					["Importance"] = marker.Importance
				});
			}

			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["TimingGroupId"] = group != null ? objectIds.EnsureId(group) : (long?)null,
				["Density"] = density,
				["ScrollGroup"] = NavigationBuilder.ScrollGroupId(group),
				["ChartLength"] = chartLength,
				["Markers"] = resultMarkers
			};
		}

		/// <summary>
		/// 与 <c>AdeGridManager.CalculateBeatlineTimes</c> 保持相同的边界与取整规则。
		/// </summary>
		private static List<BeatlineProperty> CalculateBeatlineMarkers(
			List<ArcTiming> timings,
			int chartLength,
			float density)
		{
			List<BeatlineProperty> result = new List<BeatlineProperty>();
			if (density <= 0f) density = 4f;

			for (int i = 0; i < timings.Count; ++i)
			{
				int nextTiming = i + 1 >= timings.Count ? chartLength : timings[i + 1].Timing;
				float segment = timings[i].Bpm == 0
					? (nextTiming - timings[i].Timing)
					: (60000 / Mathf.Abs(timings[i].Bpm) / density);
				if (segment < 1 || float.IsNaN(segment))
				{
					segment = Math.Max(nextTiming - timings[i].Timing, 1);
				}

				int primaryCount = 0;
				while (true)
				{
					float j = timings[i].Timing + primaryCount * segment;
					if (j + 1 >= nextTiming) break;
					int importance = CalculateBeatlineImportance(primaryCount, density);
					primaryCount++;
					if (result.Count > 0)
					{
						BeatlineProperty last = result[result.Count - 1];
						if (last.Timing == j)
						{
							last.Importance = Mathf.Min(last.Importance, importance);
							continue;
						}
					}

					result.Add(new BeatlineProperty
					{
						Timing = Mathf.RoundToInt(j),
						Importance = importance
					});
				}
			}

			if (timings.Count > 0)
			{
				ArcTiming firstTiming = timings[0];
				int primaryCount = 1;
				float segment = firstTiming.Bpm == 0
					? firstTiming.Timing
					: (60000 / Mathf.Abs(firstTiming.Bpm) / density);
				if (segment < 1 || float.IsNaN(segment))
				{
					segment = Math.Max(firstTiming.Timing, 1);
				}

				while (true)
				{
					float j = firstTiming.Timing - primaryCount * segment;
					if (j < 0) break;
					int importance = CalculateBeatlineImportance(primaryCount, density);
					primaryCount++;
					if (result.Count > 0)
					{
						BeatlineProperty first = result[0];
						if (first.Timing == j)
						{
							first.Importance = Mathf.Min(first.Importance, importance);
							result[0] = first;
							continue;
						}
					}

					result.Insert(0, new BeatlineProperty
					{
						Timing = Mathf.RoundToInt(j),
						Importance = importance
					});
				}
			}

			return result;
		}

		private static int CalculateBeatlineImportance(int primaryCount, float density)
		{
			if (Mathf.Approximately(primaryCount % density, 0)) return 0;
			if (Mathf.Approximately(primaryCount % (density / 2), 0)) return 1;
			if (Mathf.Approximately(primaryCount % (density / 4), 0)) return 2;
			if (Mathf.Approximately(primaryCount % (density / 6), 0)) return 3;
			if (Mathf.Approximately(primaryCount % (density / 8), 0)) return 4;
			return 5;
		}

		private JObject SelectRange(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			if (parameters.Value<long?>("BaseRevision") != revision)
				throw new BridgeFault(BridgeErrorCode.StaleRevision);
			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
				throw new BridgeFault(BridgeErrorCode.OperationBusy);
			AdeSelectionManager selection = AdeSelectionManager.Instance;
			if (selection == null) throw new BridgeFault(BridgeErrorCode.EditorNotReady);
			int from = parameters.Value<int?>("From") ?? throw new BridgeFault(BridgeErrorCode.InvalidRequest, "missing From");
			int to = parameters.Value<int?>("To") ?? throw new BridgeFault(BridgeErrorCode.InvalidRequest, "missing To");
			if (from >= to) throw new BridgeFault(BridgeErrorCode.InvalidTimeRange);
			return ChangeSelection(selection, () =>
			{
				if (parameters.Value<bool?>("Append") != true) selection.DeselectAllNotes();
				selection.RangeSelectNote(from, to);
				return SelectionSnapshot();
			});
		}

		private JObject SetSelection(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			AdeSelectionManager selection = AdeSelectionManager.Instance;
			ArcChart chart = ArcGameplayManager.Instance.Chart;
			if (selection == null) throw new BridgeFault(BridgeErrorCode.EditorNotReady);

			if (parameters.Value<long?>("BaseRevision") != revision)
				throw new BridgeFault(BridgeErrorCode.StaleRevision);
			if (parameters["ExpectedIds"] is JArray expected &&
				!new HashSet<long>(SelectionIds().Values<long>()).SetEquals(expected.Values<long>()))
				throw new BridgeFault(BridgeErrorCode.SelectionChanged);

			JArray requested = parameters["Ids"] as JArray ?? new JArray();
			List<ArcNote> notes = new List<ArcNote>();
			var alive = AffObjectCodec.Membership(chart, requested.Count);
			foreach (JToken token in requested)
			{
				long id = (long)token;
				object value;
				if (!objectIds.TryGetObject(id, out value) || !alive(value))
				{
					throw new BridgeFault(BridgeErrorCode.ObjectNotFound, null, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
				}

				ArcNote note = value as ArcNote;
				if (note == null) throw new BridgeFault(BridgeErrorCode.InvalidSelection);
				notes.Add(note);
			}

			return ChangeSelection(selection, () =>
			{
				selection.DeselectAllNotes();
				foreach (ArcNote note in notes) selection.SelectNote(note);
				return new JObject
				{
					["ChartId"] = chartId,
					["Revision"] = revision,
					["SelectionIds"] = SelectionIds()
				};
			});
		}

		private static JObject ChangeSelection(AdeSelectionManager selection, Func<JObject> update)
		{
			var previous = selection.SelectedNotes.ToArray();
			try { return update(); }
			catch (Exception ex)
			{
				try
				{
					selection.DeselectAllNotes();
					foreach (var note in previous) selection.SelectNote(note);
				}
				catch (Exception rollback)
				{
					throw BridgeFault.Unconfirmed(BridgeErrorCode.RollbackFailed, new AggregateException(ex, rollback));
				}
				throw;
			}
		}

		private void RequireChartId(JObject parameters)
		{
			string requested = (string)parameters["ChartId"];
			if (requested != chartId)
			{
				throw new BridgeFault(BridgeErrorCode.ChartChanged);
			}
		}

		private JObject EditTransaction(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			string pointerRequestId = (string)parameters["PointerRequestId"];
			if (!string.IsNullOrEmpty(pointerRequestId) &&
				(AoPointerTool.Instance == null || !AoPointerTool.Instance.IsPending(pointerRequestId)))
				throw new BridgeFault(BridgeErrorCode.PointerCancelled);

			long baseRevision = parameters["BaseRevision"] != null ? (long)parameters["BaseRevision"] : -1;
			if (baseRevision != revision)
			{
				throw new BridgeFault(BridgeErrorCode.StaleRevision);
			}

			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
			{
				throw new BridgeFault(BridgeErrorCode.OperationBusy);
			}

			AffTransactionPlan plan = AffTransactionPlanner.Plan(
				ArcGameplayManager.Instance.Chart,
				objectIds,
				parameters["Operations"] as JArray,
				parameters["Selection"] as JObject);

			plan.Command.Submit();
			try { return TransactionResult(plan); }
			catch (Exception ex)
			{
				// 执行和入栈均已完成。即使响应快照构建出错，也必须保留提交回执。
				log("[AO] committed, failed to build result: " + ex);
				return new JObject { ["ChartId"] = chartId, ["Revision"] = revision, ["RefreshRequired"] = true };
			}
		}

		private JObject TransactionResult(AffTransactionPlan plan)
		{
			JArray created = new JArray();
			foreach (KeyValuePair<string, object> pair in plan.CreatedByRef)
			{
				created.Add(new JObject
				{
					["ClientRef"] = pair.Key,
					["Id"] = objectIds.EnsureId(pair.Value)
				});
			}

			JArray upserted = new JArray();
			ArcChart chart = ArcGameplayManager.Instance.Chart;
			var deleted = new HashSet<long>(plan.DeletedIds);
			var timings = new AffObjectCodec.TimingIndex();
			foreach (long objectId in plan.UpsertedIds.Distinct())
			{
				object value;
				if (deleted.Contains(objectId) || !objectIds.TryGetObject(objectId, out value)) continue;
				upserted.Add(AffObjectCodec.ToJson(value, chart, objectIds, timings));
			}

			JObject result = new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["Created"] = created,
				["Upserted"] = upserted,
				["DeletedIds"] = new JArray(plan.DeletedIds.Distinct()),
				["SelectionIds"] = SelectionIds()
			};

			return result;
		}

		private JObject ConfigureClipboard(JObject parameters)
		{
			string requested = (string)parameters["Mode"] ?? "native";
			ClipboardMode clipboardMode = string.Equals(requested, "clipboard", StringComparison.OrdinalIgnoreCase)
				? ClipboardMode.Clipboard
				: ClipboardMode.Native;

			AoClipboard.Mode = clipboardMode;
			return new JObject
			{
				["Mode"] = clipboardMode == ClipboardMode.Clipboard ? "clipboard" : "native"
			};
		}

		private JObject ConfigureShortcuts(JObject parameters)
		{
			AoShortcuts.Configure(parameters["Bindings"] as JArray);
			PluginText.Configure((string)parameters["UiLanguage"]);
			Broadcast("pointer.tool", AoPointerTool.Instance != null ? AoPointerTool.Instance.State :
				new JObject { ["Splitting"] = false, ["EditingEndpoints"] = false });
			return new JObject { ["Ok"] = true };
		}

		private JObject ClipboardCopy(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			return new JObject
			{
				["Count"] = AoClipboard.CopySelection(),
				["Timing"] = 0
			};
		}

		private JObject ClipboardCut(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			return new JObject
			{
				["Count"] = AoClipboard.CutSelection(),
				["Timing"] = 0
			};
		}

		private JObject ClipboardPaste(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			int timing;
			int count = AoClipboard.Paste(out timing);
			return new JObject
			{
				["Count"] = count,
				["Timing"] = timing
			};
		}

		private JObject ClipboardNativeCopy(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			AoClipboard.NativeCopy();
			return new JObject { ["Count"] = 0, ["Timing"] = 0 };
		}

		private JObject ClipboardNativeCut(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();
			EnsureCommandCallbacks();

			AoClipboard.NativeCut();
			return new JObject { ["Count"] = 0, ["Timing"] = 0 };
		}

		private JArray SelectionIds()
		{
			JArray ids = new JArray();
			AdeSelectionManager selection = AdeSelectionManager.Instance;
			if (selection == null) return ids;

			foreach (ArcNote note in selection.SelectedNotes)
			{
				ids.Add(objectIds.EnsureId(note));
			}

			return ids;
		}

		private static JObject NoteJson(ArcNote note)
		{
			string kind;
			int ordinal;
			int endTiming = note.Timing;
			int track = -1;

			if (note is ArcArc arc)
			{
				kind = "arc";
				ordinal = OrdinalOfArc(arc);
				endTiming = arc.EndTiming;
			}
			else if (note is ArcHold hold)
			{
				kind = "hold";
				ordinal = OrdinalOfHold(hold);
				endTiming = hold.EndTiming;
				track = hold.Track;
			}
			else if (note is ArcTap tap)
			{
				kind = "tap";
				ordinal = OrdinalOfTap(tap);
				track = tap.Track;
			}
			else if (note is ArcArcTap arcTap)
			{
				// arctap 不单独编号：回传父 Arc 的序号，仅用于显示。
				kind = "arctap";
				ordinal = arcTap.Arc != null ? OrdinalOfArc(arcTap.Arc) : -1;
				endTiming = arcTap.Timing;
			}
			else
			{
				kind = "unknown";
				ordinal = -1;
			}

			JObject json = new JObject
			{
				["Ordinal"] = ordinal,
				["Kind"] = kind,
				["Timing"] = note.Timing,
				["EndTiming"] = endTiming,
				["Track"] = track,
				["Mapped"] = ordinal >= 0
			};

			if (note is ArcArc arcForValues)
			{
				json["XStart"] = Round6(arcForValues.XStart);
				json["XEnd"] = Round6(arcForValues.XEnd);
				json["YStart"] = Round6(arcForValues.YStart);
				json["YEnd"] = Round6(arcForValues.YEnd);
			}
			else
			{
				json["XStart"] = 0d;
				json["XEnd"] = 0d;
				json["YStart"] = 0d;
				json["YEnd"] = 0d;
			}

			return json;
		}

		private static double Round6(float value)
		{
			return Math.Round((double)value, 6, MidpointRounding.AwayFromZero);
		}

		/// <summary>
		/// Arcade-plus 在加载时按文件顺序 append 到 chart.Arcs，所以"arc 在列表中的下标"
		/// 就是"文件里第几条 arc 语句"，不需要改动游戏源码。
		/// </summary>
		private static int OrdinalOfArc(ArcArc arc)
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			return chart != null ? chart.Arcs.IndexOf(arc) : -1;
		}

		private static int OrdinalOfTap(ArcTap tap)
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			return chart != null ? chart.Taps.IndexOf(tap) : -1;
		}

		private static int OrdinalOfHold(ArcHold hold)
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			return chart != null ? chart.Holds.IndexOf(hold) : -1;
		}

		/// <summary>是否有 AO 客户端连接；没有连接时不拦截 A+ 前台快捷键。</summary>
		private bool HasClients
		{
			get
			{
				lock (sessions) return sessions.Exists(s => s.Compatible && !s.IsClosed);
			}
		}

		private void Broadcast(string name, JObject data)
		{
			if (name == "pointer.tool" || name == "shortcut.invoked") data["ChartId"] = chartId;
			var json = new JObject
			{
				["Event"] = name,
				["Data"] = data
			};

			Session[] snapshot;
			lock (sessions) snapshot = sessions.ToArray();
			for (int i = 0; i < snapshot.Length; i++)
			{
				try
				{
					if (snapshot[i].Compatible) snapshot[i].Send(json);
				}
				catch (Exception)
				{
				}
			}
		}

		// ------------------------------------------------------------ 编码

		private static JObject ResponseJson(long id, JObject result)
		{
			return new JObject
			{
				["Id"] = id,
				["Ok"] = true,
				["Result"] = result
			};
		}

		private static JObject ErrorJson(long id, string method, Failure failure)
		{
			var response = failure.WriteTo(new JObject { ["Id"] = id, ["Ok"] = false });
			if (UsesReceipts(method)) response["TransactionState"] = failure.State.ToString().ToLowerInvariant();
			return response;
		}

		private sealed class Session
		{
			private readonly TcpClient client;
			private readonly StreamWriter writer;
			private readonly BlockingCollection<JObject> outgoing = new BlockingCollection<JObject>(32);
			private Thread writingThread;
			private volatile bool closed;
			public volatile bool Compatible;
			public bool IsClosed => closed;
			private Thread readingThread;

			public Session(TcpClient client)
			{
				this.client = client;
				client.NoDelay = true;
				client.SendTimeout = 5000;
				writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false))
				{
					AutoFlush = true,
					NewLine = "\n"
				};
			}

			public void StartReading(Action<string> onLine, Action onClosed)
			{
				Thread thread = new Thread(() =>
				{
					try
					{
						using (StreamReader reader = new StreamReader(client.GetStream(), new UTF8Encoding(false)))
						{
							string line;
							while ((line = reader.ReadLine()) != null)
							{
								if (line.Length == 0) continue;
								onLine(line);
							}
						}
					}
					catch (Exception)
					{
					}
					finally
					{
						Close();
						onClosed();
					}
				})
				{
					IsBackground = true,
					Name = "AoBridgeClient"
				};

				writingThread = new Thread(() =>
				{
					try
					{
						foreach (var json in outgoing.GetConsumingEnumerable())
						{
							if (closed) break;
							writer.WriteLine(json.ToString(Newtonsoft.Json.Formatting.None));
						}
					}
					catch (Exception) { }
					finally { Close(); }
				}) { IsBackground = true, Name = "AoBridgeWriter" };
				writingThread.Start();
				readingThread = thread;
				thread.Start();
			}

			public void Join(int millisecondsTimeout)
			{
				foreach (var thread in new[] { readingThread, writingThread })
				{
					if (thread == null || thread == Thread.CurrentThread) continue;
					try { thread.Join(millisecondsTimeout); } catch (Exception) { }
				}
			}

			// 队列中只允许已经脱离 Unity 的只读数据，慢客户端不得阻塞主线程。
			public void Send(JObject json)
			{
				if (closed) return;
				try { if (!outgoing.TryAdd(json)) Close(); }
				catch (InvalidOperationException) { Close(); }
			}

			public void Close()
			{
				closed = true;
				outgoing.CompleteAdding();
				try
				{
					client.Close();
				}
				catch (Exception)
				{
				}
			}
		}
	}
}
