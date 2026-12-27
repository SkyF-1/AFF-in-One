using System;
using System.Collections.Generic;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AFFinOne.AoBridge
{
    // 只在 Unity 主线程，且只在一次预览期间持有渲染实例。永远不改预制件、原材质或 Arc.Color。
    internal sealed class FingeringPreview : IDisposable
    {
        private readonly FingeringTextures textures = new FingeringTextures();
        private readonly Dictionary<(Material, Texture), Material> materials = new Dictionary<(Material, Texture), Material>();
        private readonly List<Ground> ground = new List<Ground>();
        private readonly List<Sky> sky = new List<Sky>();
        private readonly List<(ArcArc Arc, int Color)> arcs = new List<(ArcArc, int)>();
        internal int Count => ground.Count + sky.Count + arcs.Count;

        internal void Apply(ArcChart chart, ObjectIdentityMap ids, JArray notes)
        {
            if (chart == null || notes == null) throw new ArgumentException("缺少谱面或手序数据。");
            // 已删除的对象可能仍在撤销栈中。仅接受当前谱面的可输入物件。
            var members = new Dictionary<long, ArcNote>();
            foreach (var tap in chart.Taps) if (!tap.NoInput()) members.Add(ids.EnsureId(tap), tap);
            foreach (var hold in chart.Holds) if (!hold.NoInput()) members.Add(ids.EnsureId(hold), hold);
            foreach (var arc in chart.Arcs)
                if (!arc.NoInput() && !arc.Designant) members.Add(ids.EnsureId(arc), arc);

            var seen = new HashSet<(long, int)>();
            foreach (JToken entry in notes)
            {
                long id = (long)entry["Id"];
                int index = (int)entry["ArcTapIndex"];
                int color = (int)entry["Color"];
                if (!members.TryGetValue(id, out var note) || !seen.Add((id, index)) ||
                    color < 1 || color > 3 || index < -1)
                    throw new ArgumentException("物件已失效或手序数据无效。");
                if (note is ArcArc arc)
                {
                    if (index >= 0 && index < arc.ArcTaps.Count || index == -1 && arc.IsVariousSizedArctap)
                        sky.Add(new Sky(arc, index, color));
                    else if (index == -1 && !arc.IsVoid && color != 3)
                        arcs.Add((arc, color));
                    else throw new ArgumentException("无法定位音弧或天键。");
                }
                else if (index == -1 && color != 3) ground.Add(new Ground(note, color));
                else throw new ArgumentException("地键或长条只能指定一只手。");
            }
            Refresh(true);
        }

        // A+ 在 Update 中切换长按高亮和皮肤，重建弧时还会重新实例化天键。
        // 只在来源变化时更换贴图。保留 A+ 的透明度、选中状态和每个实例的着色器参数。
        internal void Refresh(bool initial = false)
        {
            foreach (var item in ground)
                if (initial || item.Note.Enable) item.Refresh(this);
            foreach (var item in sky) item.Refresh(this);
            foreach (var item in arcs)
            {
                if (!initial && !item.Arc.Enable) continue;
                var renderer = item.Arc.arcRenderer;
                if (renderer == null) throw new InvalidOperationException("音弧渲染器不可用。");
                float a = renderer.Alpha;
                bool left = item.Color == 1;
                renderer.HighColor = left ? new Color(0.475f, 0.89f, 1, a) : new Color(1, 0.584f, 0.64f, a);
                renderer.LowColor = left ? new Color(0.082f, 0.62f, 0.98f, a) : new Color(0.98f, 0.27f, 0.376f, a);
            }
        }

        private Material WithTexture(Material source, Texture texture)
        {
            if (source == null || texture == null || !source.HasProperty("_MainTex"))
                throw new InvalidOperationException("当前皮肤缺少可用的音符贴图。");
            if (!materials.TryGetValue((source, texture), out var variant))
            {
                variant = new Material(source) { hideFlags = HideFlags.HideAndDontSave, mainTexture = texture };
                materials.Add((source, texture), variant);
            }
            return variant;
        }

        private sealed class Ground
        {
            internal readonly ArcNote Note;
            private readonly int color;
            private SpriteRenderer renderer;
            private Sprite original, preview;
            private Material source, variant;

            internal Ground(ArcNote note, int color)
            {
                Note = note;
                this.color = color;
            }

            internal void Refresh(FingeringPreview owner)
            {
                var current = Note.spriteRenderer;
                if (current == null) throw new InvalidOperationException("地键渲染器不可用。");
                if (current != renderer)
                {
                    renderer = current;
                    source = renderer.sharedMaterial;
                    preview = null;
                }
                var sprite = renderer.sprite;
                if (sprite == null) throw new InvalidOperationException("地键或长条没有贴图。");
                if (sprite == preview) return;
                original = sprite;
                preview = owner.textures.Variant(sprite, color);
                variant = owner.WithTexture(source, preview.texture);
                renderer.sharedMaterial = variant;
                renderer.sprite = preview;
            }

            internal void Restore()
            {
                if (renderer == null) return;
                if (renderer.sharedMaterial == variant) renderer.sharedMaterial = source;
                if (renderer.sprite == preview) renderer.sprite = original;
            }
        }

        private sealed class Sky
        {
            private readonly ArcArc parent;
            private readonly int index, color;
            private MeshRenderer renderer;
            private Material[] original;
            private Texture[] sources;

            internal Sky(ArcArc arc, int index, int color)
            {
                parent = arc;
                this.index = index;
                this.color = color;
            }

            internal void Refresh(FingeringPreview owner)
            {
                var note = index < 0 ? parent.ConvertedVariousSizedArctap : parent.ArcTaps[index];
                var current = note?.ModelRenderer;
                if (current == null) throw new InvalidOperationException("天键模型不可用。");
                if (current != renderer)
                {
                    renderer = current;
                    original = renderer.sharedMaterials;
                    if (original.Length == 0) throw new InvalidOperationException("天键缺少材质。");
                    sources = new Texture[original.Length];
                }
                // 普通和 FX 模型可能有不同数量的材质。换肤只更新宿主材质上的主贴图。
                if (!note.Enable && sources[0] != null) return;
                Material[] variants = null;
                for (int i = 0; i < original.Length; i++)
                {
                    var texture = original[i].mainTexture;
                    if (texture == null) throw new InvalidOperationException("天键缺少贴图。");
                    if (texture == sources[i]) continue;
                    variants ??= new Material[original.Length];
                    sources[i] = texture;
                }
                if (variants == null) return;
                for (int i = 0; i < variants.Length; i++)
                    variants[i] = owner.WithTexture(original[i], owner.textures.Variant(sources[i], color));
                renderer.sharedMaterials = variants;
            }

            internal void Restore()
            {
                if (renderer != null && original != null) renderer.sharedMaterials = original;
            }
        }

        public void Dispose()
        {
            // 换谱时部分实例可能已被 Unity 销毁，单个恢复失败也要继续处理其他实例。
            foreach (var item in ground)
                try { item.Restore(); } catch (Exception ex) { Debug.LogWarning(ex); }
            foreach (var item in sky)
                try { item.Restore(); } catch (Exception ex) { Debug.LogWarning(ex); }
            foreach (var item in arcs)
                try { if (item.Arc.arcRenderer != null) item.Arc.arcRenderer.ReloadColor(); }
                catch (Exception ex) { Debug.LogWarning(ex); }
            foreach (var material in materials.Values) UnityEngine.Object.Destroy(material);
            textures.Dispose();
        }
    }
}
