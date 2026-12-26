using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace AFFinOne.AoBridge
{
	// 仅由宿主主线程访问。只保留当前谱面的 JSON，不保留运行时对象或可重新执行的命令。
	internal sealed class TransactionReceipts
	{
		private sealed class Receipt
		{
			public string Method;
			public JObject Request;
			public JObject Result;
			public string Error;
			public string State;
			public int Weight;
		}

		private readonly Dictionary<string, Receipt> entries = new Dictionary<string, Receipt>();
		private readonly Queue<string> order = new Queue<string>();
		private int weight;

		public void Clear()
		{
			entries.Clear();
			order.Clear();
			weight = 0;
		}

		public JObject Status(string chartId, string id)
		{
			if (string.IsNullOrWhiteSpace(id)) throw new Exception("missing TransactionId");
			entries.TryGetValue(id, out var entry);
			return new JObject
			{
				["ChartId"] = chartId,
				["TransactionId"] = id,
				["State"] = entry?.State ?? "unknown",
				["Error"] = entry?.Error,
				["Result"] = entry?.Result
			};
		}

		public JObject Execute(string method, JObject request, Func<JObject> execute)
		{
			string id = (string)request["TransactionId"];
			if (string.IsNullOrWhiteSpace(id)) return execute(); // 旧客户端
			if (id.Length > 128) throw new Exception("invalid TransactionId");
			if (entries.TryGetValue(id, out var previous))
			{
				if (previous.Method != method || !JToken.DeepEquals(previous.Request, request))
					throw new Exception("transaction_conflict: 事务编号已用于不同请求");
				if (previous.Error != null) throw new Exception(previous.Error);
				return previous.Result;
			}

			var entry = new Receipt { Method = method, Request = request };
			try
			{
				entry.Result = execute();
				entry.State = "committed";
				return entry.Result;
			}
			catch (Exception ex)
			{
				entry.Error = ex.Message;
				entry.State = ex.Message.StartsWith("rollback_failed:") || ex.Message.StartsWith("history_changed:")
					? "unknown" : "rejected";
				throw;
			}
			finally
			{
				// 限制普通回执数和大型结果总量，始终允许核对最近一次大事务。
				entry.Weight = Count(request, "Operations") + Count(entry.Result, "Upserted") +
					Count(entry.Result, "Created") + Count(entry.Result, "DeletedIds") + Count(entry.Result, "SelectionIds");
				weight += entry.Weight;
				entries.Add(id, entry);
				order.Enqueue(id);
				while (order.Count > 64 || (order.Count > 1 && weight > 32000))
				{
					string expired = order.Dequeue();
					weight -= entries[expired].Weight;
					entries.Remove(expired);
				}
			}
		}

		private static int Count(JObject obj, string key) => (obj?[key] as JArray)?.Count ?? 0;
	}
}
