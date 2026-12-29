using System;
using Ao.Bridge;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;

namespace AFFinOne.AoBridge
{
	// 每一步都必须能撤回部分执行的结果。结构变更在实际执行时记录位置。
	internal sealed class Mutation
	{
		public readonly Action Apply;
		public readonly Action Revert;

		public Mutation(Action apply, Action revert)
		{
			Apply = apply;
			Revert = revert;
		}

		public static Mutation Membership<T>(List<T> list, T item, bool adding,
			Action inserted = null, Action removed = null) where T : class
		{
			int index = -1;
			bool present = !adding;
			void Insert()
			{
				if (present) return;
				if (index < 0) index = list.Count;
				list.Insert(index, item);
				present = true;
				inserted?.Invoke();
			}
			void Remove()
			{
				if (!present) return;
				if (index < 0 || index >= list.Count || !ReferenceEquals(list[index], item))
					index = list.IndexOf(item);
				if (index < 0) throw new BridgeFault(BridgeErrorCode.ObjectNotFound);
				list.RemoveAt(index);
				present = false;
				removed?.Invoke();
			}
			return adding ? new Mutation(Insert, Remove) : new Mutation(Remove, Insert);
		}

		// 恢复排序前的顺序后，才能按记录的下标逆向撤回增删。同一时刻的相对顺序也要保留。
		public static Mutation Sort<T>(List<T> list) where T : ArcEvent
		{
			T[] before = null;
			return new Mutation(() =>
			{
				before = list.ToArray();
				var sorted = before.OrderBy(v => v.Timing).ToArray();
				for (int i = 0; i < sorted.Length; i++) list[i] = sorted[i];
			}, () =>
			{
				if (before == null) return;
				for (int i = 0; i < before.Length; i++) list[i] = before[i];
				before = null;
			});
		}
	}

	internal sealed class EditRefresh
	{
		public readonly HashSet<ArcArc> Arcs = new HashSet<ArcArc>();
		public readonly HashSet<ArcTap> Taps = new HashSet<ArcTap>();
		public readonly HashSet<ArcTimingGroup> Timings = new HashSet<ArcTimingGroup>();
		public bool Groups, Cameras, Scenes, Relationships, Notes;

		public void Mark(object value)
		{
			if (value is ArcNote) Notes = true;
			if (value is ArcArc arc) { Arcs.Add(arc); Relationships = true; }
			if (value is ArcTap tap) Taps.Add(tap);
			if (value is ArcTimingGroup) Groups = true;
			if (value is ArcCamera) Cameras = true;
			if (value is ArcSceneControl) Scenes = true;
		}

		public void Run(ArcChart chart)
		{
			if (ArcTimingManager.Instance != null)
			{
				foreach (var group in Timings)
					if (group == null || chart.TimingGroups.Contains(group))
						ArcTimingManager.Instance.OnTimingChange(group);
				if (Groups) ArcTimingManager.Instance.OnTimingGroupChange();
			}
			bool timingChanged = Groups || Timings.Count > 0;
			if (ArcArcManager.Instance != null)
			{
				if (timingChanged) ArcArcManager.Instance.Rebuild();
				else
				{
					if (Arcs.Count > 0)
						foreach (var arc in chart.Arcs)
							if (Arcs.Contains(arc)) arc.Rebuild();
					if (Relationships) ArcArcManager.Instance.CalculateArcRelationship();
				}
			}
			if (timingChanged)
				foreach (var hold in chart.Holds) hold.CalculateJudgeTimings();
			if (ArcTapNoteManager.Instance != null && (Groups || Taps.Count > 0))
				foreach (var tap in chart.Taps)
					if (Groups || Taps.Contains(tap)) tap.SetupArcTapConnection();
			if ((Groups || Scenes) && ArcSceneControlManager.Instance != null) ArcSceneControlManager.Instance.ResetScene();
			if ((Notes || timingChanged) && ArcGameplayManager.Instance != null) ArcGameplayManager.Instance.ResetJudge();
		}
	}

	internal sealed class AffEditCommand : ICommand
	{
		private readonly ArcChart chart;
		private readonly List<Mutation> mutations;
		private readonly List<ArcNote> selectionBefore, selectionAfter;
		private readonly EditRefresh refresh;
		private bool applied;
		public string Name { get; }

		public AffEditCommand(ArcChart chart, List<Mutation> mutations, List<ArcNote> before,
			List<ArcNote> after, EditRefresh refresh, string name = null)
		{
			this.chart = chart;
			this.mutations = mutations;
			selectionBefore = before;
			selectionAfter = after;
			this.refresh = refresh;
			Name = name ?? PluginText.Get("ChartEdit");
		}

		public void Submit()
		{
			// A+ 先执行命令及回调，之后才把它放入撤销栈。
			try { AdeCommandManager.Instance.Add(this); }
			catch (Exception error) when (applied)
			{
				try { Undo(); }
				catch (Exception rollback) { throw RollbackFailure(error, new[] { rollback }); }
				throw new BridgeFault(Failure.From(error, BridgeErrorCode.EditFailed), error);
			}
		}

		public void Do() => Execute(true);
		public void Undo() => Execute(false);

		private void Execute(bool forward)
		{
			var gameplay = ArcGameplayManager.Instance;
			if (gameplay != null && !ReferenceEquals(gameplay.Chart, chart))
				throw new BridgeFault(BridgeErrorCode.ChartChanged);
			if (applied == forward) throw new BridgeFault(BridgeErrorCode.EditFailed, "命令已执行或已撤销");
			var selection = AdeSelectionManager.Instance;
			var original = selection != null ? selection.SelectedNotes.ToList() : null;
			int started = 0;
			try
			{
				if (selection != null) selection.DeselectAllNotes();
				while (started < mutations.Count)
				{
					var step = mutations[forward ? started : mutations.Count - 1 - started];
					started++;
					if (forward) step.Apply(); else step.Revert();
				}
				refresh.Run(chart);
				SetSelection(forward ? selectionAfter : selectionBefore);
				applied = forward;
			}
			catch (Exception error)
			{
				var failures = new List<Exception>();
				void Attempt(Action action)
				{
					try { action(); } catch (Exception ex) { failures.Add(ex); }
				}
				if (selection != null) Attempt(selection.DeselectAllNotes);
				while (started > 0)
				{
					started--;
					var step = mutations[forward ? started : mutations.Count - 1 - started];
					Attempt(forward ? step.Revert : step.Apply);
				}
				Attempt(() => refresh.Run(chart));
				Attempt(() => SetSelection(original));
				if (failures.Count > 0) throw RollbackFailure(error, failures);
				throw new BridgeFault(Failure.From(error, BridgeErrorCode.EditFailed), error);
			}
		}

		private static Exception RollbackFailure(Exception cause, IEnumerable<Exception> failures)
			=> BridgeFault.Unconfirmed(BridgeErrorCode.RollbackFailed, new AggregateException(new[] { cause }.Concat(failures)));

		private void SetSelection(List<ArcNote> notes)
		{
			var manager = AdeSelectionManager.Instance;
			if (manager == null || notes == null) return;
			var alive = AffObjectCodec.Membership(chart, notes.Count);
			foreach (var note in notes) if (alive(note)) manager.SelectNote(note);
		}

		// A+ 0.6.11 在调用 Do/Undo 之前弹栈。桥接调用失败时按命令的实际状态补回被弹出的记录。
		public static void NavigateHistory(bool undo)
		{
			var manager = AdeCommandManager.Instance;
			LinkedList<ICommand> History(string name) => typeof(AdeCommandManager)
				.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(manager) as LinkedList<ICommand>;
			var source = History(undo ? "undo" : "redo");
			var destination = History(undo ? "redo" : "undo");
			var node = source?.Last;
			try
			{
				if (undo) manager.Undo(); else manager.Redo();
			}
			catch (Exception ex)
			{
				if (node != null && node.List == null && !(node.Value is AffEditCommand))
					throw BridgeFault.Unconfirmed(BridgeErrorCode.HistoryChanged, ex);
				if (node?.List == null && node?.Value is AffEditCommand command && destination != null)
				{
					if (command.applied == undo) source.AddLast(node);
					else
					{
						destination.AddLast(node);
						throw BridgeFault.Unconfirmed(BridgeErrorCode.HistoryChanged, ex);
					}
				}
				throw;
			}
		}
	}
}
