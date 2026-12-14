// 仅模拟输入帧与 A+ 操作调度；生产工具源码直接链接，渲染由插件编译检查覆盖。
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
        public GameObject(string name = "", params Type[] types) { }
        public T AddComponent<T>() where T : new() => new();
        public T GetComponent<T>() where T : new() => new();
        public void SetActive(bool value) { }
    }
    public class Transform { public Transform parent; public void SetParent(Transform parent, bool world) { } }
    public class RectTransform : Transform
    {
        public Vector2 anchorMin, anchorMax, pivot, anchoredPosition, sizeDelta;
    }
    public struct Vector2
    {
        public Vector2(float x, float y) { }
        public static Vector2 zero => new();
    }
    public struct Vector3
    {
        public float z;
        public Vector3(float x, float y, float z) { this.z = z; }
    }
    public struct Color
    {
        public Color(float r, float g, float b) { }
        public static Color black => new();
        public static Color white => new();
        public static Color red => new();
    }
    public class Texture2D : Object
    {
        public Texture2D(int w, int h, TextureFormat format, bool mipmaps) { }
        public void SetPixels(Color[] pixels) { }
        public void Apply() { }
    }
    public enum TextureFormat { RGBA32 }
    public enum CursorMode { Auto }
    public static class Cursor { public static void SetCursor(Texture2D t, Vector2 hot, CursorMode mode) { } }
    public static class Application { public static bool isFocused = true; }
    public static class Time { public static int frameCount; public static float realtimeSinceStartup; }
    public class Font : Object { }
    public class Canvas { public RenderMode renderMode; public int sortingOrder; }
    public enum RenderMode { ScreenSpaceOverlay }
    public static class Resources { public static T GetBuiltinResource<T>(string path) where T : new() => new(); }
    public class LineRenderer : MonoBehaviour
    {
        public bool enabled; public int positionCount; public Color startColor, endColor;
        public void SetPosition(int index, Vector3 pos) { }
    }
    public struct Ray { }
    public struct RaycastHit { public Vector3 point; }
    public class Camera { public Ray ScreenPointToRay(Vector2 position) => new(); }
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
    public class ButtonControl { public bool wasPressedThisFrame; }
    public class Vector2Control { public UnityEngine.Vector2 ReadValue() => new(); }
}
namespace UnityEngine.InputSystem
{
    public class Keyboard
    {
        public static Keyboard current = new();
        public Controls.KeyControl escapeKey = new();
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
    public class ArcArc : ArcLongNote { }
    public class ArcHold : ArcLongNote { }
}
namespace Arcade.Gameplay
{
    public class ArcGameplayManager { public static ArcGameplayManager Instance = new(); public bool IsLoaded = true; }
    public class ArcTimingManager
    {
        public static ArcTimingManager Instance = new();
        public float CalculatePositionByTiming(int timing, object group) => timing;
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
        public static AdeCursorManager Instance = new();
        public UnityEngine.Camera GameplayCamera = new();
        public UnityEngine.MeshCollider TrackCollider = new();
        public UnityEngine.LineRenderer TrackX = new();
    }
    public class AdeGridManager
    {
        public static AdeGridManager Instance = new();
        public int AttachBeatlineTimingFromPos(float pos) => (int)pos;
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
        internal static UnityEngine.InputSystem.Controls.KeyControl Split = new(), Select = new();
        internal static bool TextFocused;
        internal static bool IsTextInputFocused(Arcade.Compose.AdeInputManager input) => TextFocused;
        internal static UnityEngine.InputSystem.Controls.KeyControl ToolKey(string action, bool pressed)
        {
            var key = action == "splitTool" ? Split : Select;
            return !pressed || key.wasPressedThisFrame ? key : null;
        }
    }
}
