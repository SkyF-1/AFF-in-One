using System;
using System.Collections.Generic;
using Ao.Bridge;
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
			public Failure Failure;
			public TransactionState State;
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
			RequireId(id);
			entries.TryGetValue(id, out var entry);
			var response = new JObject
			{
				["ChartId"] = chartId,
				["TransactionId"] = id,
				["State"] = (entry?.State ?? TransactionState.Unknown).ToString().ToLowerInvariant(),
				["Result"] = entry?.Result
			};
			return entry?.Failure?.WriteTo(response) ?? response;
		}

		private static void RequireId(string id)
		{
			if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
				throw new BridgeFault(BridgeErrorCode.InvalidRequest, "invalid TransactionId");
		}

		public JObject Execute(string method, JObject request, Func<JObject> execute)
		{
			string id = (string)request["TransactionId"];
			RequireId(id);
			if (entries.TryGetValue(id, out var previous))
			{
				if (previous.Method != method || !JToken.DeepEquals(previous.Request, request))
					throw new BridgeFault(BridgeErrorCode.TransactionConflict);
				if (previous.Failure != null) throw new BridgeFault(previous.Failure);
				return previous.Result;
			}

			var entry = new Receipt { Method = method, Request = request };
			try
			{
				entry.Result = execute();
				entry.State = TransactionState.Committed;
				return entry.Result;
			}
			catch (Exception ex)
			{
				// 已完成回滚的命令会显式报告拒绝；无法判断写入阶段的异常必须保守处理。
				entry.Failure = Failure.From(ex, BridgeErrorCode.ResultUnconfirmed, TransactionState.Unknown);
				entry.State = entry.Failure.State;
				throw new BridgeFault(entry.Failure, ex);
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
