using Arcade.Gameplay.Chart;

namespace UnityEngine
{
    public enum TextureWrapMode { Clamp }
    public struct Rect { public bool Contains(Vector2 p) => p.x >= 0 && p.x < 800 && p.y >= 0 && p.y < 600; }
    public struct Quaternion { public static Quaternion Euler(float x, float y, float z) => new(); }
    public static class Mathf
    {
        public static float Rad2Deg => 180f / MathF.PI;
        public static float Clamp01(float v) => Math.Clamp(v,0,1);
        public static float Min(float a,float b) => Math.Min(a,b);
        public static float Max(float a,float b) => Math.Max(a,b);
        public static float Pow(float a,float b) => MathF.Pow(a,b);
        public static float Atan2(float a,float b) => MathF.Atan2(a,b);
    }
}

namespace UnityEngine.UI
{
    public class RawImage
    {
        public static readonly Dictionary<string,RawImage> Layers = new();
        public bool enabled, raycastTarget;
        public Texture2D texture;
        public RectTransform rectTransform = new();
        public Color color;
    }
}

namespace Arcade.Gameplay
{
    public class ArcArcManager
    {
        public static ArcArcManager Instance = new();
        public List<ArcArc> Arcs = new();
        public int Refreshes;
        public void CalculateArcRelationship() => ++Refreshes;
    }

    public static class ArcAlgorithm
    {
        public static float ArcXToWorld(float x) => 4.25f - x*8.5f;
        public static float ArcYToWorld(float y) => 1 + y*4.5f;
        public static float WorldXToArc(float x) => (4.25f - x)/8.5f;
        public static float WorldYToArc(float y) => (y - 1)/4.5f;
        public static float X(float a, float b, float t, int type) =>
            a + (b-a)*(type == 0 ? t : t*t*(3-2*t));
        public static float Y(float a, float b, float t, int type) => a + (b-a)*t;
    }
}

namespace Arcade.Compose.Command
{
    public interface ICommand
    {
        void Do();
        void Undo();
    }

    public class EditArcEventCommand(ArcArc note, ArcArc values) : ICommand
    {
        private readonly ArcArc old = note.Clone();
        private void Assign(ArcArc a) =>
            (note.XStart,note.XEnd,note.YStart,note.YEnd) = (a.XStart,a.XEnd,a.YStart,a.YEnd);
        public void Do() => Assign(values);
        public void Undo() => Assign(old);
    }

    public class BatchCommand : ICommand
    {
        private readonly ICommand[] commands;
        public BatchCommand(ICommand[] commands, string name) => this.commands = commands;
        public void Do() { foreach (var c in commands) c.Do(); }
        public void Undo() { foreach (var c in commands.Reverse()) c.Undo(); }
    }

    public class AdeCommandManager
    {
        public static AdeCommandManager Instance = new();
        public ICommand Pending;
        public readonly Stack<ICommand> History = new();
        public void Prepare(ICommand command)
        {
            if (Pending != null) throw new InvalidOperationException("busy");
            Pending = command;
            command.Do();
        }
        public void Commit() { History.Push(Pending); Pending = null; }
        public void Cancel() { Pending.Undo(); Pending = null; }
    }
}
