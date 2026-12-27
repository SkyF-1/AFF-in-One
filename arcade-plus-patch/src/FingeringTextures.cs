using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AFFinOne.AoBridge
{
    // 每次手序预览独享一个缓存。皮肤原件只读，切换长按高亮时复用已生成的变体。
    internal sealed class FingeringTextures : IDisposable
    {
        private readonly Dictionary<Texture, Color32[]> originals = new Dictionary<Texture, Color32[]>();
        private readonly Dictionary<(Texture, int), Texture2D> textures = new Dictionary<(Texture, int), Texture2D>();
        private readonly Dictionary<(Sprite, int), Sprite> sprites = new Dictionary<(Sprite, int), Sprite>();

        private static readonly Color32[] Blue = Ramp(
            new Color32(8, 53, 150, 255), new Color32(21, 158, 250, 255), new Color32(121, 227, 255, 255));
        private static readonly Color32[] Red = Ramp(
            new Color32(147, 14, 49, 255), new Color32(250, 69, 96, 255), new Color32(255, 149, 163, 255));

        // 以原贴图明度查色阶，暗边、中间色、反光分别过渡，黑白两端保留。
        private static Color32[] Ramp(Color32 shadow, Color32 body, Color32 shine)
        {
            var ramp = new Color32[256];
            for (int i = 0; i < ramp.Length; ++i)
                ramp[i] = i < 88 ? Color32.Lerp(Color.black, shadow, i / 88f)
                    : i < 170 ? Color32.Lerp(shadow, body, (i - 88) / 82f)
                    : i < 222 ? Color32.Lerp(body, shine, (i - 170) / 52f)
                    : Color32.Lerp(shine, Color.white, (i - 222) / 33f);
            return ramp;
        }

        internal Texture Variant(Texture source, int color)
        {
            if (source == null) throw new InvalidOperationException("当前皮肤缺少音符贴图。");
            if (color < 1 || color > 3) throw new ArgumentOutOfRangeException(nameof(color));
            if (textures.TryGetValue((source, color), out var cached)) return cached;

            int width = source.width, height = source.height;
            var result = new Texture2D(width, height, TextureFormat.RGBA32, source.mipmapCount > 1);
            try
            {
                result.hideFlags = HideFlags.HideAndDontSave;
                result.wrapModeU = source.wrapModeU;
                result.wrapModeV = source.wrapModeV;
                result.filterMode = source.filterMode;
                result.anisoLevel = source.anisoLevel;
                result.mipMapBias = source.mipMapBias;
                if (!originals.TryGetValue(source, out var pixels))
                {
                    pixels = ReadPixels(source, result);
                    originals.Add(source, pixels);
                }

                // A+ 0.6.11 的 Cube 和 FX 天键正面、顶面均为高 U 朝屏幕左侧。
                int split = color == 3 ? width / 2 : color == 2 ? width : 0;
                var output = new Color32[pixels.Length];
                for (int y = 0, i = 0; y < height; ++y)
                for (int x = 0; x < width; ++x, ++i)
                {
                    var p = pixels[i];
                    int luma = (54 * p.r + 183 * p.g + 19 * p.b + 128) >> 8;
                    output[i] = (x < split ? Red : Blue)[luma];
                    output[i].a = p.a;
                }
                result.SetPixels32(output);
                result.Apply(true, true);
                textures.Add((source, color), result);
                return result;
            }
            catch
            {
                Object.Destroy(result);
                throw;
            }
        }

        // A+ 加载用户皮肤时丢弃 CPU 副本。每张原图只回读一次，并恢复 Unity 的渲染目标。
        private static Color32[] ReadPixels(Texture source, Texture2D result)
        {
            if (source is Texture2D readable && readable.isReadable &&
                (readable.format == TextureFormat.RGBA32 || readable.format == TextureFormat.RGB24))
                return readable.GetPixels32();

            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(source.width, source.height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                result.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                return result.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        internal Sprite Variant(Sprite source, int color)
        {
            if (source == null) throw new InvalidOperationException("当前皮肤缺少地键或长条。");
            if (sprites.TryGetValue((source, color), out var cached)) return cached;

            var texture = (Texture2D)Variant(source.texture, color);
            var rect = source.rect;
            var pivot = source.pivot;
            float ppu = source.pixelsPerUnit;
            var result = Sprite.Create(texture, rect, new Vector2(pivot.x / rect.width, pivot.y / rect.height),
                ppu, 0, SpriteMeshType.FullRect, source.border);
            if (result == null) throw new InvalidOperationException("无法创建手序预览贴图。");
            try
            {
                result.hideFlags = HideFlags.HideAndDontSave;
                // vertices 是相对于轴心的世界单位，OverrideGeometry 接受矩形内的像素坐标。
                var vertices = source.vertices;
                for (int i = 0; i < vertices.Length; ++i)
                {
                    var point = vertices[i] * ppu + pivot;
                    vertices[i] = new Vector2(Mathf.Clamp(point.x, 0, rect.width), Mathf.Clamp(point.y, 0, rect.height));
                }
                result.OverrideGeometry(vertices, source.triangles);
                sprites.Add((source, color), result);
                return result;
            }
            catch
            {
                Object.Destroy(result);
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var sprite in sprites.Values) Object.Destroy(sprite);
            foreach (var texture in textures.Values) Object.Destroy(texture);
            sprites.Clear();
            textures.Clear();
            originals.Clear();
        }
    }
}
