using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace MateEngine.Mmd
{
    // Non-vertex morphs use the same named control channels as facial shapes.
    // Unity can then key them in both existing animation clips and raw VMD songs.
    internal sealed class PmxEffects
    {
        internal readonly struct Binding
        {
            public readonly int Shape;
            public readonly PmxMorph Morph;
            public readonly float Factor;
            public Binding(int shape, PmxMorph morph, float factor)
            {
                Shape = shape; Morph = morph; Factor = factor;
            }
        }

        readonly PmxRig rig;
        readonly Binding[] bindings;
        readonly float[] previous;
        readonly Dictionary<int, Pose> originals = new Dictionary<int, Pose>();
        readonly Vector2[] uv;
        readonly Vector4[] extra;
        Vector2[] modifiedUV;
        Vector4[] modifiedExtra;
        readonly PmxMaterial[] materials;
        readonly Dictionary<int, PmxTint> tints = new Dictionary<int, PmxTint>();
        readonly List<Material> targets = new List<Material>();

        public PmxEffects(PmxRig rig, PmxData model, List<Binding> bindings)
        {
            this.rig = rig;
            this.bindings = bindings.ToArray();
            previous = new float[bindings.Count];
            long costs = 0;
            foreach (var b in bindings)
            {
                costs += b.Morph.Indices.Length;
                if (b.Morph.Type == 3) uv = model.UV;
                else if (b.Morph.Type == 4) extra = model.AdditionalUV;
                else if (b.Morph.Type == 8)
                {
                    materials = model.Materials;
                    foreach (int i in b.Morph.Indices) if (i < 0) costs += materials.Length;
                }
                if (costs > 6000000) throw new InvalidDataException("Too many PMX morph effects.");
            }
        }

        public void RestoreBones()
        {
            foreach (var pair in originals)
                rig.Bones[pair.Key].SetLocalPositionAndRotation(pair.Value.position, pair.Value.rotation);
            originals.Clear();
        }

        public void Apply()
        {
            if (!rig.Renderer) return;
            bool updateUV = false, updateExtra = false, updateMaterial = false;
            int channel = -1;
            float input = 0f;
            for (int i = 0; i < bindings.Length; i++)
            {
                ref readonly var b = ref bindings[i];
                if (b.Shape != channel)
                {
                    channel = b.Shape;
                    input = rig.Renderer.GetBlendShapeWeight(channel) * .01f;
                }
                float weight = input * b.Factor;
                if (b.Morph.Type == 2)
                {
                    if (weight != 0) MoveBones(b.Morph, weight);
                    continue;
                }
                if (weight == previous[i]) continue;
                previous[i] = weight;
                updateUV |= b.Morph.Type == 3;
                updateExtra |= b.Morph.Type == 4;
                updateMaterial |= b.Morph.Type == 8;
            }

            // Recompute from authored values, only when a weight changed. This
            // also avoids drift when repeatedly seeking across a morph.
            if (!updateUV && !updateExtra && !updateMaterial) return;
            if (updateUV)
            {
                modifiedUV ??= new Vector2[uv.Length];
                Array.Copy(uv, modifiedUV, uv.Length);
            }
            if (updateExtra)
            {
                modifiedExtra ??= new Vector4[extra.Length];
                Array.Copy(extra, modifiedExtra, extra.Length);
            }
            if (updateMaterial) tints.Clear();

            for (int i = 0; i < bindings.Length; i++)
            {
                var m = bindings[i].Morph;
                float weight = previous[i];
                if (updateUV && m.Type == 3 && weight != 0)
                    for (int j = 0; j < m.Indices.Length; j++) modifiedUV[m.Indices[j]] += (Vector2)m.UV[j] * weight;
                if (updateExtra && m.Type == 4 && weight != 0)
                    for (int j = 0; j < m.Indices.Length; j++) modifiedExtra[m.Indices[j]] += m.UV[j] * weight;
                if (updateMaterial && m.Type == 8)
                {
                    for (int j = 0; j < m.Indices.Length; j++)
                    {
                        int id = m.Indices[j];
                        if (id >= 0) Tint(id, m.Tints[j], weight);
                        else for (int k = 0; k < materials.Length; k++) Tint(k, m.Tints[j], weight);
                    }
                }
            }
            if (updateUV) rig.Renderer.sharedMesh.SetUVs(0, modifiedUV);
            if (updateExtra) rig.Renderer.sharedMesh.SetUVs(1, modifiedExtra);
            if (updateMaterial)
            {
                rig.Renderer.GetSharedMaterials(targets);
                foreach (var pair in tints)
                    if (pair.Key < targets.Count && targets[pair.Key]) SetMaterial(pair.Key, targets[pair.Key], pair.Value);
            }
        }

        void MoveBones(PmxMorph morph, float weight)
        {
            for (int j = 0; j < morph.Indices.Length; j++)
            {
                int id = morph.Indices[j];
                Transform t = rig.Bones[id];
                if (!originals.ContainsKey(id)) originals.Add(id, new Pose(t.localPosition, t.localRotation));
                t.localPosition += morph.Deltas[j] * weight;
                t.localRotation *= Quaternion.SlerpUnclamped(Quaternion.identity, morph.Rotations[j], weight);
            }
        }

        void Tint(int index, PmxTint op, float w)
        {
            if (!tints.TryGetValue(index, out var value))
            {
                var m = materials[index];
                value = new PmxTint { Diffuse = m.Diffuse, Ambient = m.Ambient, Specular = m.Specular, Edge = m.EdgeColor,
                    EdgeSize = m.EdgeSize, Shininess = m.Shininess, Texture = Color.white, Sphere = Color.white, Toon = Color.white };
            }
            Color ApplyColor(Color from, Color param) =>
                op.Add ? from + param * w : from * Color.LerpUnclamped(Color.white, param, w);
            float ApplyValue(float from, float param) =>
                op.Add ? from + param * w : from * Mathf.LerpUnclamped(1, param, w);
            value.Diffuse = ApplyColor(value.Diffuse, op.Diffuse);
            value.Ambient = ApplyColor(value.Ambient, op.Ambient);
            value.Specular = ApplyColor(value.Specular, op.Specular);
            value.Edge = ApplyColor(value.Edge, op.Edge);
            value.Shininess = ApplyValue(value.Shininess, op.Shininess);
            value.EdgeSize = ApplyValue(value.EdgeSize, op.EdgeSize);
            value.Texture = ApplyColor(value.Texture, op.Texture);
            value.Sphere = ApplyColor(value.Sphere, op.Sphere);
            value.Toon = ApplyColor(value.Toon, op.Toon);
            tints[index] = value;
        }

        void SetMaterial(int id, Material m, PmxTint value)
        {
            if (m.HasProperty("_MToonVersion"))
            {
                PmxMaterials.ApplyMToon(id, m, materials[id], value);
                return;
            }
            m.SetVector("_Color", value.Diffuse);
            m.SetVector("_Ambient", value.Ambient);
            m.SetVector("_Specular", value.Specular);
            m.SetFloat("_Shininess", Mathf.Max(0, value.Shininess));
            m.SetVector("_EdgeColor", value.Edge);
            bool edges = (materials[id].Flags & 16) != 0 && value.EdgeSize > 0 && value.Edge.a > 0;
            m.SetFloat("_EdgeSize", edges ? value.EdgeSize : 0f);
            m.SetShaderPassEnabled("Always", edges);
            m.SetVector("_TextureTint", value.Texture);
            m.SetVector("_SphereTint", value.Sphere);
            m.SetVector("_ToonTint", value.Toon);
            bool transparent = value.Diffuse.a * value.Texture.a < .999f;
            m.SetInt("_ZWrite", transparent ? 0 : 1);
            m.SetOverrideTag("RenderType", transparent ? "Transparent" : "TransparentCutout");
            m.renderQueue = transparent ? (int)RenderQueue.Transparent + Math.Min(id, 999)
                                        : (int)RenderQueue.Geometry + Math.Min(id, 499);
        }
    }
}
