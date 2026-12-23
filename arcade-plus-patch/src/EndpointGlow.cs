using System;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace AFFinOne.AoBridge
{
    /// <summary>纯显示层。合拢只绘一颗完整星芒，展开时两个亮芯共享连续的底光。</summary>
    internal sealed class EndpointGlow : IDisposable
    {
        private const float Radius = 13.8f * .95f, Strength = .70f;
        private GameObject overlay;
        private Texture2D star, halo;
        private RawImage shared, tailGlow, headGlow, tailCore, headCore;
        private Spring open, tailHeat, headHeat, snapHeat;

        // 临界阻尼，快速按下再松开 Alt 时保留运动速度。
        private struct Spring
        {
            private float value, velocity;
            internal float Step(bool enabled, float speed, float dt)
            {
                float goal = enabled ? 1 : 0;
                float delta = value - goal, c = velocity + speed * delta;
                float decay = (float)Math.Exp(-speed * dt);
                value = goal + (delta + c * dt) * decay;
                velocity = (velocity - speed * c * dt) * decay;
                if (Math.Abs(value - goal) < .001f && Math.Abs(velocity) < .04f)
                {
                    value = goal;
                    velocity = 0;
                }
                return Mathf.Clamp01(value);
            }
        }

        internal void Show(Vector2 tail, Vector2 head, Vector2 axis, float opacity, bool split, int side, bool snapped)
        {
            if (overlay == null) Create();
            overlay.SetActive(true);
            float dt = Mathf.Min(.08f, Time.unscaledDeltaTime);
            float distance = (tail - head).magnitude;
            float share = 1 - Smooth(distance / (Radius * 1.8f));
            float spread = open.Step(split, 27, dt) * share;
            float left = tailHeat.Step(side < 0 || (side == 0 && snapped), 42, dt);
            float right = headHeat.Step(side > 0, 42, dt);
            // 总间距为微光直径的一半，每颗只偏移四分之一直径。实际拖开后逐步撤掉视觉偏移。
            Vector2 offset = axis * (Radius * .5f * spread);
            Quaternion rotation = Quaternion.Euler(0, 0, Mathf.Atan2(axis.y, axis.x) * Mathf.Rad2Deg);
            float lockOn = snapHeat.Step(snapped, 42, dt);
            Draw(shared, (tail + head) * .5f, rotation, 1.75f + .32f * spread, 1.3f, Strength * share * opacity);
            Shine(tailGlow, tailCore, tail - offset, rotation, spread, share, left, right, side <= 0 ? lockOn : 0, opacity);
            Shine(headGlow, headCore, head + offset, rotation, spread, share, right, left, side > 0 ? lockOn : 0,
                opacity * Smooth((spread + distance / Radius) * 3));
        }

        private static void Shine(RawImage glow, RawImage core, Vector2 center, Quaternion rotation,
            float spread, float share, float heat, float other, float lockOn, float alpha)
        {
            float k = 1 + .29f * heat;
            float light = Strength * (1 - share + share * .63f * heat) + .25f * lockOn;
            Draw(glow, center, rotation, (1.6f + .25f * lockOn) * k, 1.24f * k, light * alpha);
            Draw(core, center, rotation, (1 - .48f * spread) * k, (.56f - .16f * spread) * k,
                (.95f + .05f * heat - .19f * other) * alpha);
        }

        private static void Draw(RawImage image, Vector2 center, Quaternion rotation, float x, float y, float alpha)
        {
            image.enabled = alpha > .001f;
            if (!image.enabled) return;
            RectTransform rect = image.rectTransform;
            rect.anchoredPosition = center;
            rect.localRotation = rotation;
            rect.sizeDelta = new Vector2(2 * Radius * x, 2 * Radius * y);
            image.color = new Color(1, 1, 1, alpha);
        }

        private void Create()
        {
            if (star == null) star = MakeLight(true);
            if (halo == null) halo = MakeLight(false);
            overlay = new GameObject("AO Endpoint", typeof(Canvas));
            Canvas canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;
            shared = Layer("Bloom", halo);
            tailGlow = Layer("Tail light", halo);
            headGlow = Layer("Head light", halo);
            tailCore = Layer("Tail", star);
            headCore = Layer("Head", star);
        }

        private RawImage Layer(string name, Texture2D texture)
        {
            var obj = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            obj.transform.SetParent(overlay.transform, false);
            RawImage image = obj.GetComponent<RawImage>();
            image.raycastTarget = false;
            image.texture = texture;
            image.rectTransform.anchorMin = image.rectTransform.anchorMax = Vector2.zero;
            return image;
        }

        private static float Smooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3 - 2 * x);
        }

        // 只生成一次完整纹理。两条轴的衰减塑造星芒，整个光场没有裁切边界。
        private static Texture2D MakeLight(bool core)
        {
            const int n = 96;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color[n * n];
            for (int j = 0; j < n; ++j)
                for (int i = 0; i < n; ++i)
                {
                    float x = Math.Abs((2f * i + 1) / n - 1), y = Math.Abs((2f * j + 1) / n - 1);
                    float r = x * x + y * y;
                    float intensity = (float)Math.Exp(-6 * r) * (1 - Smooth((r - .75f) * 4));
                    float alpha = intensity;
                    if (core)
                    {
                        float ray = Smooth((1.06f - Mathf.Pow(x, .61f) - Mathf.Pow(y, .61f)) / .36f);
                        intensity = Mathf.Max(ray, (float)Math.Exp(-8 * r));
                        alpha = Mathf.Max(ray, .78f * (float)Math.Exp(-4 * r));
                    }
                    pixels[j * n + i] = new Color((124 + 131 * intensity) / 255f, (232 + 23 * intensity) / 255f, 1, alpha);
                }
            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }

        internal void Hide()
        {
            open = tailHeat = headHeat = snapHeat = default;
            if (overlay != null) overlay.SetActive(false);
        }

        public void Dispose()
        {
            if (overlay != null) Object.Destroy(overlay);
            if (halo != null) Object.Destroy(halo);
            if (star != null) Object.Destroy(star);
        }
    }
}
