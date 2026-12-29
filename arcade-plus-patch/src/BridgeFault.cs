using System;
using Ao.Bridge;
using Newtonsoft.Json.Linq;

namespace AFFinOne.AoBridge
{
	// 回执只能保留可序列化的值，不保留宿主异常、命令或 Unity 对象。
	internal sealed class Failure
	{
		public BridgeErrorCode Code { get; }
		public TransactionState State { get; }
		public string Diagnostic { get; }
		private readonly string[] args;

		public Failure(BridgeErrorCode code, string diagnostic = null, string[] args = null,
			TransactionState state = TransactionState.Rejected)
		{
			Code = code;
			Diagnostic = diagnostic;
			this.args = args ?? Array.Empty<string>();
			State = state;
		}

		public static Failure From(Exception error, BridgeErrorCode fallback,
			TransactionState fallbackState = TransactionState.Rejected)
		{
			// 反射调用和宿主回调可能包裹原始异常。优先使用最外层明确报告的处理结果。
			for (var cause = error; cause != null; cause = cause.InnerException)
				if (cause is BridgeFault fault) return fault.Failure;
			return new Failure(fallback, error.GetBaseException().Message, state: fallbackState);
		}

		public JObject WriteTo(JObject target)
		{
			target["ErrorCode"] = Code.ToString();
			target["ErrorArgs"] = new JArray(args);
			if (Diagnostic != null) target["Diagnostic"] = Diagnostic;
			return target;
		}
	}

	internal sealed class BridgeFault : Exception
	{
		public Failure Failure { get; }

		public BridgeFault(BridgeErrorCode code, string diagnostic = null, params string[] args)
			: this(new Failure(code, diagnostic, args)) { }

		public BridgeFault(Failure failure, Exception inner = null)
			: base(failure.Diagnostic ?? failure.Code.ToString(), inner) => Failure = failure;

		public static BridgeFault Unconfirmed(BridgeErrorCode code, Exception cause) =>
			new BridgeFault(new Failure(code, cause.Message, state: TransactionState.Unknown), cause);
	}
}
