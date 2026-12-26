// 生产工具源码直接链接，模拟输入帧、投影和 A+ 调度，实际 Unity API 由插件编译检查覆盖。
namespace UnityEngine
{
    public class Object
    {
        public string name;
        public static T Instantiate<T>(T original, Transform parent) where T : Object => original;
        public static void Destroy(Object obj) { }
    }
    public class MonoBehaviour : Object
    {
        public GameObject gameObject = new();
        public Transform transform => gameObject.transform;
    }
    public class GameObject : Object
    {
        public Transform transform = new();
        public GameObject(string name = "", params Type[] types) { this.name = name; }
        public T AddComponent<T>() where T : new() => new();
        public T GetComponent<T>() where T : new()
        {
            var component = new T();
            if (component is UI.RawImage image) UI.RawImage.Layers[name] = image;
            return component;
        }
        public void SetActive(bool value) { }
    }
    public class Transform
    {
        public Transform parent;
        public Vector3 localPosition;
        public void SetParent(Transform parent, bool world) { }
    }
    public class RectTransform : Transform
    {
        public Vector2 anchorMin, anchorMax, pivot, anchoredPosition, sizeDelta;
        public Quaternion localRotation;
    }
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public float sqrMagnitude => x*x + y*y;
        public float magnitude => MathF.Sqrt(sqrMagnitude);
        public Vector2 normalized => magnitude == 0 ? zero : this * (1 / magnitude);
        public static Vector2 right => new(1,0);
        public static float Dot(Vector2 a, Vector2 b) => a.x*b.x + a.y*b.y;
        public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.x+b.x, a.y+b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x-b.x, a.y-b.y);
        public static Vector2 operator *(Vector2 a, float b) => new(a.x*b, a.y*b);
        public static implicit operator Vector2(Vector3 v) => new(v.x,v.y);
        public static Vector2 zero => new();
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
    public struct Color
    {
        public float a;
        public Color(float r, float g, float b, float a=1) { this.a = a; }
        public static Color black => new();
        public static Color white => new();
        public static Color red => new();
    }
    public class Texture2D : Object
    {
        public Texture2D(int w, int h, TextureFormat format, bool mipmaps) { }
        public TextureWrapMode wrapMode;
        public Color[] Pixels;
        public void SetPixels(Color[] pixels) { Pixels = pixels; }
        public void Apply(bool mipmaps=true, bool release=false) { }
    }
    public enum TextureFormat { RGBA32 }
    public enum CursorMode { Auto }
    public static class Cursor { public static void SetCursor(Texture2D t, Vector2 hot, CursorMode mode) { } }
    public static class Application { public static bool isFocused = true; }
    public static class Time { public static int frameCount; public static float realtimeSinceStartup, unscaledDeltaTime=.016f; }
    public class Font : Object { }
    public class Canvas { public RenderMode renderMode; public int sortingOrder; }
    public enum RenderMode { ScreenSpaceOverlay }
    public static class Resources { public static T GetBuiltinResource<T>(string path) where T : new() => new(); }
    public class LineRenderer : MonoBehaviour
    {
        public bool enabled; public int positionCount; public Color startColor, endColor;
        public void SetPosition(int index, Vector3 pos) { }
    }
    public struct Ray
    {
        public Vector3 origin, direction;
        public Vector3 GetPoint(float distance) => new(origin.x, origin.y, origin.z-distance);
    }
    public struct RaycastHit { public Vector3 point; }
    public class Camera
    {
        public Rect pixelRect = new();
        public Vector3 WorldToScreenPoint(Vector3 p) => new(400+100*p.x, 200+100*p.y, 9-p.z);
        public Ray ScreenPointToRay(Vector2 position) => new() {
            origin=new((position.x-400)/100, (position.y-200)/100, 9),direction=new(0,0,-1) };
    }
    public class MeshCollider
    {
        public static int Timing;
        public bool Raycast(Ray ray, out RaycastHit hit, float distance)
        {
            hit = new RaycastHit { point = new Vector3(0, 0, Timing) }; return true;
        }
    }
}
namespace UnityEngine.UI
{
    public class Text
    {
        public bool raycastTarget; public UnityEngine.Font font; public int fontSize;
        public UnityEngine.Color color; public string text;
    }
}
namespace UnityEngine.InputSystem.Controls
{
    public class KeyControl { public bool isPressed, wasPressedThisFrame; }
    public class ButtonControl { public bool wasPressedThisFrame, isPressed, wasReleasedThisFrame; }
    public class Vector2Control { public Vector2 Value; public Vector2 ReadValue() => Value; }
}
namespace UnityEngine.InputSystem
{
    public class Keyboard
    {
        public static Keyboard current = new();
        public Controls.KeyControl escapeKey = new(), altKey = new(), shiftKey = new(), ctrlKey = new();
    }
    public class Mouse
    {
        public static Mouse current = new();
        public Controls.ButtonControl leftButton = new();
        public Controls.Vector2Control position = new();
    }
}
namespace Arcade.Gameplay.Chart
{
    public class ArcNote { }
    public class ArcLongNote : ArcNote { public int Timing, EndTiming; }
    public class ArcArc : ArcLongNote
    {
        public bool Enable = true, IsVariousSizedArctap, IsVoid, Hidden;
        public float Position, EndPosition, XStart, XEnd, YStart, YEnd;
        public int CurveType;
        public object TimingGroup;
        public List<ArcArc> ArcGroup;
        public bool GroupHide() => Hidden;
        public ArcArc Clone() => (ArcArc)MemberwiseClone();
        public void Rebuild() { }
    }
    public class ArcHold : ArcLongNote { }
}
namespace Arcade.Gameplay
{
    public class ArcCameraManager { public static ArcCameraManager Instance = new(); }
    public class ArcGameplayManager { public static ArcGameplayManager Instance = new(); public bool IsLoaded = true; public int ChartTiming; }
    public class ArcTimingManager
    {
        public static ArcTimingManager Instance = new();
        public float CalculatePositionByTiming(int timing, object group) => group is float factor ? timing*factor : timing;
    }
}
namespace Arcade.Compose
{
    public struct AdeOperationResult
    {
        public bool operationExecuted;
        public static implicit operator AdeOperationResult(bool value) => new() { operationExecuted = value };
    }
    public abstract class AdeOperation : UnityEngine.MonoBehaviour
    {
        public abstract AdeOperationResult TryExecuteOperation();
        public virtual void Reset() { }
    }
    public class AdeOperationManager : UnityEngine.MonoBehaviour
    {
        public static AdeOperationManager Instance = new();
        public bool HasOngoingOperation;
        public AdeOperation[] operations = Array.Empty<AdeOperation>();
    }
    public class AdeInputManager { public static AdeInputManager Instance = new(); public object CurrentRebindingButton; }
    public class AdeSelectionManager
    {
        public static AdeSelectionManager Instance = new();
        public List<Gameplay.Chart.ArcNote> SelectedNotes = new();
    }
    public class AdeToast { public static AdeToast Instance = new(); public void Show(string text) { } }
    public static class AdeGameplayContentInputHandler { public static bool InputActive = true; }
    public class AdeCursorManager
    {
        public bool VisibleWhenIdle = true;
        public bool WallPanelEnabled { get; private set; }
        public static AdeCursorManager Instance = new();
        public UnityEngine.Camera GameplayCamera = new();
        public UnityEngine.MeshCollider TrackCollider = new();
        public UnityEngine.LineRenderer TrackX = new();
    }
    public class AdeGridManager
    {
        public static AdeGridManager Instance = new();
        public int AttachBeatlineTimingFromPos(float pos) => (int)pos;
        public bool EnableVertical, EnableBeatline;
        public UnityEngine.Transform VerticalPanel = new();
        public bool LinesVisible { get; private set; }
        public float X = .33f, Y = .24f;
        // 与原生接口相同，未绘制坐标网格时不吸附。返回特定格点以验证插件使用自定义网格。
        private void UpdateVertical() => LinesVisible = EnableVertical && AdeCursorManager.Instance.WallPanelEnabled;
        public void Update() => UpdateVertical();
        public float AttachVerticalX(float x) => LinesVisible ? X : x;
        public float AttachVerticalY(float y) => LinesVisible ? Y : y;
    }
}
namespace Arcade.Compose.Editing
{
    public class AdeTimingEditor { public static AdeTimingEditor Instance = new(); public object currentTimingGroup; }
}
namespace Arcade.Compose.Operation
{
    public enum ClickToCreateMode { Idle, Arc }
    public class AdeClickToCreate
    {
        public static AdeClickToCreate Instance = new();
        public bool Enable;
        public ClickToCreateMode Mode;
    }
}
namespace AFFinOne.AoBridge
{
    internal static class AoShortcuts
    {
        internal static UnityEngine.InputSystem.Controls.KeyControl Split = new(), Select = new(), Endpoint = new();
        internal static bool TextFocused;
        internal static bool IsTextInputFocused(Arcade.Compose.AdeInputManager input) => TextFocused;
        internal static UnityEngine.InputSystem.Controls.KeyControl ToolKey(string action, bool pressed)
        {
            var key = action == "splitTool" ? Split : action == "endpointTool" ? Endpoint : Select;
            return !pressed || key.wasPressedThisFrame ? key : null;
        }
    }
}
