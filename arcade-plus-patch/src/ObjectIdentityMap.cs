using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AFFinOne.AoBridge
{
	/// <summary>
	/// 为 A+ 运行时对象分配谱面会话内稳定的 ID。
	/// </summary>
	/// <remarks>
	/// 删除对象后保留映射，使撤销/重做仍能恢复同一个 ID；谱面重新加载时整体清空。
	/// </remarks>
	internal sealed class ObjectIdentityMap
	{
		private readonly Dictionary<object, long> idByObject =
			new Dictionary<object, long>(ReferenceComparer.Instance);
		private readonly Dictionary<long, object> objectById = new Dictionary<long, object>();
		private long nextId = 1;

		public void Reset()
		{
			idByObject.Clear();
			objectById.Clear();
			nextId = 1;
		}

		public long EnsureId(object value)
		{
			if (value == null) throw new ArgumentNullException("value");

			long id;
			if (idByObject.TryGetValue(value, out id)) return id;

			id = nextId++;
			idByObject.Add(value, id);
			objectById.Add(id, value);
			return id;
		}

		public bool TryGetObject(long id, out object value)
		{
			return objectById.TryGetValue(id, out value);
		}

		private sealed class ReferenceComparer : IEqualityComparer<object>
		{
			public static readonly ReferenceComparer Instance = new ReferenceComparer();

			public new bool Equals(object x, object y)
			{
				return ReferenceEquals(x, y);
			}

			public int GetHashCode(object obj)
			{
				return RuntimeHelpers.GetHashCode(obj);
			}
		}
	}
}
