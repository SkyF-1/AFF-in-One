using System;
using System.Collections.Generic;
using System.Linq;
using Arcade.Aff;
using Arcade.Compose;
using Arcade.Compose.Command;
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
		public List<long> CreatedIds = new List<long>();
		public List<long> UpsertedIds = new List<long>();
		public List<long> DeletedIds = new List<long>();
	}

	/// <summary>把所有增删改合并成一次 A+ 撤销操作。</summary>
	internal sealed class AffEditCommand : ICommand
	{
		private readonly ArcChart chart;
		private readonly List<Mutation> mutations;
		private readonly List<ArcNote> selectionBefore;
		private readonly List<ArcNote> selectionAfter;

		public AffEditCommand(
			ArcChart chart,
			List<Mutation> mutations,
			List<ArcNote> selectionBefore,
			List<ArcNote> selectionAfter)
		{
			this.chart = chart;
			this.mutations = mutations;
			this.selectionBefore = selectionBefore;
			this.selectionAfter = selectionAfter;
		}

		public string Name
		{
			get { return "AO: 谱面编辑"; }
		}

		public void Do()
		{
			int applied = 0;
			try
			{
				for (; applied < mutations.Count; applied++)
				{
					mutations[applied].Apply();
				}
			}
			catch
			{
				for (int i = applied - 1; i >= 0; i--)
				{
					mutations[i].Revert();
				}
				Refresh();
				SetSelection(selectionBefore);
				throw;
			}

			Refresh();
			SetSelection(selectionAfter);
		}

		public void Undo()
		{
			for (int i = mutations.Count - 1; i >= 0; i--)
			{
				mutations[i].Revert();
			}

			Refresh();
			SetSelection(selectionBefore);
		}

		private void SetSelection(List<ArcNote> notes)
		{
			AdeSelectionManager manager = AdeSelectionManager.Instance;
			if (manager == null) return;

			manager.DeselectAllNotes();
			foreach (ArcNote note in notes)
			{
				if (AffObjectCodec.IsAlive(note, chart)) manager.SelectNote(note);
			}
		}

		private void Refresh()
		{
			if (ArcArcManager.Instance != null) ArcArcManager.Instance.Rebuild();
			if (ArcTimingManager.Instance != null)
			{
				ArcTimingManager.Instance.ReOrderTimingGroup(null);
				foreach (ArcTimingGroup group in chart.TimingGroups)
				{
					ArcTimingManager.Instance.ReOrderTimingGroup(group);
				}
				ArcTimingManager.Instance.OnTimingChange(null);
				foreach (ArcTimingGroup group in chart.TimingGroups)
				{
					ArcTimingManager.Instance.OnTimingChange(group);
				}
				ArcTimingManager.Instance.OnTimingGroupChange();
			}
			List<ArcCamera> cameras = chart.Cameras.OrderBy(camera => camera.Timing).ToList();
			chart.Cameras.Clear();
			chart.Cameras.AddRange(cameras);
			if (ArcTapNoteManager.Instance != null)
			{
				foreach (ArcTap tap in chart.Taps) tap.SetupArcTapConnection();
			}
			if (ArcSceneControlManager.Instance != null) ArcSceneControlManager.Instance.ResetScene();
			if (ArcGameplayManager.Instance != null) ArcGameplayManager.Instance.ResetJudge();
		}
	}

	/// <summary>单个正向/反向操作。</summary>
	internal sealed class Mutation
	{
		public readonly Action Apply;
		public readonly Action Revert;

		public Mutation(Action apply, Action revert)
		{
			Apply = apply;
			Revert = revert;
		}
	}

	/// <summary>把 JSON 事务转换为可执行命令。</summary>
	internal static class AffTransactionPlanner
	{
		public static AffTransactionPlan Plan(
			ArcChart chart,
			ObjectIdentityMap ids,
			JArray operations,
			JObject selectionPolicy)
		{
			if (chart == null) throw new Exception("A+ 尚未加载谱面");
			if (operations == null || operations.Count == 0) throw new Exception("事务不包含任何操作");

			AffTransactionPlan plan = new AffTransactionPlan();
			List<Mutation> mutations = new List<Mutation>();
			List<ArcNote> before = AdeSelectionManager.Instance != null
				? AdeSelectionManager.Instance.SelectedNotes.ToList()
				: new List<ArcNote>();

			foreach (JToken token in operations)
			{
				JObject op = token as JObject;
				if (op == null) throw new Exception("operation must be an object");

				string name = (string)op["Op"];
				switch ((name ?? "").ToLowerInvariant())
				{
					case "create":
						PlanCreate(chart, ids, op, plan, mutations);
						break;
					case "update":
						PlanUpdate(chart, ids, op, plan, mutations);
						break;
					case "delete":
						PlanDelete(chart, ids, op, plan, mutations);
						break;
					case "move":
						PlanMove(chart, ids, op, plan, mutations);
						break;
					default:
						throw new Exception("unknown operation: " + name);
				}
			}

			List<ArcNote> after = PlanSelection(chart, ids, selectionPolicy, before, plan.CreatedByRef);
			plan.Command = new AffEditCommand(chart, mutations, before, after);
			return plan;
		}

		private static void PlanCreate(
			ArcChart chart,
			ObjectIdentityMap ids,
			JObject op,
			AffTransactionPlan plan,
			List<Mutation> mutations)
		{
			string clientRef = (string)op["ClientRef"];
			string kind = (string)op["Kind"];
			if (string.IsNullOrEmpty(clientRef)) throw new Exception("create requires ClientRef");
			if (string.IsNullOrEmpty(kind)) throw new Exception("create requires Kind");
			if (plan.CreatedByRef.ContainsKey(clientRef)) throw new Exception("duplicate ClientRef: " + clientRef);

			ArcTimingGroup group = ResolveTimingGroup(chart, ids, plan.CreatedByRef, op);
			object created = CreateObject(chart, ids, plan.CreatedByRef, op, kind, group);
			long id = ids.EnsureId(created);
			plan.CreatedByRef.Add(clientRef, created);
			plan.CreatedIds.Add(id);
			plan.UpsertedIds.Add(id);

			mutations.Add(CreateMutation(chart, created, group));
		}

		private static object CreateObject(
			ArcChart chart,
			ObjectIdentityMap ids,
			Dictionary<string, object> refs,
			JObject op,
			string kind,
			ArcTimingGroup group)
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
					ArcArc parent = ResolveParent(chart, ids, refs, op) as ArcArc;
					if (parent == null) throw new Exception("arctap requires an Arc parent");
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
					throw new Exception("unsupported object kind: " + kind);
			}
		}

		private static Mutation CreateMutation(ArcChart chart, object created, ArcTimingGroup group)
		{
			if (created is ArcTap)
			{
				ArcTap tap = (ArcTap)created;
				return new Mutation(
					delegate { AddTap(chart, tap); },
					delegate { RemoveTap(chart, tap); });
			}
			if (created is ArcHold)
			{
				ArcHold hold = (ArcHold)created;
				return new Mutation(
					delegate { AddHold(chart, hold); },
					delegate { RemoveHold(chart, hold); });
			}
			if (created is ArcArc)
			{
				ArcArc arc = (ArcArc)created;
				return new Mutation(
					delegate { AddArc(chart, arc); },
					delegate { RemoveArc(chart, arc); });
			}
			if (created is ArcArcTap)
			{
				ArcArcTap arctap = (ArcArcTap)created;
				return new Mutation(
					delegate { arctap.Arc.AddArcTap(arctap); },
					delegate { arctap.Arc.RemoveArcTap(arctap); });
			}
			if (created is ArcTiming)
			{
				ArcTiming timing = (ArcTiming)created;
				return new Mutation(
					delegate { TimingList(chart, group).Add(timing); },
					delegate { TimingList(chart, group).Remove(timing); });
			}
			if (created is ArcCamera)
			{
				ArcCamera camera = (ArcCamera)created;
				return new Mutation(
					delegate { chart.Cameras.Add(camera); },
					delegate { chart.Cameras.Remove(camera); });
			}
			if (created is ArcSceneControl)
			{
				ArcSceneControl scene = (ArcSceneControl)created;
				return new Mutation(
					delegate { chart.SceneControl.Add(scene); },
					delegate { chart.SceneControl.Remove(scene); });
			}
			if (created is ArcTimingGroup)
			{
				ArcTimingGroup newGroup = (ArcTimingGroup)created;
				return new Mutation(
					delegate { ArcTimingManager.Instance.AddTimingGroup(newGroup); },
					delegate { ArcTimingManager.Instance.RemoveTimingGroup(newGroup); });
			}

			throw new Exception("cannot add object");
		}

		private static void PlanDelete(
			ArcChart chart,
			ObjectIdentityMap ids,
			JObject op,
			AffTransactionPlan plan,
			List<Mutation> mutations)
		{
			object target = ResolveTarget(chart, ids, op);
			bool cascade = op["Cascade"] != null && (bool)op["Cascade"];

			if (target is ArcArc)
			{
				ArcArc arc = (ArcArc)target;
				if (!cascade && arc.ArcTaps.Count > 0) throw new Exception("Arc has ArcTaps; cascade is required");
				if (cascade)
				{
					foreach (ArcArcTap arctap in arc.ArcTaps.ToList())
					{
						AddDeleteArctap(chart, ids, arctap, plan, mutations);
					}
				}
				AddDeleteArc(chart, ids, arc, plan, mutations);
				return;
			}

			if (target is ArcArcTap)
			{
				AddDeleteArctap(chart, ids, (ArcArcTap)target, plan, mutations);
				return;
			}

			if (target is ArcTimingGroup)
			{
				ArcTimingGroup group = (ArcTimingGroup)target;
				List<object> children = ChildObjectsOf(chart, group);
				if (!cascade && children.Count > 0) throw new Exception("TimingGroup is not empty; cascade is required");
				if (cascade)
				{
					foreach (object child in children)
					{
						DeleteObject(chart, ids, child, plan, mutations);
					}
				}

				int index = chart.TimingGroups.IndexOf(group);
				mutations.Add(new Mutation(
					delegate { ArcTimingManager.Instance.RemoveTimingGroup(group); },
					delegate { group.Id = index + 1; ArcTimingManager.Instance.AddTimingGroup(group); }));
				plan.DeletedIds.Add(ids.EnsureId(group));
				return;
			}

			DeleteObject(chart, ids, target, plan, mutations);
		}

		private static void DeleteObject(
			ArcChart chart,
			ObjectIdentityMap ids,
			object target,
			AffTransactionPlan plan,
			List<Mutation> mutations)
		{
			if (target is ArcArc)
			{
				ArcArc arc = (ArcArc)target;
				foreach (ArcArcTap arctap in arc.ArcTaps.ToList()) AddDeleteArctap(chart, ids, arctap, plan, mutations);
				AddDeleteArc(chart, ids, arc, plan, mutations);
			}
			else if (target is ArcArcTap) AddDeleteArctap(chart, ids, (ArcArcTap)target, plan, mutations);
			else if (target is ArcTap) AddDeleteTap(chart, ids, (ArcTap)target, plan, mutations);
			else if (target is ArcHold) AddDeleteHold(chart, ids, (ArcHold)target, plan, mutations);
			else if (target is ArcTiming) AddDeleteTiming(chart, ids, (ArcTiming)target, plan, mutations);
			else if (target is ArcCamera) AddDeleteCamera(chart, ids, (ArcCamera)target, plan, mutations);
			else if (target is ArcSceneControl) AddDeleteScene(chart, ids, (ArcSceneControl)target, plan, mutations);
			else throw new Exception("cannot delete object");
		}

		private static void AddDeleteTap(ArcChart chart, ObjectIdentityMap ids, ArcTap tap, AffTransactionPlan plan, List<Mutation> mutations)
		{
			int index = chart.Taps.IndexOf(tap);
			mutations.Add(new Mutation(
				delegate { Deselect(tap); RemoveTap(chart, tap); },
				delegate { tap.Instantiate(); chart.Taps.Insert(Math.Min(index, chart.Taps.Count), tap); }));
			plan.DeletedIds.Add(ids.EnsureId(tap));
		}

		private static void AddDeleteHold(ArcChart chart, ObjectIdentityMap ids, ArcHold hold, AffTransactionPlan plan, List<Mutation> mutations)
		{
			int index = chart.Holds.IndexOf(hold);
			mutations.Add(new Mutation(
				delegate { Deselect(hold); RemoveHold(chart, hold); },
				delegate { hold.Instantiate(); chart.Holds.Insert(Math.Min(index, chart.Holds.Count), hold); }));
			plan.DeletedIds.Add(ids.EnsureId(hold));
		}

		private static void AddDeleteArc(ArcChart chart, ObjectIdentityMap ids, ArcArc arc, AffTransactionPlan plan, List<Mutation> mutations)
		{
			int index = chart.Arcs.IndexOf(arc);
			mutations.Add(new Mutation(
				delegate { Deselect(arc); RemoveArc(chart, arc); },
				delegate { arc.Instantiate(); chart.Arcs.Insert(Math.Min(index, chart.Arcs.Count), arc); }));
			plan.DeletedIds.Add(ids.EnsureId(arc));
		}

		private static void AddDeleteArctap(ArcChart chart, ObjectIdentityMap ids, ArcArcTap arctap, AffTransactionPlan plan, List<Mutation> mutations)
		{
			ArcArc parent = arctap.Arc;
			int index = parent != null ? parent.ArcTaps.IndexOf(arctap) : -1;
			mutations.Add(new Mutation(
				delegate { Deselect(arctap); if (parent != null) parent.RemoveArcTap(arctap); },
				delegate { if (parent != null) { parent.AddArcTap(arctap); } }));
			plan.DeletedIds.Add(ids.EnsureId(arctap));
		}

		private static void AddDeleteTiming(ArcChart chart, ObjectIdentityMap ids, ArcTiming timing, AffTransactionPlan plan, List<Mutation> mutations)
		{
			List<ArcTiming> list = TimingListContaining(chart, timing);
			int index = list.IndexOf(timing);
			mutations.Add(new Mutation(
				delegate { list.Remove(timing); },
				delegate { list.Insert(Math.Min(index, list.Count), timing); }));
			plan.DeletedIds.Add(ids.EnsureId(timing));
		}

		private static void AddDeleteCamera(ArcChart chart, ObjectIdentityMap ids, ArcCamera camera, AffTransactionPlan plan, List<Mutation> mutations)
		{
			int index = chart.Cameras.IndexOf(camera);
			mutations.Add(new Mutation(
				delegate { chart.Cameras.Remove(camera); },
				delegate { chart.Cameras.Insert(Math.Min(index, chart.Cameras.Count), camera); }));
			plan.DeletedIds.Add(ids.EnsureId(camera));
		}

		private static void AddDeleteScene(ArcChart chart, ObjectIdentityMap ids, ArcSceneControl scene, AffTransactionPlan plan, List<Mutation> mutations)
		{
			int index = chart.SceneControl.IndexOf(scene);
			mutations.Add(new Mutation(
				delegate { chart.SceneControl.Remove(scene); },
				delegate { chart.SceneControl.Insert(Math.Min(index, chart.SceneControl.Count), scene); }));
			plan.DeletedIds.Add(ids.EnsureId(scene));
		}

		private static void PlanUpdate(
			ArcChart chart,
			ObjectIdentityMap ids,
			JObject op,
			AffTransactionPlan plan,
			List<Mutation> mutations)
		{
			object target = ResolveTarget(chart, ids, op);
			string expected = (string)op["ExpectedKind"];
			if (!string.IsNullOrEmpty(expected) &&
				!string.Equals(expected, AffObjectCodec.KindOf(target), StringComparison.OrdinalIgnoreCase))
			{
				throw new Exception("kind mismatch: expected " + expected);
			}

			JObject changes = op["Changes"] as JObject;
			if (changes == null) throw new Exception("update requires Changes");
			JObject data = changes["Data"] as JObject ?? new JObject();

			if (target is ArcTap)
			{
				ArcTap tap = (ArcTap)target;
				ArcTap old = (ArcTap)tap.Clone();
				ArcTap next = (ArcTap)tap.Clone();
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
				ArcHold old = (ArcHold)hold.Clone();
				ArcHold next = (ArcHold)hold.Clone();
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
				ArcArc old = (ArcArc)arc.Clone();
				float? oldSmoothness = arc.Smoothness;
				ArcArc next = (ArcArc)arc.Clone();
				ApplyCommon(changes, next);
				ApplyArcData(data, next);
				mutations.Add(new Mutation(
					delegate { arc.Assign(next); arc.Smoothness = next.Smoothness; },
					delegate { arc.Assign(old); arc.Smoothness = oldSmoothness; }));
			}
			else if (target is ArcArcTap)
			{
				ArcArcTap arctap = (ArcArcTap)target;
				ArcArcTap old = (ArcArcTap)arctap.Clone();
				ArcArcTap next = (ArcArcTap)arctap.Clone();
				ApplyCommon(changes, next);
				mutations.Add(new Mutation(
					delegate { arctap.Assign(next); arctap.Relocate(); },
					delegate { arctap.Assign(old); arctap.Relocate(); }));
			}
			else if (target is ArcTiming)
			{
				ArcTiming timing = (ArcTiming)target;
				ArcTiming old = (ArcTiming)timing.Clone();
				ArcTiming next = (ArcTiming)timing.Clone();
				ApplyCommon(changes, next);
				if (data["Bpm"] != null) next.Bpm = RequiredFloat(data, "Bpm");
				if (data["BeatsPerLine"] != null) next.BeatsPerLine = RequiredFloat(data, "BeatsPerLine");
				AddAssignMutation(mutations, timing, old, next);
			}
			else if (target is ArcCamera)
			{
				ArcCamera camera = (ArcCamera)target;
				ArcCamera old = (ArcCamera)camera.Clone();
				ArcCamera next = (ArcCamera)camera.Clone();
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
				SceneSnapshot old = SceneSnapshot.Capture(scene);
				RawAffSceneControl raw = new RawAffSceneControl
				{
					Timing = scene.Timing,
					Type = (string)data["RawType"] ?? scene.RawType,
					Params = data["Params"] != null ? ParseRawParams(data["Params"] as JArray) : scene.RawParams
				};
				ArcSceneControl next = new ArcSceneControl(raw, scene.TimingGroup);
				ApplyCommon(changes, next);
				SceneSnapshot nextSnapshot = SceneSnapshot.Capture(next);
				mutations.Add(new Mutation(
					delegate { nextSnapshot.Restore(scene); },
					delegate { old.Restore(scene); }));
			}
			else if (target is ArcTimingGroup)
			{
				ArcTimingGroup group = (ArcTimingGroup)target;
				GroupSnapshot old = GroupSnapshot.Capture(group);
				ArcTimingGroup temp = new ArcTimingGroup();
				temp.ApplyAttributes((string)data["Attributes"] ?? group.Attributes);
				GroupSnapshot next = GroupSnapshot.Capture(temp);
				mutations.Add(new Mutation(
					delegate { next.Restore(group); },
					delegate { old.Restore(group); }));
			}
			else
			{
				throw new Exception("cannot update object");
			}

			plan.UpsertedIds.Add(ids.EnsureId(target));
		}

		private static void PlanMove(
			ArcChart chart,
			ObjectIdentityMap ids,
			JObject op,
			AffTransactionPlan plan,
			List<Mutation> mutations)
		{
			object target = ResolveTarget(chart, ids, op);
			if (op["ParentId"] != null || op["ParentRef"] != null)
			{
				ArcArcTap arctap = target as ArcArcTap;
				if (arctap == null) throw new Exception("ParentId is only valid for ArcTap");
				ArcArc oldParent = arctap.Arc;
				ArcArc newParent = ResolveParent(chart, ids, plan.CreatedByRef, op) as ArcArc;
				if (newParent == null) throw new Exception("new parent is not an Arc");
				if (arctap.Timing < newParent.Timing || arctap.Timing > newParent.EndTiming)
				{
					throw new Exception("ArcTap is outside the new Arc timing range");
				}
				if (oldParent == newParent) return;

				mutations.Add(new Mutation(
					delegate { oldParent.RemoveArcTap(arctap); newParent.AddArcTap(arctap); },
					delegate { newParent.RemoveArcTap(arctap); oldParent.AddArcTap(arctap); }));
				plan.UpsertedIds.Add(ids.EnsureId(arctap));
				return;
			}

			ArcTimingGroup oldGroup = AffObjectCodec.TimingGroupOf(target, chart);
			ArcTimingGroup newGroup = ResolveTimingGroup(chart, ids, plan.CreatedByRef, op);
			if (oldGroup == newGroup) return;

			ArcTiming timing = target as ArcTiming;
			if (timing != null)
			{
				List<ArcTiming> oldList = TimingList(chart, oldGroup);
				List<ArcTiming> newList = TimingList(chart, newGroup);
				mutations.Add(new Mutation(
					delegate { oldList.Remove(timing); newList.Add(timing); },
					delegate { newList.Remove(timing); oldList.Add(timing); }));
				plan.UpsertedIds.Add(ids.EnsureId(timing));
				return;
			}

			if (!(target is ArcTap) &&
				!(target is ArcHold) &&
				!(target is ArcArc) &&
				!(target is ArcCamera) &&
				!(target is ArcSceneControl))
			{
				throw new Exception("object cannot be moved between TimingGroups");
			}
			mutations.Add(new Mutation(
				delegate { SetTimingGroup(target, newGroup); },
				delegate { SetTimingGroup(target, oldGroup); }));
			plan.UpsertedIds.Add(ids.EnsureId(target));
		}

		private static void SetTimingGroup(object target, ArcTimingGroup group)
		{
			ArcTap tap = target as ArcTap;
			if (tap != null) { tap.TimingGroup = group; return; }
			ArcHold hold = target as ArcHold;
			if (hold != null) { hold.TimingGroup = group; return; }
			ArcArc arc = target as ArcArc;
			if (arc != null) { arc.TimingGroup = group; return; }
			ArcCamera camera = target as ArcCamera;
			if (camera != null) { camera.TimingGroup = group; return; }
			ArcSceneControl scene = target as ArcSceneControl;
			if (scene != null) { scene.TimingGroup = group; return; }
			throw new Exception("object cannot change TimingGroup");
		}

		private static List<ArcNote> PlanSelection(
			ArcChart chart,
			ObjectIdentityMap ids,
			JObject policy,
			List<ArcNote> before,
			Dictionary<string, object> created)
		{
			string mode = policy != null ? (string)policy["Mode"] : "preserve";
			mode = (mode ?? "preserve").ToLowerInvariant();

            if (mode == "selectcreatedlongnotes")
            {
                return before.Concat(created.Values.OfType<ArcNote>()
                    .Where(v => v is ArcArc || v is ArcHold)).Distinct().ToList();
            }

            if (mode == "selectcreated" || mode == "selectcreatedarcs")
			{
				IEnumerable<object> values = created.Values;
				if (mode == "selectcreatedarcs") values = values.Where(v => v is ArcArc);
				return values.OfType<ArcNote>().ToList();
			}

			if (mode == "explicit")
			{
				List<ArcNote> result = new List<ArcNote>();
				JArray array = policy["Ids"] as JArray;
				if (array != null)
				{
					foreach (JToken token in array)
					{
						object value;
						if (!ids.TryGetObject((long)token, out value)) continue;
						ArcNote note = value as ArcNote;
						if (note != null && AffObjectCodec.IsAlive(note, chart)) result.Add(note);
					}
				}
				return result;
			}

			return before.ToList();
		}

		private static object ResolveTarget(ArcChart chart, ObjectIdentityMap ids, JObject op)
		{
			JToken token = op["Id"];
			if (token == null) throw new Exception("operation requires Id");
			object value;
			if (!ids.TryGetObject((long)token, out value) || !AffObjectCodec.IsAlive(value, chart))
			{
				throw new Exception("object not found: " + token);
			}
			return value;
		}

		private static object ResolveParent(
			ArcChart chart,
			ObjectIdentityMap ids,
			Dictionary<string, object> refs,
			JObject op)
		{
			if (op["ParentRef"] != null)
			{
				string reference = (string)op["ParentRef"];
				object value;
				if (!refs.TryGetValue(reference, out value)) throw new Exception("unknown ParentRef: " + reference);
				return value;
			}

			if (op["ParentId"] != null)
			{
				object value;
				if (!ids.TryGetObject((long)op["ParentId"], out value) || !AffObjectCodec.IsAlive(value, chart))
				{
					throw new Exception("unknown ParentId: " + op["ParentId"]);
				}
				return value;
			}

			return null;
		}

		private static ArcTimingGroup ResolveTimingGroup(
			ArcChart chart,
			ObjectIdentityMap ids,
			Dictionary<string, object> refs,
			JObject op)
		{
			if (op["TimingGroupRef"] != null)
			{
				string reference = (string)op["TimingGroupRef"];
				object value;
				if (!refs.TryGetValue(reference, out value)) throw new Exception("unknown TimingGroupRef: " + reference);
				ArcTimingGroup group = value as ArcTimingGroup;
				if (group == null) throw new Exception("TimingGroupRef is not a TimingGroup");
				return group;
			}

			if (op["TimingGroupId"] != null)
			{
				object value;
				if (!ids.TryGetObject((long)op["TimingGroupId"], out value) || !AffObjectCodec.IsAlive(value, chart))
				{
					throw new Exception("unknown TimingGroupId: " + op["TimingGroupId"]);
				}
				ArcTimingGroup group = value as ArcTimingGroup;
				if (group == null) throw new Exception("TimingGroupId is not a TimingGroup");
				return group;
			}

			return null;
		}

		private static List<object> ChildObjectsOf(ArcChart chart, ArcTimingGroup group)
		{
			List<object> result = new List<object>();
			result.AddRange(group.Timings.Cast<object>());
			result.AddRange(chart.Taps.Where(v => v.TimingGroup == group).Cast<object>());
			result.AddRange(chart.Holds.Where(v => v.TimingGroup == group).Cast<object>());
			result.AddRange(chart.Arcs.Where(v => v.TimingGroup == group).Cast<object>());
			result.AddRange(chart.Cameras.Where(v => v.TimingGroup == group).Cast<object>());
			result.AddRange(chart.SceneControl.Where(v => v.TimingGroup == group).Cast<object>());
			return result;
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
				delegate { target.Assign(newValues); },
				delegate { target.Assign(oldValues); }));
		}

		private static void Deselect(ArcNote note)
		{
			if (AdeSelectionManager.Instance != null) AdeSelectionManager.Instance.DeselectNote(note);
		}

		private static void AddTap(ArcChart chart, ArcTap tap)
		{
			tap.Instantiate();
			chart.Taps.Add(tap);
		}

		private static void RemoveTap(ArcChart chart, ArcTap tap)
		{
			chart.Taps.Remove(tap);
			tap.Destroy();
		}

		private static void AddHold(ArcChart chart, ArcHold hold)
		{
			hold.Instantiate();
			chart.Holds.Add(hold);
		}

		private static void RemoveHold(ArcChart chart, ArcHold hold)
		{
			chart.Holds.Remove(hold);
			hold.Destroy();
		}

		private static void AddArc(ArcChart chart, ArcArc arc)
		{
			arc.Instantiate();
			chart.Arcs.Add(arc);
		}

		private static void RemoveArc(ArcChart chart, ArcArc arc)
		{
			chart.Arcs.Remove(arc);
			arc.Destroy();
		}

		private static List<ArcTiming> TimingList(ArcChart chart, ArcTimingGroup group)
		{
			return group != null ? group.Timings : chart.Timings;
		}

		private static List<ArcTiming> TimingListContaining(ArcChart chart, ArcTiming timing)
		{
			if (chart.Timings.Contains(timing)) return chart.Timings;
			foreach (ArcTimingGroup group in chart.TimingGroups)
			{
				if (group.Timings.Contains(timing)) return group.Timings;
			}
			throw new Exception("Timing is not in any list");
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
			if (token == null) throw new Exception("missing integer field: " + name);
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
			if (token == null) throw new Exception("missing number field: " + name);
			float value = (float)token;
			if (float.IsNaN(value) || float.IsInfinity(value)) throw new Exception("invalid number: " + name);
			return value;
		}

		private static float? OptionalNullableFloat(JObject obj, string name)
		{
			JToken token = obj[name];
			return token == null || token.Type == JTokenType.Null ? (float?)null : (float)token;
		}

		private static void RequireTrack(int track)
		{
			if (track < 0 || track > 5) throw new Exception("Track must be between 0 and 5");
		}

		private sealed class SceneSnapshot
		{
			private SceneControlType type;
			private bool enable;
			private float duration;
			private int trackDisplayValue;
			private string rawType;
			private List<IRawAffValue> rawParams;
			private ArcTimingGroup timingGroup;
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
					timingGroup = scene.TimingGroup,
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
				scene.TimingGroup = timingGroup;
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
