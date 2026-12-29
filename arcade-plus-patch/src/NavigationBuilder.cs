using System;
using Ao.Bridge;
using System.Collections.Generic;
using System.Linq;
using Arcade.Compose;
using Arcade.Compose.Editing;
using System.Reflection;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AFFinOne.AoBridge
{
    /// <summary>只读导航数据与皮肤导出；所有方法在 Unity 主线程调用。</summary>
    internal sealed class NavigationBuilder
    {
        internal static string ScrollGroupId(ArcTimingGroup group) => group == null ? "default" : group.GetHashCode().ToString();
        private sealed class Asset
        {
            public Texture Texture;
            public Rect Rect;
            public int SpriteId;
        }
        private readonly Dictionary<string, Asset> assets = new Dictionary<string, Asset>();
        private string version = "";
        private static readonly FieldInfo RangeFrom = typeof(ArcTimingManager).GetField("earliestRenderTime", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RangeTo = typeof(ArcTimingManager).GetField("latestRenderTime", BindingFlags.Instance | BindingFlags.NonPublic);

        public static JObject State(string chartId, long revision)
        {
            ArcGameplayManager game = ArcGameplayManager.Instance;
            bool loaded = game != null && game.Chart != null;
            ArcTimingManager timing = ArcTimingManager.Instance;
            ArcTimingGroup group = AdeTimingEditor.Instance != null ? AdeTimingEditor.Instance.currentTimingGroup : null;
            double from = loaded && timing != null ? (group != null ? group.earliestRenderTime : Convert.ToDouble(RangeFrom?.GetValue(timing) ?? game.ChartTiming)) : 0;
            double to = loaded && timing != null ? (group != null ? group.latestRenderTime : Convert.ToDouble(RangeTo?.GetValue(timing) ?? game.ChartTiming)) : 0;
            return new JObject
            {
                ["NoteVelocity"] = timing != null ? timing.SettingVelocity : 30,
                ["BeatlineEnabled"] = AdeGridManager.Instance != null && AdeGridManager.Instance.EnableBeatline,
                ["BeatlineDensity"] = AdeGridManager.Instance != null ? AdeGridManager.Instance.BeatlineDensity : 0,
                ["BaseBpm"] = timing != null ? timing.BaseBpm : 100,
                ["ForwardDistance"] = 100000, ["ScrollGroup"] = ScrollGroupId(group),
                ["VisibleFrom"] = !double.IsNaN(from) && !double.IsInfinity(from) ? (JToken)new JValue(from) : JValue.CreateNull(),
                ["VisibleTo"] = !double.IsNaN(to) && !double.IsInfinity(to) ? (JToken)new JValue(to) : JValue.CreateNull(),
                ["ChartId"] = chartId, ["Revision"] = revision, ["ChartLoaded"] = loaded,
                ["Timing"] = loaded ? game.ChartTiming : 0,
                ["Length"] = loaded ? Math.Max(0, game.Length - game.ChartAudioOffset) : 0,
                ["Playing"] = loaded && game.IsPlaying,
                ["Speed"] = ArcAudioManager.Instance != null ? ArcAudioManager.Instance.PlayBackSpeed : 1
            };
        }

        public static JObject Seek(string chartId, JObject parameters)
        {
            if ((string)parameters["ChartId"] != chartId) throw new BridgeFault(BridgeErrorCode.ChartChanged);
            ArcGameplayManager game = ArcGameplayManager.Instance;
            int requested = parameters.Value<int>("Timing");
            game.ChartTiming = Math.Max(-game.ChartAudioOffset, Math.Min(game.Length - game.ChartAudioOffset, requested));
            game.ResetJudge();
            return new JObject { ["ChartId"] = chartId, ["Timing"] = game.ChartTiming };
        }

        public static JObject SetVelocity(string chartId, JObject parameters)
        {
            if ((string)parameters["ChartId"] != chartId) throw new BridgeFault(BridgeErrorCode.ChartChanged);
            int value = Math.Max(30, Math.Min(195, parameters.Value<int>("NoteVelocity")));
            if (ArcTimingManager.Instance.SettingVelocity != value) ArcTimingManager.Instance.SettingVelocity = value;
            return new JObject { ["ChartId"] = chartId, ["NoteVelocity"] = ArcTimingManager.Instance.SettingVelocity };
        }

        public static JObject Snapshot(string chartId, long revision, ObjectIdentityMap ids)
        {
            ArcGameplayManager game = ArcGameplayManager.Instance;
            ArcChart chart = game.Chart;
            JArray notes = new JArray();
            foreach (ArcTap tap in chart.Taps)
                notes.Add(new JObject { ["Id"] = ids.EnsureId(tap), ["Kind"] = "tap", ["Timing"] = tap.Timing,
                    ["EndTiming"] = tap.Timing, ["Track"] = tap.Track, ["NoInput"] = tap.NoInput() });
            foreach (ArcHold hold in chart.Holds)
                notes.Add(new JObject { ["Id"] = ids.EnsureId(hold), ["Kind"] = "hold", ["Timing"] = hold.Timing,
                    ["EndTiming"] = hold.EndTiming, ["Track"] = hold.Track, ["NoInput"] = hold.NoInput() });
            foreach (ArcArc arc in chart.Arcs)
                notes.Add(new JObject
                {
                    ["Id"] = ids.EnsureId(arc), ["Kind"] = "arc", ["Timing"] = arc.Timing, ["TimingGroup"] = arc.TimingGroup != null ? arc.TimingGroup.Id : 0,
                    ["EndTiming"] = arc.EndTiming, ["XStart"] = arc.XStart, ["XEnd"] = arc.XEnd,
                    ["YStart"] = arc.YStart, ["YEnd"] = arc.YEnd, ["Color"] = arc.Color,
                    ["CurveType"] = AffObjectCodec.CurveTypeName(arc.CurveType),
                    ["LineType"] = AffObjectCodec.LineTypeName(arc.LineType), ["Sfx"] = arc.IsSfx,
                    ["NoInput"] = arc.NoInput(), ["HasHead"] = arc.RenderHead && !arc.IsVoid && !arc.Designant,
                    ["ArcTaps"] = new JArray(arc.ArcTaps.Select(t => t.Timing))
                });
            JArray timings = new JArray();
            foreach (ArcTiming t in chart.Timings)
                timings.Add(new JObject { ["Timing"] = t.Timing, ["Bpm"] = t.Bpm, ["BeatsPerLine"] = t.BeatsPerLine });
            ArcTimingGroup scrollGroup = AdeTimingEditor.Instance != null ? AdeTimingEditor.Instance.currentTimingGroup : null;
            JArray scrollTimings = new JArray();
            foreach (ArcTiming t in ArcTimingManager.Instance.GetTiming(scrollGroup))
                scrollTimings.Add(new JObject { ["Timing"] = t.Timing, ["Bpm"] = t.Bpm, ["BeatsPerLine"] = t.BeatsPerLine });
            JArray widenings = new JArray();
            foreach (ArcSceneControl sc in chart.SceneControl)
                if (sc.Type == SceneControlType.EnwidenLanes)
                    widenings.Add(new JObject { ["Timing"] = sc.Timing, ["Duration"] = sc.Duration, ["Enable"] = sc.Enable });
            JArray combos = new JArray();
            foreach (ArcTap tap in chart.Taps) if (!tap.NoInput()) combos.Add(Combo(tap.Timing + 25, tap.Timing + 25, 1));
            foreach (ArcHold hold in chart.Holds)
            {
                if (hold.NoInput()) continue;
                if (hold.JudgeTimings.Count == 0) { try { hold.CalculateJudgeTimings(); } catch (Exception) { } }
                combos.Add(Combo(hold.Timing, hold.EndTiming, hold.JudgeTimings.Count));
            }
            var seen = new HashSet<ArcArc>();
            foreach (ArcArc arc in chart.Arcs)
            {
                if (arc.NoInput() || arc.Designant) continue;
                foreach (ArcArcTap tap in arc.ArcTaps) combos.Add(Combo(tap.Timing + 25, tap.Timing + 25, 1));
                if (arc.IsVariousSizedArctap) combos.Add(Combo(arc.Timing + 1, arc.Timing + 1, 1));
                if (arc.IsVoid || seen.Contains(arc)) continue;
                var connected = (arc.ArcGroup ?? new List<ArcArc> { arc }).Where(a => !a.NoInput() && !a.IsVoid && !a.Designant).ToList();
                int count = 0;
                foreach (ArcArc part in connected)
                {
                    seen.Add(part);
                    if (part.EndTiming > part.Timing && part.JudgeTimings.Count == 0) { try { part.CalculateJudgeTimings(); } catch (Exception) { } }
                    count += part.JudgeTimings.Count;
                }
                if (connected.Count > 0) combos.Add(Combo(connected.Min(a => a.Timing), connected.Max(a => a.EndTiming), count));
            }
            return new JObject { ["LayoutVersion"] = 4, ["ChartId"] = chartId, ["Revision"] = revision,
                ["ScrollTimings"] = scrollTimings, ["ScrollGroup"] = ScrollGroupId(scrollGroup),
                ["Length"] = Math.Max(0, game.Length - game.ChartAudioOffset), ["Notes"] = notes,
                ["Timings"] = timings, ["Widenings"] = widenings, ["Combos"] = combos };
        }

        private static JObject Combo(int start, int end, int count)
            => new JObject { ["Start"] = start, ["End"] = end, ["Count"] = count };

        public JObject Skin(string knownVersion)
        {
            RefreshAssets();
            JObject colors = Colors();
            JObject widths = Widths();
            JArray tracks = TrackParts();
            // 引用变化覆盖重新加载同名文件；读取实际应用的资源，包含默认回退。
            string signature = string.Join(";", assets.Select(p => p.Key + ":" + p.Value.Texture.GetInstanceID() +
                ":" + p.Value.SpriteId + ":" + p.Value.Rect.ToString())) + colors.ToString() + widths.ToString() + tracks.ToString();
            version = signature;
            if (version == knownVersion) return new JObject { ["Version"] = version };
            return new JObject { ["Version"] = version, ["Assets"] = new JArray(assets.Keys), ["Colors"] = colors, ["Widths"] = widths, ["TrackParts"] = tracks };
        }

        private JArray TrackParts()
        {
            var result = new JArray();
            var skin = ArcSkinManager.Instance;
            if (skin == null) return result;
            int index = 0;
            var seen = new HashSet<string>();
            foreach (var renderer in skin.TrackComponents)
            {
                if (renderer == null || renderer.sprite == null) continue;
                // A+ 用多块纵向重复的 Sprite 拼接地面；同一横向贴图只导出一次。
                string key = renderer.sprite.GetInstanceID() + ":" + renderer.bounds.min.x + ":" + renderer.bounds.max.x;
                if (!seen.Add(key)) continue;
                string name = "track-part-" + index++;
                Add(name, renderer.sprite);
                // Track 材质按 _XStart/_XEnd 选择主轨和左右边框；导出实际使用的纹理区间。
                Material material = renderer.sharedMaterial;
                if (material != null && material.HasProperty("_TextureWidth") && material.HasProperty("_XStart") && material.HasProperty("_XEnd"))
                {
                    float textureWidth = material.GetFloat("_TextureWidth");
                    if (textureWidth > 0)
                    {
                        float u0 = Mathf.Clamp01(material.GetFloat("_XStart") / textureWidth);
                        float u1 = Mathf.Clamp01(material.GetFloat("_XEnd") / textureWidth);
                        Asset asset = assets[name];
                        if (Math.Abs(u1 - u0) > 0.00001f)
                            asset.Rect = new Rect(asset.Rect.x + asset.Rect.width * Math.Min(u0, u1), asset.Rect.y,
                                asset.Rect.width * Math.Abs(u1 - u0), asset.Rect.height);
                    }
                }
                result.Add(new JObject { ["Asset"] = name,
                    ["Left"] = (4.25 - renderer.bounds.max.x) / 8.5,
                    ["Right"] = (4.25 - renderer.bounds.min.x) / 8.5 });
            }
            return result;
        }

        // ArcXToWorld 每 AFF 单位对应 8.5 世界单位。Tap/Hold 的 X 缩放由 A+ 固定为 1.53。
        private static JObject Widths()
        {
            ArcTapNoteManager tap = ArcTapNoteManager.Instance;
            ArcHoldNoteManager hold = ArcHoldNoteManager.Instance;
            ArcArcManager arc = ArcArcManager.Instance;
            Sprite tapSprite = tap != null && tap.TapNotePrefab != null ? tap.TapNotePrefab.GetComponent<SpriteRenderer>()?.sprite : null;
            Sprite holdSprite = hold != null ? hold.DefaultSprite : null;
            return new JObject
            {
                ["tap"] = tapSprite != null ? tapSprite.bounds.size.x * 1.53 / 8.5 : 0.4446,
                ["hold"] = holdSprite != null ? holdSprite.bounds.size.x * 1.53 / 8.5 : 0.4446,
                ["arctap"] = MeshWidth(arc != null ? arc.ArcTapPrefab : null, 0.525),
                ["sfx"] = MeshWidth(arc != null ? arc.SfxArcTapPrefab : null, 0.5)
            };
        }

        private static double MeshWidth(GameObject prefab, double fallback)
        {
            MeshFilter mesh = prefab != null ? prefab.GetComponentInChildren<MeshFilter>() : null;
            if (mesh == null || mesh.sharedMesh == null) return fallback;
            double width = Math.Abs(mesh.sharedMesh.bounds.size.x * mesh.transform.lossyScale.x) / 8.5;
            return width > 0 ? width : fallback;
        }

        private void RefreshAssets()
        {
            assets.Clear();
            ArcSkinManager skin = ArcSkinManager.Instance;
            if (skin != null)
            {
                Add("track", skin.TrackComponents.FirstOrDefault(r => r != null)?.sprite);
                Add("extra", skin.TrackExtraComponents.FirstOrDefault(r => r != null)?.sprite);
                Add("divider", skin.TrackLaneDividers.FirstOrDefault(r => r != null)?.sprite);
            }
            ArcTapNoteManager tap = ArcTapNoteManager.Instance;
            if (tap != null && tap.TapNotePrefab != null) Add("tap", tap.TapNotePrefab.GetComponent<SpriteRenderer>()?.sprite);
            ArcHoldNoteManager hold = ArcHoldNoteManager.Instance;
            if (hold != null) Add("hold", hold.DefaultSprite);
            ArcArcManager arc = ArcArcManager.Instance;
            if (arc != null)
            {
                Add("arctap", arc.ArcTapSkin);
                Add("sfx", arc.SfxArcTapNoteSkin);
            }
        }

        private void Add(string name, Sprite sprite)
        {
            if (sprite == null || sprite.texture == null) return;
            Rect rect;
            try { rect = sprite.textureRect; }
            catch (UnityException) { rect = sprite.rect; }
            assets[name] = new Asset { Texture = sprite.texture, Rect = rect, SpriteId = sprite.GetInstanceID() };
        }
        private void Add(string name, Texture texture)
        {
            if (texture == null) return;
            assets[name] = new Asset { Texture = texture, Rect = new Rect(0, 0, texture.width, texture.height) };
        }

        private static string Hex(Color color)
        {
            Color32 c = color;
            return "#" + c.a.ToString("X2") + c.r.ToString("X2") + c.g.ToString("X2") + c.b.ToString("X2");
        }
        private static JObject Colors()
        {
            JObject colors = new JObject();
            ArcArcManager arc = ArcArcManager.Instance;
            if (arc == null) return colors;
            colors["blueLow"] = Hex(arc.ArcBlueLow); colors["blueHigh"] = Hex(arc.ArcBlueHigh);
            colors["redLow"] = Hex(arc.ArcRedLow); colors["redHigh"] = Hex(arc.ArcRedHigh);
            colors["greenLow"] = Hex(arc.ArcGreenLow); colors["greenHigh"] = Hex(arc.ArcGreenHigh);
            colors["unknownLow"] = Hex(arc.ArcUnknownLow); colors["unknownHigh"] = Hex(arc.ArcUnknownHigh);
            colors["void"] = Hex(arc.ArcVoid); colors["designant"] = Hex(arc.ArcDesignant);
            colors["arctapDesignant"] = Hex(arc.ArcTapDesignant);
            return colors;
        }

        public JObject Export(JObject parameters)
        {
            string requestedVersion = (string)parameters["Version"];
            Skin(null);
            if (version != requestedVersion) throw new BridgeFault(BridgeErrorCode.SkinChanged);
            string name = (string)parameters["Name"];
            Asset asset;
            if (name == null || !assets.TryGetValue(name, out asset)) throw new BridgeFault(BridgeErrorCode.SkinAssetMissing);
            // 外部图片可能已由 A+ 标成不可读。只在皮肤变化时进行有界 GPU 回读，不运行游戏 Shader。
            Rect crop = asset.Rect;
            float scale = Math.Min(1f, 512f / Math.Max(crop.width, crop.height));
            int width = Math.Max(1, (int)(crop.width * scale)), height = Math.Max(1, (int)(crop.height * scale));
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            Texture2D copy = null;
            try
            {
                Graphics.Blit(asset.Texture, target,
                    new Vector2(crop.width / asset.Texture.width, crop.height / asset.Texture.height),
                    new Vector2(crop.x / asset.Texture.width, crop.y / asset.Texture.height));
                RenderTexture.active = target;
                copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply();
                byte[] png = ImageConversion.EncodeToPNG(copy);
                return new JObject { ["Version"] = version, ["Name"] = name, ["Png"] = Convert.ToBase64String(png) };
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                if (copy != null) UnityEngine.Object.Destroy(copy);
            }
        }
    }
}
