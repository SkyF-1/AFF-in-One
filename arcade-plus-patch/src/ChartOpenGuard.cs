using System;
using System.IO;
using System.Linq;
using Arcade.Aff;
using Arcade.Compose;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json;

namespace AFFinOne.AoBridge
{
	// 只在 A+ 主线程准备换谱时执行。所有解析和序列化均使用宿主实现，不向 aff 写入数据。
	internal static class ChartOpenGuard
	{
		private static RawAffChart ReadRaw(string path)
		{
			if (!File.ReadLines(path).Any(line => line == "-"))
				throw new InvalidDataException("谱面缺少正文分隔行，已取消打开。");
			RawAffChart raw = ArcaeaFileFormat.ParseFromPath(path);
			if (raw == null || raw.error.Count != 0)
				throw new InvalidDataException("谱面解析失败，已取消打开。 " + raw?.error.FirstOrDefault());
			return raw;
		}

		internal static ArcChart ReadChart(string path) => new ArcChart(ReadRaw(path));

		internal static void ValidateTarget(string folder, int difficulty)
		{
			ReadRaw(Path.Combine(folder, difficulty + ".aff"));
			if (!new[] { difficulty.ToString(), "base" }.Any(name =>
				new[] { ".ogg", ".mp3", ".wav" }.Any(ext => File.Exists(Path.Combine(folder, name + ext)))))
				throw new FileNotFoundException("未找到目标谱面可用的音频文件。");

			// A+ 的 LoadMetadata 读取失败时会新建元数据，已有文件须先验证。
			string path = Path.Combine(folder, "Arcade", "Project.arcade");
			if (File.Exists(path) &&
				JsonConvert.DeserializeObject<ArcadeProjectMetadata>(File.ReadAllText(path))?.Difficulties == null)
				throw new InvalidDataException("工程元信息无效，已取消打开。");
		}

		internal static void RequireSaved(ArcChart current, int audioOffset, string path)
		{
			if (current == null) return;
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
				throw new IOException("无法确认当前谱面的保存位置，已取消切换。");
			ArcChart saved = ReadChart(path);
			// Serialize 总是读取全局 ChartAudioOffset，因此必须单独比对文件中的偏移。
			// 同一排序方式规范化两个版本，避免仅因空白、注释或保存模式不同而阻止切换。
			if (audioOffset != saved.AudioOffset || !Serialized(current).SequenceEqual(Serialized(saved)))
				throw new InvalidOperationException("当前谱面与磁盘内容不同，请先在 A+ 中核对并保存修改，再打开其他谱面。");
		}

		private static byte[] Serialized(ArcChart chart)
		{
			using (MemoryStream stream = new MemoryStream())
			{
				chart.Serialize(stream, ChartSortMode.Timing);
				return stream.ToArray();
			}
		}
	}
}
