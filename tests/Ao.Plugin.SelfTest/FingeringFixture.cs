// 仅由 UnitySession.ps1 -FingeringPreview 编入临时副本。从 A+ 的实际渲染对象观察结果。
using System;
using System.IO;
using System.Linq;
using Arcade.Compose;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using BepInEx;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[BepInPlugin("aff.in.one.fingeringtest", "AO fingering test", "0.1.0")]
[DefaultExecutionOrder(10000)]
internal sealed class FingeringFixture : BaseUnityPlugin
{
    private readonly string[] stages = { "baseline", "active", "reskinned", "highlight", "closed", "reapplied", "disconnected" };
    private string folder;
    private int stage, firstFrame;
    private float started;
    private ArcTap tap;
    private ArcHold hold;
    private ArcArc arc;
    private Color high, low;
    private Sprite tapSkin, tapPreview, holdOriginal, holdHighlight, holdPreview;
    private Surface ground, sustained, sky, sibling, wide, fxFirst, fxSecond;

    private void Awake()
    {
        var root = new DirectoryInfo(Paths.GameRootPath);
        if (!Application.isBatchMode || !root.Name.StartsWith("ao-session-test-", StringComparison.Ordinal))
        {
            enabled = false;
            return;
        }
        folder = Path.Combine(root.FullName, "chart");
    }

    private void Update()
    {
        if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
    }

    private void LateUpdate()
    {
        if (stage == stages.Length || AdeProjectManager.Instance?.CurrentProjectFolder != folder) return;
        string name = stages[stage];
        string path = Path.Combine(folder, "preview-" + name);
        if (!File.Exists(path + ".request")) return;
        if (firstFrame == 0)
        {
            firstFrame = Time.frameCount;
            started = Time.realtimeSinceStartup;
            // Auto 由用户的播放偏好决定，测试副本中启用原生判定以触发 Hold 高亮。
            ArcGameplayManager.Instance.Auto = true;
            return;
        }
        // 避免在桥接请求刚完成但 A+ 尚未刷新对象的同一帧读取。
        if (Time.frameCount - firstFrame < 3) return;
        if (name == "disconnected" && tap.spriteRenderer.sprite != tapSkin &&
            Time.realtimeSinceStartup - started < 4) return;
        string result = "ok";
        try
        {
            if (name == "baseline") Capture(ArcGameplayManager.Instance.Chart);
            else Verify(name);
        }
        catch (Exception ex) { result = ex.ToString(); }
        File.WriteAllText(path + ".tmp", result);
        File.Move(path + ".tmp", path + ".done");
        firstFrame = 0;
        stage++;
    }

    private void Capture(ArcChart chart)
    {
        Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "Unity 未启用图形设备");
        tap = chart.Taps.Single();
        hold = chart.Holds.Single();
        arc = chart.Arcs.Single(a => a.Timing == 1000);
        var trace = chart.Arcs.Single(a => a.Timing == 250);
        var converted = chart.Arcs.Single(a => a.Timing == 1650).ConvertedVariousSizedArctap;
        var fx = chart.Arcs.Single(a => a.Timing == 1750).ArcTaps.Single().ModelRenderer;
        Require(fx.sharedMaterials.Length == 2, "FX 天键应有两层材质");
        fxFirst = new Surface(fx, "FX[0]");
        fxSecond = new Surface(fx, "FX[1]", 1);
        tapSkin = tap.spriteRenderer.sprite;
        holdOriginal = hold.spriteRenderer.sprite;
        holdHighlight = ArcHoldNoteManager.Instance.HighlightSprite;
        ground = new Surface(tap.spriteRenderer, "Tap");
        sustained = new Surface(hold.spriteRenderer, "Hold");
        sky = new Surface(trace.ArcTaps[1].ModelRenderer, "ArcTap[1]");
        sibling = new Surface(trace.ArcTaps[0].ModelRenderer, "ArcTap[0]");
        wide = new Surface(converted.ModelRenderer, "变宽天键");
        high = arc.arcRenderer.HighColor;
        low = arc.arcRenderer.LowColor;
        Require(!hold.Highlight && arc.Color == 0 && high.b > high.r, "初始长条或蓝弧状态异常");
    }

    private void Verify(string name)
    {
        bool active = name == "active" || name == "reskinned" || name == "highlight" || name == "reapplied";
        bool highlighted = name == "highlight" || name == "closed";
        Require(hold.Highlight == highlighted, "长条高亮与当前谱面时间不符");
        Require(arc.Color == 0, "预览改动了谱面弧色");
        var arcHigh = arc.arcRenderer.HighColor;
        var arcLow = arc.arcRenderer.LowColor;
        var tapTexture = ground.Verify(active);
        var holdTexture = sustained.Verify(active);
        var skyTexture = sky.Verify(active);
        var firstTexture = fxFirst.Verify(active);
        var secondTexture = fxSecond.Verify(active);
        wide.Verify(active);
        sibling.Verify(false);
        var tapSprite = tap.spriteRenderer.sprite;
        var holdSprite = hold.spriteRenderer.sprite;
        if (!active)
        {
            Require(tapSprite == tapSkin && holdSprite == (highlighted ? holdHighlight : holdOriginal),
                "地键或长条未恢复宿主 Sprite");
            Require(SameRgb(arcHigh, high) && SameRgb(arcLow, low), "实弧未恢复原色");
            return;
        }
        Require(tapSprite != tapSkin && tapSprite.texture == tapTexture, "地键 Sprite 或主贴图没有切换");
        if (name == "reskinned") Require(tapTexture != tapPreview.texture, "换肤后地键仍使用旧预览贴图");
        Require(holdSprite != holdOriginal && holdSprite != holdHighlight && holdSprite.texture == holdTexture,
            "长条 Sprite 或主贴图没有切换");
        if (highlighted) Require(holdSprite != holdPreview, "长条高亮仍使用普通预览贴图");
        Require(arcHigh.r > arcHigh.b && arcLow.r > arcLow.b, "蓝色实弧渲染器未切换为红色");
        if (name == "active")
        {
            VerifySplit(skyTexture, "普通天键");
            VerifySplit(firstTexture, "FX[0]");
            VerifySplit(secondTexture, "FX[1]");
            holdPreview = holdSprite;
            tapPreview = tapSprite;
            // 临时借用长条的原始 Sprite 作为新皮肤，不修改任何皮肤文件。
            tapSkin = holdOriginal;
            ArcTapNoteManager.Instance.SetTapNoteSkin(tapSkin);
            ground.ExpectNewSkin(tapSkin.texture);
        }
    }

    // 用 sharedMaterial 检查实例，读取 material 会让 Unity 自动克隆并改变现场。
    private sealed class Surface
    {
        private readonly Renderer renderer;
        private readonly Material original;
        private Texture texture;
        private readonly int slot;
        private readonly string label;

        internal Surface(Renderer renderer, string label, int slot = 0)
        {
            this.renderer = renderer;
            this.label = label;
            this.slot = slot;
            original = renderer.sharedMaterials[slot];
            texture = original.mainTexture;
        }

        internal void ExpectNewSkin(Texture replacement)
        {
            Require(texture != replacement && original.mainTexture == replacement, label + " 原生换肤未生效");
            texture = replacement;
        }

        internal Texture Verify(bool changed)
        {
            Material current = renderer.sharedMaterials[slot];
            Require(original != null && original.mainTexture == texture, label + " 修改了共享原件");
            Require(current != null && current.mainTexture != null &&
                (current != original) == changed && (current.mainTexture != texture) == changed,
                label + (changed ? " 没有替换材质与主贴图" : " 未保留或恢复原材质与主贴图"));
            return current.mainTexture;
        }
    }

    // 预览贴图不保留可读 CPU 副本。对两半分别统计带透明度权重的红蓝通道差。
    private static void VerifySplit(Texture source, string label)
    {
        var previous = RenderTexture.active;
        var target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
        Texture2D data = null;
        try
        {
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            data = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            data.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            var pixels = data.GetPixels32();
            long lowU = 0, highU = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                int difference = (p.r - p.b) * p.a;
                if (i % data.width < data.width / 2) lowU += difference;
                else highU += difference;
            }
            Require(lowU > 0 && highU < 0, $"{label} UV 两半色差异常，低 U 为 {lowU}，高 U 为 {highU}");
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            if (data != null) UnityEngine.Object.Destroy(data);
        }
    }

    private static bool SameRgb(Color a, Color b) =>
        Mathf.Approximately(a.r, b.r) && Mathf.Approximately(a.g, b.g) && Mathf.Approximately(a.b, b.b);

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
