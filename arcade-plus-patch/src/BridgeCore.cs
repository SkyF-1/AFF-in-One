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
	/// 它不做任何 Harmony 补丁，也不改写 aff 文件；只用 <c>Arcade.dll</c> 的 public API：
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
		public const string ProtocolVersion = "ao-bridge-5";

		private readonly Action<string> log;
		private readonly int port;
		private readonly ObjectIdentityMap objectIds = new ObjectIdentityMap();
        private readonly NavigationBuilder navigation = new NavigationBuilder();

		// A+ 没有公开“按路径打开谱面”的 API；加载流程是私有的，只能反射调用。
		// 版本不匹配时这些字段为 null，chart.open 会给出明确错误。
		private static readonly MethodInfo LoadProjectMethod = typeof(AdeProjectManager).GetMethod(
			"LoadProject",
			BindingFlags.Instance | BindingFlags.NonPublic,
			null,
			new[] { typeof(string) },
			null);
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
		private long lastPublishedRevision = -1;
		private long tickCount;
		private ArcGameplayManager subscribedManager;
		private AdeCommandManager subscribedCommandManager;
		private string lastTransactionId;
		private JObject lastTransactionResult;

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
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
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

		/// <summary>每帧由插件在主线程调用：处理排队请求并推送谱面变化。</summary>
		public void Tick()
		{
			if (!running) return;

			tickCount++;
			AoPointerTool.Ensure(() => HasClients, SelectionSnapshot, () => revision, () => chartId, Broadcast);
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Poll();
			if (AoPointerTool.Instance == null || !AoPointerTool.Instance.DraggingEndpoint)
			{
				AoClipboard.Tick();
				AoShortcuts.Tick(HasClients, action => Broadcast("shortcut.invoked", new JObject
				{
					["Action"] = action
				}));
			}
			EnsureSubscribed();
			EnsureCommandSubscription();

			Action action;
			while (mainThreadQueue.TryDequeue(out action))
			{
				try
				{
					action();
				}
				catch (Exception ex)
				{
					log("[AO] request failed: " + ex);
				}
			}

			if (revision == lastPublishedRevision) return;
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
			BeginChartSession();
			log("[AO] attached to Arcade-plus chart manager");
		}

		private void OnChartLoad()
		{
			BeginChartSession();
		}

		private void BeginChartSession()
		{
			if (AoPointerTool.Instance != null) AoPointerTool.Instance.Shutdown();
			Broadcast("pointer.tool", new JObject { ["Splitting"] = false, ["EditingEndpoints"] = false });
			chartId = Guid.NewGuid().ToString("N");
			revision++;
			lastPublishedRevision = revision;
			objectIds.Reset();
			lastTransactionId = null;
			lastTransactionResult = null;
			Broadcast("chart.reloaded", new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["AffPath"] = CurrentAffPath(),
				["Difficulty"] = AdeProjectManager.Instance != null ? AdeProjectManager.Instance.CurrentDifficulty : -1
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
			JObject request;
			try
			{
				request = JObject.Parse(line);
			}
			catch (Exception)
			{
				session.Send(ErrorJson(0, "invalid json"));
				return;
			}

			long id = request.Value<long?>("Id") ?? 0L;
			string method = request.Value<string>("Method") ?? "";
			JObject parameters = request["Params"] as JObject ?? new JObject();

			mainThreadQueue.Enqueue(() =>
			{
				try
				{
					JObject result = Dispatch(method, parameters);
					session.Send(ResponseJson(id, result));
				}
				catch (Exception ex)
				{
					session.Send(ErrorJson(id, ex.Message));
				}
			});
		}

		private JObject Dispatch(string method, JObject parameters)
		{
			// 拖动期间 A+ 正在预备同一条撤销命令，不让其他写入读到中间坐标再提交。
			if (AoPointerTool.Instance != null && AoPointerTool.Instance.DraggingEndpoint &&
				(method == "edit.transaction" || method == "chart.open" || method == "undo" || method == "redo" ||
				 method == "clipboard.cut" || method == "clipboard.paste" || method == "clipboard.nativeCut" ||
				 method == "clipboard.nativeCopy"))
				throw new Exception("请先完成或取消端点拖动");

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
				case "pointer.tool":
				case "pointer.endpoint":
					RequireChart();
					if (AoPointerTool.Instance == null) throw new Exception("鼠标工具尚未就绪");
					if (AdeOperationManager.Instance.HasOngoingOperation) throw new Exception("请先结束当前操作");
					AoPointerTool.Instance.SetTool(method == "pointer.endpoint" ? MouseTool.Endpoint :
						parameters.Value<bool>("Splitting") ? MouseTool.Split : MouseTool.Select);
					return new JObject { ["Ok"] = true };
				case "pointer.complete":
					if (AoPointerTool.Instance != null)
						AoPointerTool.Instance.Complete((string)parameters["RequestId"], (string)parameters["Error"]);
					return new JObject { ["Ok"] = true };

				case "undo":
					RequireChart();
					EnsureCommandCallbacks();
					AdeCommandManager.Instance.Undo();
					return new JObject { ["Ok"] = true };

				case "redo":
					RequireChart();
					EnsureCommandCallbacks();
					AdeCommandManager.Instance.Redo();
					return new JObject { ["Ok"] = true };

				default:
					throw new Exception("unknown method: " + method);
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
			if (!IsChartLoaded) throw new Exception("A+ 尚未加载谱面");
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
			if (!IsEditorReady) throw new Exception("A+ 编辑器尚未就绪");

			AdeProjectManager manager = AdeProjectManager.Instance;
			if (manager == null) throw new Exception("A+ 工程管理器尚未就绪");

			string folder = (string)parameters["Folder"];
			int difficulty = parameters.Value<int?>("Difficulty") ?? -1;
			if (string.IsNullOrWhiteSpace(folder)) throw new Exception("缺少谱面文件夹");
			folder = Path.GetFullPath(folder);
			if (!Directory.Exists(folder)) throw new Exception("谱面文件夹不存在: " + folder);
			if (difficulty < 0 || difficulty >= AdeProjectManager.DIFFICULTY_COUNT)
			{
				throw new Exception("难度编号无效: " + difficulty);
			}

			string affPath = Path.Combine(folder, difficulty + ".aff");
			if (!File.Exists(affPath)) throw new Exception("谱面文件不存在: " + affPath);

			if (LoadProjectMethod == null || LoadDifficultyMethod == null || LoadingCoroutineField == null)
			{
				throw new Exception("当前 Arcade-plus 版本不支持从外部打开谱面");
			}

			if (LoadingCoroutineField.GetValue(manager) != null)
			{
				throw new Exception("Arcade-plus 正在加载谱面，请稍后再试");
			}

			IEnumerator routine = OpenChartRoutine(manager, folder, difficulty);
			Coroutine coroutine = manager.StartCoroutine(routine);
			LoadingCoroutineField.SetValue(manager, coroutine);

			log("[AO] chart.open requested: " + affPath);
			return new JObject
			{
				["Accepted"] = true,
				["Folder"] = folder,
				["Difficulty"] = difficulty,
				["AffPath"] = affPath
			};
		}

		/// <summary>
		/// 与 <c>AdeProjectManager.OpenProject</c> 相同的加载顺序：关闭遮罩 → 载入工程 →
		/// 切到目标难度 → 打开遮罩。私有的 <c>LoadProject</c> 会按工程记录的
		/// <c>LastWorkingDifficulty</c> 先载入一次，因此目标难度不同时再切一次。
		/// </summary>
		private IEnumerator OpenChartRoutine(AdeProjectManager manager, string folder, int difficulty)
		{
			// 先让出一帧，确保 OpenChart 已经把返回值写进 loadingCoroutine 字段。
			yield return null;

			AdeShutterManager shutter = AdeShutterManager.Instance;
			if (shutter != null) yield return shutter.CloseCoroutine();

			string error = null;
			try
			{
				// 先指向目标难度：LoadProject 内部会按 LastWorkingDifficulty 载入一次，
				// 这样中途产生的 chart.reloaded 也会报告目标 aff 路径。
				manager.CurrentDifficulty = difficulty;
				LoadProjectMethod.Invoke(manager, new object[] { folder });

				// LoadProject 先按工程记录的 LastWorkingDifficulty 载入。目标难度不同，
				// 或该难度没有音频导致首次载入失败时，都再显式载入一次目标难度。
				bool targetLoaded = ArcGameplayManager.Instance != null &&
					ArcGameplayManager.Instance.IsLoaded &&
					manager.CurrentDifficulty == difficulty;
				if (!targetLoaded &&
					manager.CurrentProjectMetadata != null &&
					string.Equals(manager.CurrentProjectFolder, folder, StringComparison.OrdinalIgnoreCase))
				{
					LoadDifficultyMethod.Invoke(manager, new object[] { difficulty });
				}
			}
			catch (TargetInvocationException ex)
			{
				error = (ex.InnerException ?? ex).Message;
			}
			catch (Exception ex)
			{
				error = ex.Message;
			}

			bool loaded = ArcGameplayManager.Instance != null &&
				ArcGameplayManager.Instance.IsLoaded &&
				manager.CurrentDifficulty == difficulty;
			if (!loaded && error == null)
			{
				error = "Arcade-plus 未能加载该谱面（请检查 aff 格式与音频文件）";
			}

			if (shutter != null) yield return shutter.OpenCoroutine();
			LoadingCoroutineField.SetValue(manager, null);

			if (!loaded)
			{
				log("[AO] chart.open failed: " + error);
				Broadcast("chart.open.failed", new JObject
				{
					["Folder"] = folder,
					["Difficulty"] = difficulty,
					["Error"] = error
				});
			}
			else
			{
				log("[AO] chart.open loaded: " + Path.Combine(folder, difficulty + ".aff"));
			}
		}

		private JObject ChartInfo()
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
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
				["AffPath"] = CurrentAffPath(),
				["Difficulty"] = project != null ? project.CurrentDifficulty : -1,
				["ChartLoaded"] = IsChartLoaded,
				["AudioOffset"] = chart != null ? chart.AudioOffset : 0,
				["TimingPointDensityFactor"] = chart != null ? chart.TimingPointDensityFactor : 1f,
				["ChartLength"] = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Length : 0,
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
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			if (selection != null)
			{
				for (int i = 0; i < selection.SelectedNotes.Count; i++)
				{
					ArcNote note = selection.SelectedNotes[i];
					if (!AffObjectCodec.IsAlive(note, chart)) continue;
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
				["AffPath"] = CurrentAffPath(),
				["Difficulty"] = project != null ? project.CurrentDifficulty : -1,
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
			ArcChart chart = ArcGameplayManager.Instance.Chart;

			foreach (JToken token in requested)
			{
				long id = (long)token;
				object value;
				if (!objectIds.TryGetObject(id, out value) || !AffObjectCodec.IsAlive(value, chart))
				{
					missing.Add(id);
					continue;
				}

				objects.Add(AffObjectCodec.ToJson(value, chart, objectIds));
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

			ArcChart chart = ArcGameplayManager.Instance.Chart;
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

			List<QueryEntry> entries = new List<QueryEntry>();
			foreach (object value in AffObjectCodec.AllObjects(chart))
			{
				if (!AffObjectCodec.IsAlive(value, chart)) continue;
				string kind = AffObjectCodec.KindOf(value);
				if (kinds != null && !kinds.Contains(kind)) continue;

				int? timing = AffObjectCodec.TimingOf(value);
				if (timingFrom.HasValue || timingTo.HasValue)
				{
					if (!timing.HasValue) continue;
					if (timingFrom.HasValue && timing.Value < timingFrom.Value) continue;
					if (timingTo.HasValue && timing.Value > timingTo.Value) continue;
				}

				long? objectParentId = AffObjectCodec.ParentIdOf(value, objectIds);
				if (parentId.HasValue && objectParentId != parentId) continue;

				long? objectGroupId = AffObjectCodec.TimingGroupIdOf(value, chart, objectIds);
				if (timingGroupId.HasValue && objectGroupId != timingGroupId) continue;

				entries.Add(new QueryEntry
				{
					Value = value,
					Timing = timing ?? int.MinValue,
					Rank = AffObjectCodec.SortRank(value),
					Id = objectIds.EnsureId(value)
				});
			}

			entries.Sort((a, b) =>
			{
				int result = a.Timing.CompareTo(b.Timing);
				if (result != 0) return result;
				result = a.Rank.CompareTo(b.Rank);
				return result != 0 ? result : a.Id.CompareTo(b.Id);
			});

			if (hasAfter)
			{
				entries = entries.Where(e =>
					e.Timing > afterTiming ||
					(e.Timing == afterTiming && e.Rank > afterRank) ||
					(e.Timing == afterTiming && e.Rank == afterRank && e.Id > afterId)).ToList();
			}

			bool hasMore = entries.Count > limit;
			List<QueryEntry> page = entries.Take(limit).ToList();
			JArray objects = new JArray();
			foreach (QueryEntry entry in page)
			{
				objects.Add(AffObjectCodec.ToJson(entry.Value, chart, objectIds));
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

		private sealed class QueryEntry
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
				throw new Exception("A+ 网格或 timing 管理器尚未就绪");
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
						throw new Exception("unknown TimingGroupId: " + groupId);
					}
					group = value as ArcTimingGroup;
					if (group == null) throw new Exception("TimingGroupId is not a TimingGroup");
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

		private JObject SetSelection(JObject parameters)
		{
			RequireChartId(parameters);
			RequireChart();

			AdeSelectionManager selection = AdeSelectionManager.Instance;
			ArcChart chart = ArcGameplayManager.Instance.Chart;
			if (selection == null) throw new Exception("A+ 选择管理器尚未就绪");

			JArray requested = parameters["Ids"] as JArray ?? new JArray();
			List<ArcNote> notes = new List<ArcNote>();
			foreach (JToken token in requested)
			{
				long id = (long)token;
				object value;
				if (!objectIds.TryGetObject(id, out value) || !AffObjectCodec.IsAlive(value, chart))
				{
					continue;
				}

				ArcNote note = value as ArcNote;
				if (note != null) notes.Add(note);
			}

			selection.DeselectAllNotes();
			foreach (ArcNote note in notes) selection.SelectNote(note);

			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["SelectionIds"] = SelectionIds()
			};
		}

		private void RequireChartId(JObject parameters)
		{
			string requested = (string)parameters["ChartId"];
			if (!string.IsNullOrEmpty(requested) && requested != chartId)
			{
				throw new Exception("chart_changed: expected " + chartId);
			}
		}

		private JObject EditTransaction(JObject parameters)
		{
			RequireChart();
			RequireChartId(parameters);
			EnsureCommandCallbacks();

			string pointerRequestId = (string)parameters["PointerRequestId"];
			if (!string.IsNullOrEmpty(pointerRequestId) &&
				(AoPointerTool.Instance == null || !AoPointerTool.Instance.IsPending(pointerRequestId)))
				throw new Exception("本轮鼠标切分已取消");

			string transactionId = (string)parameters["TransactionId"];
			if (!string.IsNullOrEmpty(transactionId) &&
				transactionId == lastTransactionId &&
				lastTransactionResult != null)
			{
				return (JObject)lastTransactionResult.DeepClone();
			}

			long baseRevision = parameters["BaseRevision"] != null ? (long)parameters["BaseRevision"] : -1;
			if (baseRevision != revision)
			{
				throw new Exception("stale_revision: current revision is " + revision);
			}

			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
			{
				throw new Exception("operation_busy: cancel the active A+ operation first");
			}

			AffTransactionPlan plan = AffTransactionPlanner.Plan(
				ArcGameplayManager.Instance.Chart,
				objectIds,
				parameters["Operations"] as JArray,
				parameters["Selection"] as JObject);

			AdeCommandManager.Instance.Add(plan.Command);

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
			foreach (long objectId in plan.UpsertedIds.Distinct())
			{
				object value;
				if (!objectIds.TryGetObject(objectId, out value) || !AffObjectCodec.IsAlive(value, chart)) continue;
				upserted.Add(AffObjectCodec.ToJson(value, chart, objectIds));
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

			if (!string.IsNullOrEmpty(transactionId))
			{
				lastTransactionId = transactionId;
				lastTransactionResult = (JObject)result.DeepClone();
			}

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
			Broadcast("pointer.tool", AoPointerTool.Instance != null ? AoPointerTool.Instance.State :
				new JObject { ["Splitting"] = false, ["EditingEndpoints"] = false });
			return new JObject { ["Ok"] = true };
		}

		private JObject ClipboardCopy(JObject parameters)
		{
			RequireChart();
			RequireChartId(parameters);
			EnsureCommandCallbacks();

			return new JObject
			{
				["Count"] = AoClipboard.CopySelection(),
				["Timing"] = 0
			};
		}

		private JObject ClipboardCut(JObject parameters)
		{
			RequireChart();
			RequireChartId(parameters);
			EnsureCommandCallbacks();

			return new JObject
			{
				["Count"] = AoClipboard.CutSelection(),
				["Timing"] = 0
			};
		}

		private JObject ClipboardPaste(JObject parameters)
		{
			RequireChart();
			RequireChartId(parameters);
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
			RequireChart();
			RequireChartId(parameters);
			EnsureCommandCallbacks();

			AoClipboard.NativeCopy();
			return new JObject { ["Count"] = 0, ["Timing"] = 0 };
		}

		private JObject ClipboardNativeCut(JObject parameters)
		{
			RequireChart();
			RequireChartId(parameters);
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
				lock (sessions) return sessions.Count > 0;
			}
		}

		private void Broadcast(string name, JObject data)
		{
			string json = new JObject
			{
				["Event"] = name,
				["Data"] = data
			}.ToString(Newtonsoft.Json.Formatting.None);

			Session[] snapshot;
			lock (sessions) snapshot = sessions.ToArray();
			for (int i = 0; i < snapshot.Length; i++)
			{
				try
				{
					snapshot[i].Send(json);
				}
				catch (Exception)
				{
				}
			}
		}

		// ------------------------------------------------------------ 编码

		private static string ResponseJson(long id, JObject result)
		{
			return new JObject
			{
				["Id"] = id,
				["Ok"] = true,
				["Result"] = result
			}.ToString(Newtonsoft.Json.Formatting.None);
		}

		private static string ErrorJson(long id, string message)
		{
			return new JObject
			{
				["Id"] = id,
				["Ok"] = false,
				["Error"] = message
			}.ToString(Newtonsoft.Json.Formatting.None);
		}

		private sealed class Session
		{
			private readonly TcpClient client;
			private readonly StreamWriter writer;
			private readonly object writeLock = new object();
			private volatile bool closed;
			private Thread readingThread;

			public Session(TcpClient client)
			{
				this.client = client;
				client.NoDelay = true;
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

				readingThread = thread;
				thread.Start();
			}

			public void Join(int millisecondsTimeout)
			{
				Thread thread = readingThread;
				if (thread == null || thread == Thread.CurrentThread) return;

				try
				{
					thread.Join(millisecondsTimeout);
				}
				catch (Exception)
				{
				}
			}

			public void Send(string json)
			{
				if (closed) return;

				lock (writeLock)
				{
					writer.WriteLine(json);
				}
			}

			public void Close()
			{
				closed = true;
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
