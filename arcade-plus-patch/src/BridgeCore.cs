using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Arcade.Compose;
using Arcade.Compose.Command;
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
		public const string ProtocolVersion = "ao-bridge-3";

		private readonly Action<string> log;
		private readonly int port;

		private TcpListener listener;
		private Thread acceptThread;
		private volatile bool running;
		private readonly List<Session> sessions = new List<Session>();
		private readonly ConcurrentQueue<Action> mainThreadQueue = new ConcurrentQueue<Action>();

		private int revision;
		private int lastRevision = -1;
		private Dictionary<ArcArc, Vector2> baseline = new Dictionary<ArcArc, Vector2>();
		private float nextPollTime;
		private ArcGameplayManager subscribedManager;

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
			running = false;

			try
			{
				if (listener != null) listener.Stop();
			}
			catch (Exception)
			{
			}

			Session[] snapshot;
			lock (sessions)
			{
				snapshot = sessions.ToArray();
				sessions.Clear();
			}

			for (int i = 0; i < snapshot.Length; i++) snapshot[i].Close();
			listener = null;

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
		}

		/// <summary>每帧由插件在主线程调用：处理排队请求并推送谱面变化。</summary>
		public void Tick()
		{
			EnsureSubscribed();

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

			if (Time.unscaledTime < nextPollTime) return;
			nextPollTime = Time.unscaledTime + 0.15f;
			PollChart();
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
			lastRevision = -1;
			baseline.Clear();
			log("[AO] attached to Arcade-plus chart manager");
		}

		private void OnChartLoad()
		{
			revision++;
			lastRevision = -1;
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
			switch (method)
			{
				case "ping":
					return new JObject { ["Version"] = ProtocolVersion };

				case "project.info":
					return ProjectInfo();

				case "selection.get":
					return SelectionSnapshot();

				case "chart.arcs":
					return new JObject
					{
						["Revision"] = revision,
						["Arcs"] = ArcArray(AllArcs())
					};

				case "edit.setArcs":
					return EditSetArcs(parameters);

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

		private static string CurrentAffPath()
		{
			AdeProjectManager project = AdeProjectManager.Instance;
			if (project == null || string.IsNullOrEmpty(project.CurrentProjectFolder)) return null;
			return Path.Combine(project.CurrentProjectFolder, project.CurrentDifficulty.ToString() + ".aff");
		}

		private JObject SelectionSnapshot()
		{
			JArray notes = new JArray();
			AdeSelectionManager selection = AdeSelectionManager.Instance;
			if (selection != null)
			{
				for (int i = 0; i < selection.SelectedNotes.Count; i++)
				{
					notes.Add(NoteJson(selection.SelectedNotes[i]));
				}
			}

			AdeProjectManager project = AdeProjectManager.Instance;
			return new JObject
			{
				["Revision"] = revision,
				["AffPath"] = CurrentAffPath(),
				["Difficulty"] = project != null ? project.CurrentDifficulty : -1,
				["Notes"] = notes
			};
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

		/// <summary>应用一组显式坐标：AO 负责计算，插件只负责校验并提交。</summary>
		private JObject EditSetArcs(JObject parameters)
		{
			RequireChart();

			if (AdeOperationManager.Instance != null && AdeOperationManager.Instance.HasOngoingOperation)
			{
				throw new Exception("A+ 正在执行交互操作，请先在 A+ 中按 Esc 取消");
			}

			JArray items = parameters["Arcs"] as JArray;
			if (items == null || items.Count == 0) throw new Exception("Arcs 不能为空");

			ArcChart chart = ArcGameplayManager.Instance.Chart;
			var targets = new List<ArcArc>(items.Count);
			var nextValues = new List<ArcArc>(items.Count);

			// 先全部校验再提交，避免只改了一半
			foreach (JToken token in items)
			{
				int ordinal = token.Value<int>("Ordinal");
				int timing = token.Value<int>("Timing");
				int endTiming = token.Value<int>("EndTiming");

				if (ordinal < 0 || ordinal >= chart.Arcs.Count)
				{
					throw new Exception("arc #" + ordinal + " 不存在");
				}

				ArcArc arc = chart.Arcs[ordinal];
				if (arc.Timing != timing || arc.EndTiming != endTiming)
				{
					throw new Exception("arc #" + ordinal + " 的时间与请求不一致，请重新同步");
				}

				ArcArc next = (ArcArc)arc.Clone();
				next.XStart = (float)token.Value<double>("XStart");
				next.YStart = (float)token.Value<double>("YStart");
				next.XEnd = (float)token.Value<double>("XEnd");
				next.YEnd = (float)token.Value<double>("YEnd");

				targets.Add(arc);
				nextValues.Add(next);
			}

			EnsureCommandCallbacks();
			var commands = new List<ICommand>(targets.Count);
			for (int i = 0; i < targets.Count; i++)
			{
				commands.Add(new EditArcEventCommand(targets[i], nextValues[i]));
			}

			// 一条 BatchCommand = 一次撤销
			AdeCommandManager.Instance.Add(new BatchCommand(commands.ToArray(), "AO: 变换"));

			return new JObject
			{
				["Applied"] = targets.Count,
				["Skipped"] = 0,
				["Arcs"] = ArcArray(targets)
			};
		}

		private static IEnumerable<ArcArc> AllArcs()
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			if (chart == null) return Enumerable.Empty<ArcArc>();
			return chart.Arcs;
		}

		private static JArray ArcArray(IEnumerable<ArcArc> arcs)
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;
			JArray array = new JArray();

			foreach (ArcArc arc in arcs)
			{
				array.Add(new JObject
				{
					["Ordinal"] = chart != null ? chart.Arcs.IndexOf(arc) : -1,
					["Timing"] = arc.Timing,
					["EndTiming"] = arc.EndTiming,
					["XStart"] = Round6(arc.XStart),
					["YStart"] = Round6(arc.YStart),
					["XEnd"] = Round6(arc.XEnd),
					["YEnd"] = Round6(arc.YEnd)
				});
			}

			return array;
		}

		private static double Round6(float value)
		{
			return Math.Round((double)value, 6, MidpointRounding.AwayFromZero);
		}

		// ------------------------------------------------------------ 变更推送

		private void PollChart()
		{
			ArcChart chart = ArcGameplayManager.Instance != null ? ArcGameplayManager.Instance.Chart : null;

			if (chart == null)
			{
				if (lastRevision != -1)
				{
					lastRevision = -1;
					baseline.Clear();
					Broadcast("chart.reloaded", new JObject
					{
						["Revision"] = revision,
						["AffPath"] = CurrentAffPath(),
						["Difficulty"] = AdeProjectManager.Instance != null ? AdeProjectManager.Instance.CurrentDifficulty : -1
					});
				}

				return;
			}

			if (revision != lastRevision)
			{
				lastRevision = revision;
				baseline = SnapshotArcs(chart);
				Broadcast("chart.reloaded", new JObject
				{
					["Revision"] = revision,
					["AffPath"] = CurrentAffPath(),
					["Difficulty"] = AdeProjectManager.Instance != null ? AdeProjectManager.Instance.CurrentDifficulty : -1
				});
				return;
			}

			Dictionary<ArcArc, Vector2> current = SnapshotArcs(chart);
			JArray changed = null;

			foreach (KeyValuePair<ArcArc, Vector2> pair in current)
			{
				Vector2 old;
				bool existed = baseline.TryGetValue(pair.Key, out old);
				if (existed &&
				    Mathf.Approximately(old.x, pair.Value.x) &&
				    Mathf.Approximately(old.y, pair.Value.y))
				{
					continue;
				}

				if (changed == null) changed = new JArray();
				changed.Add(new JObject
				{
					["Ordinal"] = chart.Arcs.IndexOf(pair.Key),
					["Timing"] = pair.Key.Timing,
					["EndTiming"] = pair.Key.EndTiming,
					["XStart"] = Round6(pair.Value.x),
					["XEnd"] = Round6(pair.Value.y)
				});
			}

			if (changed == null)
			{
				baseline = current;
				return;
			}

			baseline = current;
			Broadcast("chart.changed", new JObject
			{
				["Revision"] = revision,
				["Arcs"] = changed
			});
		}

		private static Dictionary<ArcArc, Vector2> SnapshotArcs(ArcChart chart)
		{
			Dictionary<ArcArc, Vector2> map = new Dictionary<ArcArc, Vector2>(chart.Arcs.Count);
			for (int i = 0; i < chart.Arcs.Count; i++)
			{
				ArcArc arc = chart.Arcs[i];
				map[arc] = new Vector2(arc.XStart, arc.XEnd);
			}

			return map;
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

				thread.Start();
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
