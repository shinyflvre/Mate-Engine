using System;
using System.Collections.Generic;
using UnityEngine;
using WeightTrack = MateEngine.Mmd.VmdMotion.Track<float>;

namespace MateEngine.Mmd
{
    // PMX morph names bind directly. On VRM, drive the same expression adapter
    // already used by the bundled dance player. Generic meshes can use aliases.
    sealed class VmdFace
    {
        readonly List<(WeightTrack track, SkinnedMeshRenderer mesh, int index, float restore)> targets = new();
        readonly List<(WeightTrack track, Action<float> set)> expressions = new();
        static readonly HashSet<string> facialMorphs = new(StringComparer.OrdinalIgnoreCase)
        {
            "まばたき","瞬き","ウィンク","ウィンク2","ウィンク左","ウィンク右","ウィンク2右","笑い","なごみ","びっくり","ジト目","瞳小","キリッ","星目","はぁと","はちゅ目","はっ","ハイライト消し","怒るいい子!",
            "あ","い","う","え","お","えーん","ん","▲","口","ω口","はんっ!","にこり","にっこり","にやり","にやり2","べろっ","てへぺろ","口角上げ","口角下げ","口横広げ","真面目","上下","困る","悲しい","怒り","照れ","涙","すぼめ",
            "eyeBlinkLeft","eyeBlinkRight","neutral"
        };
        internal static bool IsExpression(string normalizedName) =>
            facialMorphs.Contains(normalizedName) || Alias(normalizedName) != null;
        readonly UniversalBlendshapes universal;

        internal VmdFace(Animator animator, VmdMotion motion)
        {
            if (!motion.HasMorphs) return;
            universal = animator.GetComponentInChildren<UniversalBlendshapes>(true);
            if (!universal) universal = animator.GetComponentInParent<UniversalBlendshapes>();
            var renderers = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var renderer in renderers)
            {
                var mesh = renderer.sharedMesh;
                if (!mesh) continue;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = VmdMotion.Name(mesh.GetBlendShapeName(i));
                    if (!motion.Morphs.TryGetValue(name, out var track))
                    {
                        string alias = Alias(name);
                        if (alias == null || !motion.Morphs.TryGetValue(alias, out track)) continue;
                    }
                    // A snapshot taken mid-blink must never become the idle pose.
                    float restore = IsExpression(name) ? 0f : renderer.GetBlendShapeWeight(i);
                    targets.Add((track, renderer, i, restore));
                }
            }

            if (!universal || animator.GetComponent<PmxRig>()) return;
            void Map(Action<float> action, params string[] aliases)
            {
                foreach (string key in aliases)
                    if (motion.Morphs.TryGetValue(key, out var track))
                    {
                        expressions.Add((track, action));
                        return;
                    }
            }
            Map(v => universal.Blink = v, "まばたき", "瞬き", "Blink");
            Map(v => universal.Blink_L = v, "ウィンク", "ウィンク2", "ウィンク左", "Blink_L");
            Map(v => universal.Blink_R = v, "ウィンク右", "ウィンク2右", "Blink_R");
            Map(v => universal.A = v, "あ", "A");
            Map(v => universal.I = v, "い", "I");
            Map(v => universal.U = v, "う", "U");
            Map(v => universal.E = v, "え", "E");
            Map(v => universal.O = v, "お", "O");
            Map(v => universal.Joy = v, "にこり", "にっこり", "Joy");
            Map(v => universal.Angry = v, "怒り", "Angry");
            Map(v => universal.Sorrow = v, "困る", "悲しい", "Sorrow");
            Map(v => universal.Fun = v, "笑い", "Fun");
            Map(v => universal.Neutral = v, "真面目", "Neutral");
        }

        static string Alias(string name) => name.ToLowerInvariant() switch
        {
            "a" or "aa" or "vrc.v_aa" or "fcl_mth_a" => "あ",
            "i" or "ih" or "vrc.v_ih" or "fcl_mth_i" => "い",
            "u" or "ou" or "vrc.v_ou" or "fcl_mth_u" => "う",
            "e" or "ee" or "vrc.v_e" or "fcl_mth_e" => "え",
            "o" or "oh" or "vrc.v_oh" or "fcl_mth_o" => "お",
            "blink" or "fcl_eye_close" => "まばたき",
            "blinkleft" or "blink_l" or "fcl_eye_close_l" => "ウィンク",
            "blinkright" or "blink_r" or "fcl_eye_close_r" => "ウィンク右",
            "happy" or "joy" or "fcl_all_joy" => "にこり",
            "angry" or "fcl_all_angry" => "怒り",
            "sad" or "sorrow" or "fcl_all_sorrow" => "困る",
            "relaxed" or "fun" or "fcl_all_fun" => "笑い",
            _ => null
        };

        internal void Apply(float frame)
        {
            foreach (var t in targets)
                if (t.mesh && t.mesh.sharedMesh && t.index < t.mesh.sharedMesh.blendShapeCount)
                    t.mesh.SetBlendShapeWeight(t.index, 100f * Mathf.Clamp01(VmdMotion.Sample(t.track, frame)));
            if (universal)
                foreach (var e in expressions) e.set(Mathf.Clamp01(VmdMotion.Sample(e.track, frame)));
        }

        internal void Reset()
        {
            foreach (var t in targets)
                if (t.mesh && t.mesh.sharedMesh && t.index < t.mesh.sharedMesh.blendShapeCount)
                    t.mesh.SetBlendShapeWeight(t.index, t.restore);
            if (universal)
                foreach (var e in expressions) e.set(0f);
        }
    }
}
