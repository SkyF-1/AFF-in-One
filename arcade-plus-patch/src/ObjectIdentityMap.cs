using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AFFinOne.AoBridge
{
	// 物件由谱面和 A+ 历史持有。映射不阻止已退栈的删除物件、失败计划及 Unity 模型被回收。
	internal sealed class ObjectIdentityMap
	{
		private sealed class Identity { public long Id; }
		private ConditionalWeakTable<object, Identity> ids = new ConditionalWeakTable<object, Identity>();
		private readonly Dictionary<long, WeakReference> objects = new Dictionary<long, WeakReference>();
		private long nextId = 1;
		private int sweepAt = 2048;

		public void Reset()
		{
			ids = new ConditionalWeakTable<object, Identity>();
			objects.Clear();
			nextId = 1;
			sweepAt = 2048;
		}

		public long EnsureId(object value)
		{
			if (value == null) throw new ArgumentNullException(nameof(value));
			if (ids.TryGetValue(value, out var identity)) return identity.Id;
			if (objects.Count >= sweepAt)
			{
				var stale = new List<long>();
				foreach (var pair in objects) if (!pair.Value.IsAlive) stale.Add(pair.Key);
				foreach (var key in stale) objects.Remove(key);
				sweepAt = objects.Count + Math.Max(2048, objects.Count / 2);
			}
			long id = nextId++;
			ids.Add(value, new Identity { Id = id });
			objects.Add(id, new WeakReference(value));
			return id;
		}

		public bool TryGetObject(long id, out object value)
		{
			value = objects.TryGetValue(id, out var reference) ? reference.Target : null;
			return value != null;
		}
	}
}
