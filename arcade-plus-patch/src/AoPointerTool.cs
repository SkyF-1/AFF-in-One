using System;
using System.Collections.Generic;
using System.Linq;
using Arcade.Compose;
using Arcade.Compose.Editing;
using Arcade.Compose.Operation;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;

namespace AFFinOne.AoBridge
{
    internal enum MouseTool { Select, Split, Endpoint }

    /// <summary>在 A+ 普通选择及创建之前处理鼠标切分和端点编辑。</summary>
    internal sealed class AoPointerTool : AdeOperation
    {
        internal static AoPointerTool Instance;
        private Func<bool> connected;
        private Func<JObject> snapshot;
        private Func<long> revision;
        private Func<string> chartId;
        private Action<string, JObject> publish;
        private readonly SortedSet<int> cuts = new SortedSet<int>();
        private readonly List<LineRenderer> markers = new List<LineRenderer>();
        private JObject frozen;
        private KeyControl collectingKey;
        private string pending;
        private float pendingSince;
        private MouseTool mode;
        private readonly AoEndpointTool endpoint = new AoEndpointTool();
        private AdeCursorManager hiddenTrack;
        private bool cursorOwned;
        private int lastFrame = -1, consumedFrame = -1;
        private Texture2D blade, blocked;
        private GameObject overlay;
        private Text label;

        internal static void Ensure(Func<bool> connected, Func<JObject> snapshot,
            Func<long> revision, Func<string> chartId, Action<string, JObject> publish)
        {
            AdeOperationManager manager = AdeOperationManager.Instance;
            if (manager == null) return;
            if (Instance == null)
            {
                Instance = manager.gameObject.AddComponent<AoPointerTool>();
                Instance.connected = connected;
                Instance.snapshot = snapshot;
                Instance.revision = revision;
                Instance.chartId = chartId;
                Instance.publish = publish;
            }
            if (!manager.operations.Contains(Instance))
                manager.operations = new AdeOperation[] { Instance }.Concat(manager.operations).ToArray();
        }

        internal bool IsPending(string id) { return pending != null && pending == id; }
        private bool Splitting => mode == MouseTool.Split;
        internal bool DraggingEndpoint => endpoint.Dragging;
        internal JObject State => new JObject
        {
            ["Splitting"] = Splitting, ["EditingEndpoints"] = mode == MouseTool.Endpoint
        };

        internal void SetTool(MouseTool tool)
        {
            Cancel();
            RestoreTrack();
            mode = tool;
            if (AdeClickToCreate.Instance != null && ArcGameplayManager.Instance != null && ArcGameplayManager.Instance.IsLoaded)
            {
                AdeClickToCreate.Instance.Enable = true;
                AdeClickToCreate.Instance.Mode = ClickToCreateMode.Idle;
            }
            // 轨道十字线指示鼠标所在时间，拖端点时的时间却是固定的。
            if (tool == MouseTool.Endpoint && AdeCursorManager.Instance != null && AdeCursorManager.Instance.VisibleWhenIdle)
            {
                hiddenTrack = AdeCursorManager.Instance;
                hiddenTrack.VisibleWhenIdle = false;
            }
            RestoreCursor();
            publish("pointer.tool", State);
        }

        private void RestoreTrack()
        {
            if (hiddenTrack != null && AdeClickToCreate.Instance != null && AdeClickToCreate.Instance.Enable)
                hiddenTrack.VisibleWhenIdle = true;
            hiddenTrack = null;
        }

        internal void Complete(string id, string errorCode, string displayMessage = null)
        {
            if (!IsPending(id)) return;
            pending = null;
            if (errorCode != null && AdeToast.Instance != null)
                AdeToast.Instance.Show(string.IsNullOrWhiteSpace(displayMessage) ? PluginText.Get("SplitFailed") : displayMessage);
        }

        private void Cancel()
        {
            endpoint.Cancel();
            cuts.Clear(); frozen = null; collectingKey = null; pending = null;
            foreach (LineRenderer marker in markers) if (marker != null) marker.enabled = false;
        }

        internal void Shutdown()
        {
            Cancel(); mode = MouseTool.Select; RestoreTrack(); RestoreCursor();
            if (overlay != null) overlay.SetActive(false);
        }

        private bool Ready()
        {
            AdeInputManager input = AdeInputManager.Instance;
            return connected != null && connected() && Application.isFocused &&
                ArcGameplayManager.Instance != null && ArcGameplayManager.Instance.IsLoaded &&
                input != null && input.CurrentRebindingButton == null && !AoShortcuts.IsTextInputFocused(input) &&
                AdeOperationManager.Instance != null && !AdeOperationManager.Instance.HasOngoingOperation;
        }

        internal void Poll()
        {
            if (lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            if (!Ready())
            {
                // 失焦或进入文本输入时取消待提交点，松开按键不会在后台提交。
                if (mode != MouseTool.Select && (connected == null || !connected() || ArcGameplayManager.Instance == null ||
                    !ArcGameplayManager.Instance.IsLoaded)) SetInactive();
                else { if (pending == null) Cancel(); RestoreCursor(); }
                return;
            }
            if (mode != MouseTool.Select && (AdeClickToCreate.Instance == null || !AdeClickToCreate.Instance.Enable ||
                AdeClickToCreate.Instance.Mode != ClickToCreateMode.Idle))
                SetInactive();

            KeyControl select = AoShortcuts.ToolKey("selectTool", true);
            KeyControl split = AoShortcuts.ToolKey("splitTool", true);
            KeyControl edit = AoShortcuts.ToolKey("endpointTool", true);
            if (select != null) { SetTool(MouseTool.Select); consumedFrame = Time.frameCount; return; }
            if (edit != null) { SetTool(MouseTool.Endpoint); consumedFrame = Time.frameCount; return; }
            if (split != null)
            {
                if (!Splitting) SetTool(MouseTool.Split);
                collectingKey = split;
                consumedFrame = Time.frameCount;
            }
            if (mode == MouseTool.Select) return;
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                KeyControl held = collectingKey;
                Cancel(); collectingKey = held; consumedFrame = Time.frameCount; return;
            }
            if (!Splitting) return;
            if (frozen != null && ((string)frozen["ChartId"] != chartId() || (long)frozen["Revision"] != revision()))
            {
                Cancel();
                if (AdeToast.Instance != null) AdeToast.Instance.Show(PluginText.Get("ChartChanged"));
            }
            if (pending != null && Time.realtimeSinceStartup - pendingSince > 15)
            {
                Cancel();
                if (AdeToast.Instance != null) AdeToast.Instance.Show(PluginText.Get("SplitTimeout"));
            }
            if (collectingKey != null && !collectingKey.isPressed)
            {
                collectingKey = null;
                if (cuts.Count > 0) Submit();
            }
        }

        private void SetInactive()
        {
            Shutdown();
            if (publish != null) publish("pointer.tool", State);
        }

        public override AdeOperationResult TryExecuteOperation()
        {
            Poll();
            bool consumed = consumedFrame == Time.frameCount;
            if (mode == MouseTool.Select || !Ready()) return consumed;
            if (mode == MouseTool.Endpoint) return consumed || endpoint.HandleInput(revision(), chartId());
            if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame ||
                !AdeGameplayContentInputHandler.InputActive) return consumed;
            // 即使没有可切分目标也消费点击，禁止后续选择/创建处理同一按键。
            if (pending != null) return true;
            int timing;
            if (!TryTiming(out timing)) return true;
            if (CountCurrent(new[] { timing }) == 0)
            {
                if (AdeToast.Instance != null) AdeToast.Instance.Show(PluginText.Get("NoSplitTarget"));
                return true;
            }
            if (frozen == null) frozen = snapshot();
            cuts.Add(timing);
            // 在工具已激活时再次按住切分键，同样开始收集。
            if (collectingKey == null) Submit();
            return true;
        }

        private void Submit()
        {
            pending = Guid.NewGuid().ToString("N");
            pendingSince = Time.realtimeSinceStartup;
            publish("pointer.split", new JObject
            {
                ["RequestId"] = pending, ["Snapshot"] = frozen, ["Timings"] = new JArray(cuts)
            });
            cuts.Clear(); frozen = null;
        }

        private bool TryTiming(out int timing)
        {
            timing = 0;
            AdeCursorManager cursor = AdeCursorManager.Instance;
            if (cursor == null || cursor.GameplayCamera == null || cursor.TrackCollider == null || Mouse.current == null) return false;
            Ray ray = cursor.GameplayCamera.ScreenPointToRay(Mouse.current.position.ReadValue());
            RaycastHit hit;
            if (!cursor.TrackCollider.Raycast(ray, out hit, 120)) return false;
            timing = AdeGridManager.Instance.AttachBeatlineTimingFromPos(hit.point.z);
            return true;
        }

        private static int CountTargets(JObject data, IEnumerable<int> timings)
        {
            return ((JArray)data["Objects"]).OfType<JObject>().Count(note =>
                ((string)note["Kind"] == "arc" || (string)note["Kind"] == "hold") &&
                timings.Any(t => t > (int)note["Timing"] && t < (int)note["EndTiming"]));
        }

        private int CountCurrent(IEnumerable<int> timings)
        {
            if (frozen != null) return CountTargets(frozen, timings);
            AdeSelectionManager selection = AdeSelectionManager.Instance;
            if (selection == null) return 0;
            return selection.SelectedNotes.OfType<ArcLongNote>().Count(note =>
                (note is ArcArc || note is ArcHold) && timings.Any(t => t > note.Timing && t < note.EndTiming));
        }

        private void LateUpdate()
        {
            if (mode == MouseTool.Endpoint && Ready()) endpoint.Render();
            bool visible = Splitting && Ready() && AdeGameplayContentInputHandler.InputActive;
            int timing = 0;
            bool hit = visible && TryTiming(out timing);
            if (!hit) RestoreCursor();
            else
            {
                EnsureVisuals();
                int targets = CountCurrent(new[] { timing });
                bool canCut = pending == null && targets > 0;
                Cursor.SetCursor(canCut ? blade : blocked, new Vector2(8, 8), CursorMode.Auto);
                cursorOwned = true;
                label.text = pending != null ? PluginText.Get("Splitting") : cuts.Count > 0
                    ? PluginText.Format("SplitPreview", cuts.Count, CountCurrent(cuts))
                    : PluginText.Format("PointerPreview", timing, targets);
            }
            if (overlay != null) overlay.SetActive(hit);
            int index = 0;
            if (Splitting && Ready())
                foreach (int cut in cuts) DrawMarker(index++, cut, new Color(1f, .65f, .15f));
            if (hit && pending == null) DrawMarker(index++, timing, new Color(.25f, .85f, 1f));
            for (; index < markers.Count; index++) markers[index].enabled = false;
        }

        private void DrawMarker(int index, int timing, Color color)
        {
            AdeCursorManager cursor = AdeCursorManager.Instance;
            if (cursor == null || cursor.TrackX == null) return;
            if (index >= markers.Count)
            {
                LineRenderer line = Instantiate(cursor.TrackX, cursor.TrackX.transform.parent);
                line.name = "AO Cut Marker";
                markers.Add(line);
            }
            LineRenderer marker = markers[index];
            float z = ArcTimingManager.Instance.CalculatePositionByTiming(timing, AdeTimingEditor.Instance.currentTimingGroup) / -1000f;
            marker.enabled = true; marker.positionCount = 2;
            marker.startColor = marker.endColor = color;
            marker.SetPosition(0, new Vector3(-8.5f, z, 0));
            marker.SetPosition(1, new Vector3(8.5f, z, 0));
        }

        private void EnsureVisuals()
        {
            if (blade == null)
            {
                blade = MakeCursor(false); blocked = MakeCursor(true);
            }
            if (overlay != null) return;
            overlay = new GameObject("AO Cut Status", typeof(Canvas));
            Canvas canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 1000;
            GameObject text = new GameObject("Status", typeof(RectTransform), typeof(Text));
            text.transform.SetParent(overlay.transform, false);
            label = text.GetComponent<Text>(); label.raycastTarget = false;
            label.font = Resources.GetBuiltinResource<Font>("Arial.ttf"); label.fontSize = 16;
            label.color = Color.white;
            RectTransform rect = text.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0, 1); rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(16, -64); rect.sizeDelta = new Vector2(440, 30);
        }

        private static Texture2D MakeCursor(bool unavailable)
        {
            Texture2D texture = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[32 * 32];
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    bool edge = x >= 5 && x <= 22 && y >= 5 && y <= 24 && Math.Abs(x - y) <= 5;
                    if (edge) pixels[y * 32 + x] = Math.Abs(x - y) >= 4 ? Color.black : Color.white;
                    if (unavailable && x >= 18 && y <= 12 && Math.Abs((x - 23) * (x - 23) + (y - 7) * (y - 7) - 25) <= 8)
                        pixels[y * 32 + x] = Color.red;
                }
            texture.SetPixels(pixels); texture.Apply(); return texture;
        }

        private void RestoreCursor()
        {
            if (!cursorOwned) return;
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto); cursorOwned = false;
        }

        public override void Reset() { Cancel(); }
        private void OnDestroy()
        {
            Shutdown();
            endpoint.Dispose();
            foreach (LineRenderer marker in markers) if (marker != null) Destroy(marker.gameObject);
            if (overlay != null) Destroy(overlay);
            if (blade != null) Destroy(blade);
            if (blocked != null) Destroy(blocked);
            if (Instance == this) Instance = null;
        }
    }
}
