using System;
using Ao.Bridge;
using System.Collections.Generic;
using System.Linq;
using Arcade.Aff;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;

namespace AFFinOne.AoBridge
{
	/// <summary>A+ 运行时对象与协议 DTO 之间的转换。</summary>
	internal static class AffObjectCodec
	{
		public static string KindOf(object value)
		{
			if (value is ArcTap) return "tap";
			if (value is ArcHold) return "hold";
			if (value is ArcArc) return "arc";
			if (value is ArcArcTap) return "arctap";
			if (value is ArcTiming) return "timing";
			if (value is ArcCamera) return "camera";
			if (value is ArcSceneControl) return "scenecontrol";
			if (value is ArcTimingGroup) return "timinggroup";
			return null;
		}

		public static int SortRank(object value)
		{
			if (value is ArcTiming) return 0;
			if (value is ArcTap) return 1;
			if (value is ArcHold) return 2;
			if (value is ArcArc) return 3;
			if (value is ArcArcTap) return 4;
			if (value is ArcCamera) return 5;
			if (value is ArcSceneControl) return 6;
			if (value is ArcTimingGroup) return 7;
			return 99;
		}

		public static int? TimingOf(object value)
		{
			ArcEvent ev = value as ArcEvent;
			return ev != null ? (int?)ev.Timing : null;
		}

		public static int? EndTimingOf(object value)
		{
			ArcArc arc = value as ArcArc;
			if (arc != null) return arc.EndTiming;
			ArcHold hold = value as ArcHold;
			if (hold != null) return hold.EndTiming;
			return null;
		}

		public static IEnumerable<object> AllObjects(ArcChart chart)
		{
			if (chart == null) yield break;

			foreach (ArcTimingGroup group in chart.TimingGroups) yield return group;
			foreach (ArcTimingGroup group in chart.TimingGroups)
			{
				foreach (ArcTiming timing in group.Timings) yield return timing;
			}
			foreach (ArcTiming timing in chart.Timings) yield return timing;
			foreach (ArcTap tap in chart.Taps) yield return tap;
			foreach (ArcHold hold in chart.Holds) yield return hold;
			foreach (ArcArc arc in chart.Arcs)
			{
				yield return arc;
				foreach (ArcArcTap arctap in arc.ArcTaps)
					if (arctap.Arc == arc) yield return arctap;
			}
			foreach (ArcCamera camera in chart.Cameras) yield return camera;
			foreach (ArcSceneControl sceneControl in chart.SceneControl) yield return sceneControl;
		}

		// 短查询避免建表，大批量请求只扫描一次当前谱面。索引绝不跨主线程操作复用。
		public static Func<object, bool> Membership(ArcChart chart, int count)
		{
			if (count <= 8) return value => IsAlive(value, chart);
			return new HashSet<object>(AllObjects(chart)).Contains;
		}

		public static bool IsAlive(object value, ArcChart chart)
		{
			if (value == null || chart == null) return false;

			ArcArcTap arctap = value as ArcArcTap;
			if (arctap != null) return arctap.Arc != null && chart.Arcs.Contains(arctap.Arc) && arctap.Arc.ArcTaps.Contains(arctap);
			if (value is ArcArc) return chart.Arcs.Contains((ArcArc)value);
			if (value is ArcTap) return chart.Taps.Contains((ArcTap)value);
			if (value is ArcHold) return chart.Holds.Contains((ArcHold)value);
			if (value is ArcCamera) return chart.Cameras.Contains((ArcCamera)value);
			if (value is ArcSceneControl) return chart.SceneControl.Contains((ArcSceneControl)value);
			if (value is ArcTimingGroup) return chart.TimingGroups.Contains((ArcTimingGroup)value);

			ArcTiming timing = value as ArcTiming;
			if (timing != null)
			{
				if (chart.Timings.Contains(timing)) return true;
				foreach (ArcTimingGroup group in chart.TimingGroups)
				{
					if (group.Timings.Contains(timing)) return true;
				}
			}

			return false;
		}

		public static long? ParentIdOf(object value, ObjectIdentityMap ids)
		{
			ArcArcTap arctap = value as ArcArcTap;
			return arctap != null && arctap.Arc != null ? (long?)ids.EnsureId(arctap.Arc) : null;
		}

		// ArcTiming 不持有组引用。按本次请求延迟建立反向索引，批量序列化时避免逐个搜索所有组。
		internal sealed class TimingIndex
		{
			private Dictionary<ArcTiming, ArcTimingGroup> owners;
			public ArcTimingGroup Find(ArcChart chart, ArcTiming timing)
			{
				if (owners == null)
				{
					owners = new Dictionary<ArcTiming, ArcTimingGroup>();
					foreach (var group in chart.TimingGroups)
						foreach (var item in group.Timings) owners[item] = group;
				}
				owners.TryGetValue(timing, out var owner);
				return owner;
			}
		}

		public static long? TimingGroupIdOf(object value, ArcChart chart, ObjectIdentityMap ids, TimingIndex index = null)
		{
			ArcTimingGroup group = value is ArcTiming timing && index != null ? index.Find(chart, timing) : TimingGroupOf(value, chart);
			return group != null ? (long?)ids.EnsureId(group) : null;
		}

		public static ArcTimingGroup TimingGroupOf(object value, ArcChart chart)
		{
			IHasTimingGroup hasGroup = value as IHasTimingGroup;
			if (hasGroup != null) return hasGroup.TimingGroup;

			ArcTiming timing = value as ArcTiming;
			if (timing != null)
			{
				if (chart != null)
				{
					foreach (ArcTimingGroup group in chart.TimingGroups)
					{
						if (group.Timings.Contains(timing)) return group;
					}
				}
			}

			return null;
		}

		public static JObject ToJson(object value, ArcChart chart, ObjectIdentityMap ids, TimingIndex index = null)
		{
			string kind = KindOf(value);
			if (kind == null) throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unsupported object type: " + value.GetType().Name);

			JObject json = new JObject
			{
				["Id"] = ids.EnsureId(value),
				["Kind"] = kind
			};

			int? timing = TimingOf(value);
			if (timing.HasValue) json["Timing"] = timing.Value;

			int? endTiming = EndTimingOf(value);
			if (endTiming.HasValue) json["EndTiming"] = endTiming.Value;

			long? parentId = ParentIdOf(value, ids);
			if (parentId.HasValue) json["ParentId"] = parentId.Value;

			long? timingGroupId = TimingGroupIdOf(value, chart, ids, index);
			if (timingGroupId.HasValue) json["TimingGroupId"] = timingGroupId.Value;

			json["Data"] = DataOf(value);
			return json;
		}

		public static string CurveTypeName(ArcCurveType value)
		{
			switch (value)
			{
				case ArcCurveType.B: return "b";
				case ArcCurveType.S: return "s";
				case ArcCurveType.Si: return "si";
				case ArcCurveType.So: return "so";
				case ArcCurveType.SiSi: return "sisi";
				case ArcCurveType.SiSo: return "siso";
				case ArcCurveType.SoSi: return "sosi";
				case ArcCurveType.SoSo: return "soso";
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unknown curve type");
			}
		}

		public static ArcCurveType ParseCurveType(string value)
		{
			switch ((value ?? "").ToLowerInvariant())
			{
				case "b": return ArcCurveType.B;
				case "s": return ArcCurveType.S;
				case "si": return ArcCurveType.Si;
				case "so": return ArcCurveType.So;
				case "sisi": return ArcCurveType.SiSi;
				case "siso": return ArcCurveType.SiSo;
				case "sosi": return ArcCurveType.SoSi;
				case "soso": return ArcCurveType.SoSo;
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid CurveType: " + value);
			}
		}

		public static string LineTypeName(ArcLineType value)
		{
			switch (value)
			{
				case ArcLineType.TrueIsVoid: return "true";
				case ArcLineType.FalseNotVoid: return "false";
				case ArcLineType.Designant: return "designant";
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unknown line type");
			}
		}

		public static ArcLineType ParseLineType(string value)
		{
			switch ((value ?? "").ToLowerInvariant())
			{
				case "true": return ArcLineType.TrueIsVoid;
				case "false": return ArcLineType.FalseNotVoid;
				case "designant": return ArcLineType.Designant;
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid LineType: " + value);
			}
		}

		public static string CameraTypeName(CameraEaseType value)
		{
			switch (value)
			{
				case CameraEaseType.L: return "l";
				case CameraEaseType.Qi: return "qi";
				case CameraEaseType.Qo: return "qo";
				case CameraEaseType.Reset: return "reset";
				case CameraEaseType.S: return "s";
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unknown camera type");
			}
		}

		public static CameraEaseType ParseCameraType(string value)
		{
			switch ((value ?? "").ToLowerInvariant())
			{
				case "l": return CameraEaseType.L;
				case "qi": return CameraEaseType.Qi;
				case "qo": return CameraEaseType.Qo;
				case "reset": return CameraEaseType.Reset;
				case "s": return CameraEaseType.S;
				default: throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid CameraType: " + value);
			}
		}

		private static JObject DataOf(object value)
		{
			ArcTap tap = value as ArcTap;
			if (tap != null) return new JObject { ["Track"] = tap.Track };

			ArcHold hold = value as ArcHold;
			if (hold != null) return new JObject { ["Track"] = hold.Track };

			ArcArc arc = value as ArcArc;
			if (arc != null)
			{
				JObject data = new JObject
				{
					["XStart"] = arc.XStart,
					["YStart"] = arc.YStart,
					["XEnd"] = arc.XEnd,
					["YEnd"] = arc.YEnd,
					["CurveType"] = CurveTypeName(arc.CurveType),
					["Color"] = arc.Color,
					["Effect"] = arc.Effect,
					["LineType"] = LineTypeName(arc.LineType)
				};
				if (arc.Smoothness.HasValue) data["Smoothness"] = arc.Smoothness.Value;
				return data;
			}

			ArcTiming timing = value as ArcTiming;
			if (timing != null)
			{
				return new JObject
				{
					["Bpm"] = timing.Bpm,
					["BeatsPerLine"] = timing.BeatsPerLine
				};
			}

			ArcCamera camera = value as ArcCamera;
			if (camera != null)
			{
				return new JObject
				{
					["MoveX"] = camera.Move.x,
					["MoveY"] = camera.Move.y,
					["MoveZ"] = camera.Move.z,
					["RotateX"] = camera.Rotate.x,
					["RotateY"] = camera.Rotate.y,
					["RotateZ"] = camera.Rotate.z,
					["CameraType"] = CameraTypeName(camera.CameraType),
					["Duration"] = camera.Duration
				};
			}

			ArcSceneControl scene = value as ArcSceneControl;
			if (scene != null)
			{
				RawAffSceneControl raw = scene.IntoRawItem() as RawAffSceneControl;
				JArray parameters = new JArray();
				if (raw != null && raw.Params != null)
				{
					foreach (IRawAffValue parameter in raw.Params)
					{
						JObject item = new JObject();
						if (parameter is RawAffInt)
						{
							item["Type"] = "int";
							item["Value"] = ((RawAffInt)parameter).data;
						}
						else if (parameter is RawAffFloat)
						{
							item["Type"] = "float";
							item["Value"] = ((RawAffFloat)parameter).data;
						}
						else if (parameter is RawAffWord)
						{
							item["Type"] = "word";
							item["Value"] = ((RawAffWord)parameter).data;
						}
						else
						{
							item["Type"] = "unknown";
							item["Value"] = parameter.ToString();
						}

						parameters.Add(item);
					}
				}

				return new JObject
				{
					["RawType"] = raw != null ? raw.Type : "unknown",
					["Params"] = parameters
				};
			}

			ArcTimingGroup group = value as ArcTimingGroup;
			if (group != null) return new JObject { ["Attributes"] = group.Attributes ?? "" };

			if (value is ArcArcTap) return new JObject();
			throw new BridgeFault(BridgeErrorCode.InvalidRequest, "unsupported object type: " + value.GetType().Name);
		}
	}
}
