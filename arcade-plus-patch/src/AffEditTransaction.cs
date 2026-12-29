using System;
using Ao.Bridge;
using System.Collections.Generic;
using System.Linq;
using Arcade.Aff;
using Arcade.Compose;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AFFinOne.AoBridge
{
	/// <summary>一次编辑计划：命令、创建映射以及受影响的对象。</summary>
	internal sealed class AffTransactionPlan
	{
		public AffEditCommand Command;
		public Dictionary<string, object> CreatedByRef = new Dictionary<string, object>();
		public List<long> UpsertedIds = new List<long>();
		public List<long> DeletedIds = new List<long>();
	}

	/// <summary>只在本次规划中保存预期的成员、归属和字段值。撤销记录不持有此索引。</summary>
	internal sealed class AffTransactionPlanner
	{
		private readonly ArcChart chart;
		private readonly ObjectIdentityMap ids;
		private readonly AffTransactionPlan plan = new AffTransactionPlan();
		private readonly List<Mutation> mutations = new List<Mutation>();
		private readonly EditRefresh refresh = new EditRefresh();
		private readonly HashSet<object> live;
		private readonly Dictionary<object, object> values = new Dictionary<object, object>();
		private readonly Dictionary<object, ArcTimingGroup> groups = new Dictionary<object, ArcTimingGroup>();
		private readonly Dictionary<ArcArcTap, ArcArc> parents = new Dictionary<ArcArcTap, ArcArc>();
		private readonly Dictionary<ArcArc, HashSet<ArcArcTap>> children = new Dictionary<ArcArc, HashSet<ArcArcTap>>();
		private readonly List<ArcNote> before;

		private AffTransactionPlanner(ArcChart chart, ObjectIdentityMap ids)
		{
			this.chart = chart;
			this.ids = ids;
			live = new HashSet<object>(AffObjectCodec.AllObjects(chart));
			foreach (var group in chart.TimingGroups)
				foreach (var timing in group.Timings) groups[timing] = group;
			before = AdeSelectionManager.Instance != null
				? AdeSelectionManager.Instance.SelectedNotes.ToList()
				: new List<ArcNote>();
		}

		private T Current<T>(T value) where T : class => values.TryGetValue(value, out var staged) ? (T)staged : value;
		private ArcTimingGroup GroupOf(object value) => groups.TryGetValue(value, out var group)
			? group : (value as IHasTimingGroup)?.TimingGroup;
		private ArcArc ParentOf(ArcArcTap tap) => parents.TryGetValue(tap, out var parent) ? parent : tap.Arc;

		private HashSet<ArcArcTap> Children(ArcArc arc)
		{
			if (!children.TryGetValue(arc, out var set))
				children.Add(arc, set = new HashSet<ArcArcTap>(arc.ArcTaps));
			return set;
		}

		public static AffTransactionPlan Plan(ArcChart chart, ObjectIdentityMap ids, JArray operations, JObject selectionPolicy)
		{
			if (chart == null) throw new BridgeFault(BridgeErrorCode.ChartNotLoaded);
			if (operations == null || operations.Count == 0) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "事务不包含任何操作");
			var planner = new AffTransactionPlanner(chart, ids);
			foreach (JToken token in operations)
			{
				if (!(token is JObject op)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "operation must be an object");
				switch (((string)op["Op"] ?? "").ToLowerInvariant())
				{
					case "create": planner.PlanCreate(op); break;
					case "update": planner.PlanUpdate(op); break;
					case "delete": planner.Delete(planner.Resolve(op, "Id"), op.Value<bool>("Cascade")); break;
					case "move": planner.PlanMove(op); break;
					default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unknown operation: " + op["Op"]);
				}
			}
			var after = planner.PlanSelection(selectionPolicy);
			return planner.Finish(after, PluginText.Get("ChartEdit"));
		}

		public static AffEditCommand Clipboard(ArcChart chart, IEnumerable<ArcNote> notes, bool paste)
		{
			var planner = new AffTransactionPlanner(chart, new ObjectIdentityMap());
			// 粘贴后的编辑（例如镜像）只作用于这一次的副本。before 留给撤销。
			var after = paste ? new List<ArcNote>() : new List<ArcNote>(planner.before);
			foreach (var note in notes)
			{
				if (paste)
				{
					planner.Insert(note, planner.GroupOf(note));
					after.Add(note);
					if (note is ArcArc arc) after.AddRange(arc.ArcTaps);
				}
				else planner.Delete(note, true);
			}
			return planner.Finish(after, paste ? PluginText.Get("Paste") : PluginText.Get("Cut")).Command;
		}

		private AffTransactionPlan Finish(List<ArcNote> after, string name)
		{
			// 缩放可以同时移动父弧和子物件。只校验最终状态，不把中间坐标写回 A+。
			foreach (var arc in refresh.Arcs)
			{
				if (!live.Contains(arc)) continue;
				var result = Current(arc);
				if (result.EndTiming < result.Timing) throw new BridgeFault(BridgeErrorCode.InvalidArcDuration);
				foreach (var tap in Children(arc))
				{
					int timing = Current(tap).Timing;
					if (ParentOf(tap) != arc || timing < result.Timing || timing > result.EndTiming)
						throw new BridgeFault(BridgeErrorCode.ArcTapOutOfRange);
				}
			}
			foreach (var pair in values)
				if (live.Contains(pair.Key) && pair.Value is ArcHold hold && hold.EndTiming <= hold.Timing)
					throw new BridgeFault(BridgeErrorCode.InvalidHoldDuration);

			if (refresh.Cameras) mutations.Add(Mutation.Sort(chart.Cameras));
			foreach (var group in refresh.Timings)
				if (group == null || live.Contains(group)) mutations.Add(Mutation.Sort(TimingList(chart, group)));
			plan.Command = new AffEditCommand(chart, mutations, before, after.Where(live.Contains).Distinct().ToList(), refresh, name);
			return plan;
		}

		private object Resolve(JObject op, string key)
		{
			if (op[key] == null || !ids.TryGetObject((long)op[key], out var value) || !live.Contains(value))
				throw new BridgeFault(BridgeErrorCode.ObjectNotFound, null, (string)op[key] ?? "");
			return value;
		}

		private T Reference<T>(JObject op, string key) where T : class
		{
			object value;
			if (op[key + "Ref"] != null)
			{
				if (op[key + "Id"] != null || !plan.CreatedByRef.TryGetValue((string)op[key + "Ref"], out value) || !live.Contains(value))
					throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid " + key + "Ref");
			}
			else if (op[key + "Id"] != null) value = Resolve(op, key + "Id");
			else return null;
			return value as T ?? throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid " + key + " type");
		}

		private void PlanCreate(JObject op)
		{
			string clientRef = (string)op["ClientRef"];
			string kind = (string)op["Kind"];
			if (string.IsNullOrEmpty(clientRef) || string.IsNullOrEmpty(kind)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "create requires ClientRef and Kind");
			if (plan.CreatedByRef.ContainsKey(clientRef)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "duplicate ClientRef: " + clientRef);
			var group = Reference<ArcTimingGroup>(op, "TimingGroup");
			object created = CreateObject(op, kind, group);
			Insert(created, group);
			plan.CreatedByRef.Add(clientRef, created);
			plan.UpsertedIds.Add(ids.EnsureId(created));
		}

		private object CreateObject(JObject op, string kind, ArcTimingGroup group)
		{
			int timing = RequiredInt(op, "Timing");
			JObject data = op["Data"] as JObject ?? new JObject();

			switch (kind.ToLowerInvariant())
			{
				case "tap":
					int tapTrack = RequiredInt(data, "Track");
					RequireTrack(tapTrack);
					return new ArcTap { Timing = timing, Track = tapTrack, TimingGroup = group };

				case "hold":
					int holdTrack = RequiredInt(data, "Track");
					RequireTrack(holdTrack);
					return new ArcHold
					{
						Timing = timing,
						EndTiming = RequiredInt(op, "EndTiming"),
						Track = holdTrack,
						TimingGroup = group
					};

				case "arc":
					return new ArcArc
					{
						Timing = timing,
						EndTiming = RequiredInt(op, "EndTiming"),
						XStart = RequiredFloat(data, "XStart"),
						YStart = RequiredFloat(data, "YStart"),
						XEnd = RequiredFloat(data, "XEnd"),
						YEnd = RequiredFloat(data, "YEnd"),
						CurveType = AffObjectCodec.ParseCurveType((string)data["CurveType"] ?? "s"),
						Color = OptionalInt(data, "Color", 0),
						Effect = (string)data["Effect"] ?? "none",
						LineType = AffObjectCodec.ParseLineType((string)data["LineType"] ?? "false"),
						Smoothness = OptionalNullableFloat(data, "Smoothness"),
						TimingGroup = group
					};

				case "arctap":
					ArcArc parent = Reference<ArcArc>(op, "Parent");
					if (parent == null) throw new BridgeFault(BridgeErrorCode.InvalidArcParent);
					return new ArcArcTap { Timing = timing, Arc = parent };

				case "timing":
					return new ArcTiming
					{
						Timing = timing,
						Bpm = RequiredFloat(data, "Bpm"),
						BeatsPerLine = RequiredFloat(data, "BeatsPerLine")
					};

				case "camera":
					return new ArcCamera
					{
						Timing = timing,
						Move = new Vector3(
							RequiredFloat(data, "MoveX"),
							RequiredFloat(data, "MoveY"),
							RequiredFloat(data, "MoveZ")),
						Rotate = new Vector3(
							RequiredFloat(data, "RotateX"),
							RequiredFloat(data, "RotateY"),
							RequiredFloat(data, "RotateZ")),
						CameraType = AffObjectCodec.ParseCameraType((string)data["CameraType"] ?? "l"),
						Duration = RequiredInt(data, "Duration"),
						TimingGroup = group
					};

				case "scenecontrol":
					RawAffSceneControl raw = new RawAffSceneControl
					{
						Timing = timing,
						Type = (string)data["RawType"] ?? "unknown",
						Params = ParseRawParams(data["Params"] as JArray)
					};
					return new ArcSceneControl(raw, group);

				case "timinggroup":
					ArcTimingGroup newGroup = new ArcTimingGroup();
					newGroup.ApplyAttributes((string)data["Attributes"] ?? "");
					return newGroup;

				default:
					throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unsupported object kind: " + kind);
			}
		}

		private void Insert(object value, ArcTimingGroup group)
		{
			if (!live.Add(value)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "重复创建物件");
			if (value is ArcHold hold && hold.EndTiming <= hold.Timing) throw new BridgeFault(BridgeErrorCode.InvalidHoldDuration);
			if (value is ArcArc arc)
			{
				foreach (var tap in arc.ArcTaps) { tap.Arc = arc; live.Add(tap); }
			}
			if (value is ArcArcTap child)
			{
				if (child.Arc == null || !live.Contains(child.Arc)) throw new BridgeFault(BridgeErrorCode.InvalidArcParent);
				Children(child.Arc).Add(child);
			}
			if (value is ArcTiming) groups[value] = group;
			ChangeMembership(value, true);
		}

		private void Delete(object target, bool cascade)
		{
			if (!live.Remove(target)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "重复删除物件");
			if (target is ArcArc arc)
			{
				var taps = Children(arc);
				if (!cascade && taps.Count > 0) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "Arc has ArcTaps; cascade is required");
				foreach (var tap in taps.ToArray()) Delete(tap, true);
			}
			if (target is ArcTimingGroup group)
			{
				var members = live.Where(v => !(v is ArcArcTap) && GroupOf(v) == group).ToArray();
				if (!cascade && members.Length > 0) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "TimingGroup is not empty; cascade is required");
				foreach (var member in members) Delete(member, true);
			}
			if (target is ArcArcTap child) Children(ParentOf(child)).Remove(child);
			ChangeMembership(target, false);
			plan.DeletedIds.Add(ids.EnsureId(target));
		}

		private void ChangeMembership(object value, bool adding)
		{
			refresh.Mark(value);
			switch (value)
			{
				case ArcArcTap child:
					var parent = ParentOf(child);
					refresh.Arcs.Add(parent);
					// 不调用 AddArcTap，它会用尚未完成修改的父弧范围校验并立即创建模型。
					mutations.Add(Mutation.Membership(parent.ArcTaps, child, adding,
						() => child.Arc = parent, () => { if (child.Instance != null) child.Destroy(); }));
					break;
				case ArcTap tap: mutations.Add(NoteMembership(chart.Taps, tap, adding)); break;
				case ArcHold hold: mutations.Add(NoteMembership(chart.Holds, hold, adding)); break;
				case ArcArc arc: mutations.Add(NoteMembership(chart.Arcs, arc, adding)); break;
				case ArcTiming timing:
					var group = GroupOf(timing);
					refresh.Timings.Add(group);
					mutations.Add(Mutation.Membership(TimingList(chart, group), timing, adding));
					break;
				case ArcCamera camera: mutations.Add(Mutation.Membership(chart.Cameras, camera, adding)); break;
				case ArcSceneControl scene: mutations.Add(Mutation.Membership(chart.SceneControl, scene, adding)); break;
				case ArcTimingGroup timingGroup:
					var list = chart.TimingGroups;
					void Renumber() { for (int i = 0; i < list.Count; i++) list[i].Id = i + 1; }
					mutations.Add(Mutation.Membership(list, timingGroup, adding, Renumber, Renumber));
					break;
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unsupported object");
			}
		}

		private static Mutation NoteMembership<T>(List<T> list, T note, bool adding) where T : ArcNote
		{
			return Mutation.Membership(list, note, adding, note.Instantiate, () =>
			{
				if (note.Instance == null) return;
				if (note is ArcArc arc && arc.ArcGroup == null) arc.ArcGroup = new List<ArcArc>();
				note.Destroy();
			});
		}

		private void PlanUpdate(JObject op)
		{
			object target = Resolve(op, "Id");
			refresh.Mark(target);
			if (target is ArcArcTap child) refresh.Arcs.Add(ParentOf(child));
			if (target is ArcTiming) refresh.Timings.Add(GroupOf(target));
			string expected = (string)op["ExpectedKind"];
			if (!string.IsNullOrEmpty(expected) &&
				!string.Equals(expected, AffObjectCodec.KindOf(target), StringComparison.OrdinalIgnoreCase))
			{
				throw new BridgeFault(BridgeErrorCode.InvalidRequest, "kind mismatch: expected " + expected);
			}

			JObject changes = op["Changes"] as JObject;
			if (changes == null) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "update requires Changes");
			JObject data = changes["Data"] as JObject ?? new JObject();

			if (target is ArcTap)
			{
				ArcTap tap = (ArcTap)target;
				ArcTap old = (ArcTap)Current(tap).Clone();
				ArcTap next = (ArcTap)old.Clone();
				values[target] = next;
				ApplyCommon(changes, next);
				if (data["Track"] != null)
				{
					next.Track = RequiredInt(data, "Track");
					RequireTrack(next.Track);
				}
				AddAssignMutation(mutations, tap, old, next);
			}
			else if (target is ArcHold)
			{
				ArcHold hold = (ArcHold)target;
				ArcHold old = (ArcHold)Current(hold).Clone();
				ArcHold next = (ArcHold)old.Clone();
				values[target] = next;
				ApplyCommon(changes, next);
				if (data["Track"] != null)
				{
					next.Track = RequiredInt(data, "Track");
					RequireTrack(next.Track);
				}
				AddAssignMutation(mutations, hold, old, next);
			}
			else if (target is ArcArc)
			{
				ArcArc arc = (ArcArc)target;
				ArcArc old = ArcFields(Current(arc));
				float? oldSmoothness = old.Smoothness;
				ArcArc next = ArcFields(old);
				values[target] = next;
				ApplyCommon(changes, next);
				ApplyArcData(data, next);
				mutations.Add(new Mutation(
					delegate { Assign(arc, next); arc.Smoothness = next.Smoothness; },
					delegate { Assign(arc, old); arc.Smoothness = oldSmoothness; }));
			}
			else if (target is ArcArcTap)
			{
				ArcArcTap arctap = (ArcArcTap)target;
				ArcArcTap old = (ArcArcTap)Current(arctap).Clone();
				ArcArcTap next = (ArcArcTap)old.Clone();
				values[target] = next;
				ApplyCommon(changes, next);
				AddAssignMutation(mutations, arctap, old, next);
			}
			else if (target is ArcTiming)
			{
				ArcTiming timing = (ArcTiming)target;
				ArcTiming old = (ArcTiming)Current(timing).Clone();
				ArcTiming next = (ArcTiming)old.Clone();
				values[target] = next;
				ApplyCommon(changes, next);
				if (data["Bpm"] != null) next.Bpm = RequiredFloat(data, "Bpm");
				if (data["BeatsPerLine"] != null) next.BeatsPerLine = RequiredFloat(data, "BeatsPerLine");
				AddAssignMutation(mutations, timing, old, next);
			}
			else if (target is ArcCamera)
			{
				ArcCamera camera = (ArcCamera)target;
				ArcCamera old = (ArcCamera)Current(camera).Clone();
				ArcCamera next = (ArcCamera)old.Clone();
				values[target] = next;
				ApplyCommon(changes, next);
				if (data["MoveX"] != null) next.Move.x = RequiredFloat(data, "MoveX");
				if (data["MoveY"] != null) next.Move.y = RequiredFloat(data, "MoveY");
				if (data["MoveZ"] != null) next.Move.z = RequiredFloat(data, "MoveZ");
				if (data["RotateX"] != null) next.Rotate.x = RequiredFloat(data, "RotateX");
				if (data["RotateY"] != null) next.Rotate.y = RequiredFloat(data, "RotateY");
				if (data["RotateZ"] != null) next.Rotate.z = RequiredFloat(data, "RotateZ");
				if (data["CameraType"] != null) next.CameraType = AffObjectCodec.ParseCameraType((string)data["CameraType"]);
				if (data["Duration"] != null) next.Duration = RequiredInt(data, "Duration");
				AddAssignMutation(mutations, camera, old, next);
			}
			else if (target is ArcSceneControl)
			{
				ArcSceneControl scene = (ArcSceneControl)target;
				var current = Current(scene);
				SceneSnapshot old = SceneSnapshot.Capture(current);
				RawAffSceneControl raw = new RawAffSceneControl
				{
					Timing = current.Timing,
					Type = (string)data["RawType"] ?? current.RawType,
					Params = data["Params"] != null ? ParseRawParams(data["Params"] as JArray) : current.RawParams
				};
				ArcSceneControl next = new ArcSceneControl(raw, scene.TimingGroup);
				ApplyCommon(changes, next);
				values[target] = next;
				SceneSnapshot nextSnapshot = SceneSnapshot.Capture(next);
				mutations.Add(new Mutation(
					delegate { nextSnapshot.Restore(scene); },
					delegate { old.Restore(scene); }));
			}
			else if (target is ArcTimingGroup)
			{
				ArcTimingGroup group = (ArcTimingGroup)target;
				var current = Current(group);
				GroupSnapshot old = GroupSnapshot.Capture(current);
				ArcTimingGroup temp = new ArcTimingGroup();
				temp.ApplyAttributes((string)data["Attributes"] ?? current.Attributes);
				values[target] = temp;
				GroupSnapshot next = GroupSnapshot.Capture(temp);
				mutations.Add(new Mutation(
					delegate { next.Restore(group); },
					delegate { old.Restore(group); }));
			}
			else
			{
				throw new BridgeFault(BridgeErrorCode.InvalidRequest, "cannot update object");
			}

			plan.UpsertedIds.Add(ids.EnsureId(target));
		}

		private void PlanMove(JObject op)
		{
			object target = Resolve(op, "Id");
			if (op["ParentId"] != null || op["ParentRef"] != null)
			{
				if (!(target is ArcArcTap child)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "ParentId is only valid for ArcTap");
				var parent = Reference<ArcArc>(op, "Parent");
				var old = ParentOf(child);
				if (old == parent) return;
				Children(old).Remove(child);
				ChangeMembership(child, false);
				parents[child] = parent;
				Children(parent).Add(child);
				ChangeMembership(child, true);
			}
			else
			{
				if (!(target is ISetableTimingGroup) && !(target is ArcTiming))
					throw new BridgeFault(BridgeErrorCode.InvalidRequest, "object cannot change TimingGroup");
				var old = GroupOf(target);
				var next = Reference<ArcTimingGroup>(op, "TimingGroup");
				if (old == next) return;
				refresh.Mark(target);
				if (target is ArcTiming) ChangeMembership(target, false);
				groups[target] = next;
				if (target is ArcTiming) ChangeMembership(target, true);
				else
				{
					mutations.Add(new Mutation(() => MoveGroup(target, next), () => MoveGroup(target, old)));
				}
			}
			plan.UpsertedIds.Add(ids.EnsureId(target));
		}

		private List<ArcNote> PlanSelection(JObject policy)
		{
			string mode = ((string)policy?["Mode"] ?? "preserve").ToLowerInvariant();
			var created = plan.CreatedByRef.Values.OfType<ArcNote>();
			switch (mode)
			{
				case "preserve": return before;
				case "selectcreated": return created.ToList();
				case "selectcreatedarcs": return created.Where(v => v is ArcArc).ToList();
				case "selectcreatedlongnotes": return before.Concat(created.Where(v => v is ArcLongNote)).ToList();
				case "explicit":
					var result = new List<ArcNote>();
					foreach (JToken token in policy["Ids"] as JArray ?? new JArray())
					{
						if (!ids.TryGetObject((long)token, out var value) || !(value is ArcNote note) || !live.Contains(note))
							throw new BridgeFault(BridgeErrorCode.InvalidSelection);
						result.Add(note);
					}
					return result;
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unknown selection mode: " + mode);
			}
		}

		private static void ApplyCommon(JObject changes, ArcEvent ev)
		{
			if (changes["Timing"] != null) ev.Timing = RequiredInt(changes, "Timing");
			ArcLongNote longNote = ev as ArcLongNote;
			if (longNote != null && changes["EndTiming"] != null)
			{
				longNote.EndTiming = RequiredInt(changes, "EndTiming");
			}
		}

		// 宿主 Clone 会复制全部 ArcTap。子物件有独立的变更记录，这里只需弧自身的值。
		private static ArcArc ArcFields(ArcArc source)
		{
			var snapshot = new ArcArc();
			snapshot.Assign(source);
			snapshot.Smoothness = source.Smoothness;
			return snapshot;
		}

		private static void ApplyArcData(JObject data, ArcArc arc)
		{
			if (data["XStart"] != null) arc.XStart = RequiredFloat(data, "XStart");
			if (data["YStart"] != null) arc.YStart = RequiredFloat(data, "YStart");
			if (data["XEnd"] != null) arc.XEnd = RequiredFloat(data, "XEnd");
			if (data["YEnd"] != null) arc.YEnd = RequiredFloat(data, "YEnd");
			if (data["CurveType"] != null) arc.CurveType = AffObjectCodec.ParseCurveType((string)data["CurveType"]);
			if (data["Color"] != null) arc.Color = RequiredInt(data, "Color");
			if (data["Effect"] != null) arc.Effect = (string)data["Effect"] ?? "none";
			if (data["LineType"] != null) arc.LineType = AffObjectCodec.ParseLineType((string)data["LineType"]);
			if (data["Smoothness"] != null && data["Smoothness"].Type != JTokenType.Null)
			{
				arc.Smoothness = RequiredFloat(data, "Smoothness");
			}
			else if (data["Smoothness"] != null)
			{
				arc.Smoothness = null;
			}
		}

		private static void AddAssignMutation(
			List<Mutation> mutations,
			ArcEvent target,
			ArcEvent oldValues,
			ArcEvent newValues)
		{
			mutations.Add(new Mutation(
				delegate { Assign(target, newValues); },
				delegate { Assign(target, oldValues); }));
		}

		private static void MoveGroup(object target, ArcTimingGroup group)
		{
			if (target is ArcTap tap) ClearConnections(tap);
			((ISetableTimingGroup)target).TimingGroup = group;
			if (target is ArcHold hold) hold.CalculateJudgeTimings();
		}

		private static void ClearConnections(ArcTap tap)
		{
			if (tap.Instance == null) return;
			foreach (var line in tap.ConnectionLines.Values) UnityEngine.Object.Destroy(line.gameObject);
			tap.ConnectionLines.Clear();
		}

		// Assign 在部分宿主类型中会覆盖组引用。组只由 move 改变。
		private static void Assign(ArcEvent target, ArcEvent snapshot)
		{
			if (target is IHasTimingGroup current && snapshot is ISetableTimingGroup grouped)
				grouped.TimingGroup = current.TimingGroup;
			if (target is ArcArcTap child && child.Instance != null) child.RemoveArcTapConnection();
			if (target is ArcTap tap) ClearConnections(tap);
			target.Assign(snapshot);
		}

		private static List<ArcTiming> TimingList(ArcChart chart, ArcTimingGroup group)
		{
			return group != null ? group.Timings : chart.Timings;
		}

		private static List<IRawAffValue> ParseRawParams(JArray array)
		{
			List<IRawAffValue> result = new List<IRawAffValue>();
			if (array == null) return result;

			foreach (JToken token in array)
			{
				JObject item = token as JObject;
				if (item == null) continue;
				string type = ((string)item["Type"] ?? "").ToLowerInvariant();
				if (type == "int")
				{
					result.Add(new RawAffInt { data = RequiredInt(item, "Value") });
				}
				else if (type == "float")
				{
					result.Add(new RawAffFloat { data = RequiredFloat(item, "Value") });
				}
				else
				{
					result.Add(new RawAffWord { data = (string)item["Value"] ?? "" });
				}
			}

			return result;
		}

		private static int RequiredInt(JObject obj, string name)
		{
			JToken token = obj[name];
			if (token == null) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "missing integer field: " + name);
			return (int)token;
		}

		private static int OptionalInt(JObject obj, string name, int fallback)
		{
			JToken token = obj[name];
			return token == null ? fallback : (int)token;
		}

		private static float RequiredFloat(JObject obj, string name)
		{
			JToken token = obj[name];
			if (token == null) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "missing number field: " + name);
			float value = (float)token;
			if (float.IsNaN(value) || float.IsInfinity(value)) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid number: " + name);
			return value;
		}

		private static float? OptionalNullableFloat(JObject obj, string name)
		{
			JToken token = obj[name];
			return token == null || token.Type == JTokenType.Null ? (float?)null : RequiredFloat(obj, name);
		}

		private static void RequireTrack(int track)
		{
			if (track < 0 || track > 5) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "Track must be between 0 and 5");
		}

		private sealed class SceneSnapshot
		{
			private SceneControlType type;
			private bool enable;
			private float duration;
			private int trackDisplayValue;
			private string rawType;
			private List<IRawAffValue> rawParams;
			private int timing;

			public static SceneSnapshot Capture(ArcSceneControl scene)
			{
				return new SceneSnapshot
				{
					type = scene.Type,
					enable = scene.Enable,
					duration = scene.Duration,
					trackDisplayValue = scene.TrackDisplayValue,
					rawType = scene.RawType,
					rawParams = scene.RawParams,
					timing = scene.Timing
				};
			}

			public void Restore(ArcSceneControl scene)
			{
				scene.Type = type;
				scene.Enable = enable;
				scene.Duration = duration;
				scene.TrackDisplayValue = trackDisplayValue;
				scene.RawType = rawType;
				scene.RawParams = rawParams;
				scene.Timing = timing;
			}
		}

		private sealed class GroupSnapshot
		{
			public string Attributes;
			private bool noInput;
			private bool fadingHolds;
			private int angleX;
			private int angleY;
			private bool groupHide;

			public static GroupSnapshot Capture(ArcTimingGroup group)
			{
				return new GroupSnapshot
				{
					Attributes = group.Attributes,
					noInput = group.NoInput,
					fadingHolds = group.FadingHolds,
					angleX = group.AngleX,
					angleY = group.AngleY,
					groupHide = group.GroupHide
				};
			}

			public void Restore(ArcTimingGroup group)
			{
				group.Attributes = Attributes ?? "";
				group.NoInput = noInput;
				group.FadingHolds = fadingHolds;
				group.AngleX = angleX;
				group.AngleY = angleY;
				group.GroupHide = groupHide;
			}
		}
	}
}
