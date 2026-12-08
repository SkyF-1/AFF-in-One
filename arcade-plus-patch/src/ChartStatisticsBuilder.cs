using System;
using System.Collections.Generic;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;

namespace AFFinOne.AoBridge
{
	/// <summary>
	/// 把 A+ 当前谱面整理成统计快照。
	/// </summary>
	/// <remarks>
	/// 物量所需的判定点由 A+ 自己计算：这里只读取 <c>JudgeTimings</c>、
	/// <c>ArcTaps</c> 和各类标记，不在插件里重写 BPM/密度公式。
	/// </remarks>
	internal static class ChartStatisticsBuilder
	{
		public static JObject Build(
			ArcChart chart,
			ArcGameplayManager manager,
			string chartId,
			long revision,
			string affPath,
			int difficulty)
		{
			JObject metadata = new JObject();
			if (chart.AdditionalMetadata != null)
			{
				foreach (KeyValuePair<string, string> pair in chart.AdditionalMetadata)
				{
					metadata[pair.Key] = pair.Value;
				}
			}

			JArray objects = new JArray();
			foreach (ArcTap tap in TapsOf(chart)) objects.Add(TapJson(tap));
			foreach (ArcHold hold in HoldsOf(chart)) objects.Add(HoldJson(hold));
			foreach (ArcArc arc in ArcsOf(chart)) objects.Add(ArcJson(arc));

			foreach (ArcTiming timing in chart.Timings) objects.Add(TimingJson(timing));
			foreach (ArcTimingGroup group in chart.TimingGroups)
			{
				foreach (ArcTiming timing in group.Timings) objects.Add(TimingJson(timing));
				objects.Add(new JObject
				{
					["Kind"] = "timinggroup",
					["NoInput"] = group.NoInput,
					["Attributes"] = group.Attributes ?? ""
				});
			}

			foreach (ArcCamera camera in chart.Cameras) objects.Add(SimpleJson("camera", camera.Timing));
			foreach (ArcSceneControl sceneControl in chart.SceneControl)
			{
				objects.Add(SimpleJson("scenecontrol", sceneControl.Timing));
			}

			return new JObject
			{
				["ChartId"] = chartId,
				["Revision"] = revision,
				["AffPath"] = affPath,
				["Difficulty"] = difficulty,
				["ChartLoaded"] = true,
				["ChartLength"] = manager != null ? manager.Length : 0,
				["AudioOffset"] = chart.AudioOffset,
				["TimingPointDensityFactor"] = chart.TimingPointDensityFactor,
				["Metadata"] = metadata,
				["Objects"] = objects
			};
		}

		private static JObject TapJson(ArcTap tap)
		{
			return new JObject
			{
				["Kind"] = "tap",
				["Timing"] = tap.Timing,
				["Track"] = tap.Track,
				["NoInput"] = tap.NoInput()
			};
		}

		private static JObject HoldJson(ArcHold hold)
		{
			EnsureJudgeTimings(hold);
			return new JObject
			{
				["Kind"] = "hold",
				["Timing"] = hold.Timing,
				["EndTiming"] = hold.EndTiming,
				["Track"] = hold.Track,
				["NoInput"] = hold.NoInput(),
				["JudgeTimings"] = IntArray(hold.JudgeTimings)
			};
		}

		private static JObject ArcJson(ArcArc arc)
		{
			EnsureJudgeTimings(arc);

			JArray arcTaps = new JArray();
			foreach (ArcArcTap arcTap in arc.ArcTaps) arcTaps.Add(arcTap.Timing);

			return new JObject
			{
				["Kind"] = "arc",
				["Timing"] = arc.Timing,
				["EndTiming"] = arc.EndTiming,
				["ArcColor"] = arc.Color,
				["LineType"] = AffObjectCodec.LineTypeName(arc.LineType),
				["CurveType"] = AffObjectCodec.CurveTypeName(arc.CurveType),
				["Effect"] = arc.Effect ?? "none",
				["NoInput"] = arc.NoInput(),
				["Designant"] = arc.Designant,
				["IsVoid"] = arc.IsVoid,
				["IsVariousSizedArctap"] = arc.IsVariousSizedArctap,
				["JudgeTimings"] = IntArray(arc.JudgeTimings),
				["ArcTapTimings"] = arcTaps
			};
		}

		private static JObject TimingJson(ArcTiming timing)
		{
			return new JObject
			{
				["Kind"] = "timing",
				["Timing"] = timing.Timing,
				["Bpm"] = timing.Bpm,
				["BeatsPerLine"] = timing.BeatsPerLine
			};
		}

		private static JObject SimpleJson(string kind, int timing)
		{
			return new JObject
			{
				["Kind"] = kind,
				["Timing"] = timing
			};
		}

		private static JArray IntArray(List<int> values)
		{
			JArray array = new JArray();
			for (int i = 0; i < values.Count; i++) array.Add(values[i]);
			return array;
		}

		private static void EnsureJudgeTimings(ArcHold hold)
		{
			if (hold.JudgeTimings.Count != 0) return;
			try
			{
				hold.CalculateJudgeTimings();
			}
			catch (Exception)
			{
				// 判定点由 A+ 计算；个别状态下取不到时保留空列表，不阻断其它统计。
			}
		}

		private static void EnsureJudgeTimings(ArcArc arc)
		{
			if (arc.JudgeTimings.Count != 0 || arc.IsVoid || arc.EndTiming == arc.Timing) return;
			try
			{
				arc.CalculateJudgeTimings();
			}
			catch (Exception)
			{
				// 同上。
			}
		}

		// A+ 的计分使用各个 NoteManager 的列表；加载后它们与 chart 列表是同一引用，
		// 这里优先使用管理器列表，确保统计与 A+ 的实际判定一致。
		private static List<ArcTap> TapsOf(ArcChart chart)
		{
			ArcTapNoteManager manager = ArcTapNoteManager.Instance;
			return manager != null ? manager.Taps : chart.Taps;
		}

		private static List<ArcHold> HoldsOf(ArcChart chart)
		{
			ArcHoldNoteManager manager = ArcHoldNoteManager.Instance;
			return manager != null ? manager.Holds : chart.Holds;
		}

		private static List<ArcArc> ArcsOf(ArcChart chart)
		{
			ArcArcManager manager = ArcArcManager.Instance;
			return manager != null ? manager.Arcs : chart.Arcs;
		}
	}
}
