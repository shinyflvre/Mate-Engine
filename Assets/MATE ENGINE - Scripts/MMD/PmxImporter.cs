using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace MateEngine.Mmd
{
    // The Unity object creation stage runs on the main thread. Failure leaves
    // the previous avatar intact, including when a texture or rig is malformed.
    public static class PmxImporter
    {
        public static GameObject Build(PmxData data, string path)
        {
            string modelName = string.IsNullOrWhiteSpace(data.Name) ? Path.GetFileNameWithoutExtension(path) : data.Name;
            var root = new GameObject("PMX_" + SafeName(modelName));
            try
            {
                var assets = root.AddComponent<MmdAssets>();
                var rig = root.AddComponent<PmxRig>();
                CreateBones(rig, data);
                var avatar = assets.Own(new PmxHumanoid(rig, data.Bones).Build());
                avatar.name = modelName;
                var mesh = assets.Own(new Mesh { name = modelName });
                CreateMesh(mesh, data, rig);

                var body = new GameObject("Body");
                body.transform.SetParent(root.transform, false);
                var renderer = rig.Renderer = body.AddComponent<SkinnedMeshRenderer>();
                renderer.bones = rig.Bones;
                renderer.rootBone = root.transform;
                renderer.quality = SkinQuality.Bone4;
                renderer.sharedMesh = mesh;
                renderer.sharedMaterials = PmxMaterials.Build(data, path, assets);
                renderer.localBounds = mesh.bounds;
                renderer.updateWhenOffscreen = true;
                var animator = root.AddComponent<Animator>();
                animator.avatar = avatar;
                animator.applyRootMotion = false;
                return root;
            }
            catch
            {
                root.SetActive(false);
                UnityEngine.Object.Destroy(root);
                throw;
            }
        }

        static string SafeName(string name) => name.Replace('/', '_').Replace('\0', '_');

        static void CreateBones(PmxRig rig, PmxData data)
        {
            int n = data.Bones.Length;
            rig.Bones = new Transform[n];
            rig.Names = new string[n];
            rig.Parents = new int[n];
            rig.BindPositions = new Vector3[n];
            rig.RestPositions = new Vector3[n];
            rig.RestRotations = new Quaternion[n];
            rig.Order = data.Order;
            var used = new HashSet<string>(StringComparer.Ordinal) { rig.name, "ME_PMX_Hips", "Body" };
            foreach (int i in data.Order)
            {
                var b = data.Bones[i];
                string name = string.IsNullOrWhiteSpace(b.Name) ? "Bone" : SafeName(b.Name);
                if (!used.Add(name))
                {
                    name += "_" + i;
                    while (!used.Add(name)) name += "_";
                }
                var t = new GameObject(name).transform;
                t.SetParent(b.Parent < 0 ? rig.transform : rig.Bones[b.Parent], false);
                t.localPosition = b.Position - (b.Parent < 0 ? Vector3.zero : data.Bones[b.Parent].Position);
                rig.Bones[i] = t;
                rig.Names[i] = b.Name;
                rig.Parents[i] = b.Parent;
                rig.BindPositions[i] = b.Position;
            }
            rig.CacheGrants(data.Bones);
        }

        static void CreateMesh(Mesh mesh, PmxData data, PmxRig rig)
        {
            if (data.Vertices.Length > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = data.Vertices;
            mesh.normals = data.Normals;
            mesh.uv = data.UV;
            if (data.AdditionalUV != null) mesh.SetUVs(1, data.AdditionalUV);
            mesh.SetUVs(2, data.Edges);
            mesh.subMeshCount = data.Materials.Length;
            int start = 0;
            for (int i = 0; i < data.Materials.Length; ++i)
            {
                int count = data.Materials[i].IndexCount;
                mesh.SetTriangles(data.Indices, start, count, i, false);
                start += count;
            }
            mesh.RecalculateBounds();
            var bind = new Matrix4x4[rig.Bones.Length];
            for (int i = 0; i < bind.Length; ++i)
                bind[i] = rig.Bones[i].worldToLocalMatrix * rig.transform.localToWorldMatrix;
            mesh.bindposes = bind;
            mesh.boneWeights = data.Weights;
            AddShapes(mesh, data, rig);
        }

        static void AddShapes(Mesh mesh, PmxData data, PmxRig rig)
        {
            // PMX morphs are sparse. Use only one dense buffer and clear just the
            // touched entries. Resolve group morphs by accumulating child offsets.
            var buffer = new Vector3[data.Vertices.Length];
            var touched = new HashSet<int>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var active = new bool[data.Morphs.Length];
            var effects = new List<PmxEffects.Binding>();
            int operations = 0;
            long denseSize = 0;
            bool truncated = false;
            void Accumulate(int index, float amount, int depth)
            {
                if ((uint)index >= data.Morphs.Length || active[index] || depth > 16 || amount == 0) return;
                var m = data.Morphs[index];
                if (m.Indices == null) return;
                operations += 1 + m.Indices.Length;
                if (operations > 30000000) throw new InvalidDataException("PMX morph groups exceed the supported expansion limit.");
                active[index] = true;
                if (m.Type == 1)
                {
                    for (int j = 0; j < m.Indices.Length; j++)
                    {
                        int v = m.Indices[j];
                        buffer[v] += m.Deltas[j] * amount;
                        touched.Add(v);
                    }
                }
                else if (m.Weights != null)
                {
                    for (int j = 0; j < m.Indices.Length; j++)
                        Accumulate(m.Indices[j], amount * m.Weights[j], depth + 1);
                }
                else if (m.Indices.Length != 0 && (m.Type != 4 || data.AdditionalUV != null))
                {
                    if (effects.Count >= 100000 || !float.IsFinite(amount)) throw new InvalidDataException("Invalid PMX morph graph.");
                    effects.Add(new PmxEffects.Binding(mesh.blendShapeCount, m, amount));
                }
                active[index] = false;
            }
            for (int i = 0; i < data.Morphs.Length; i++)
            {
                var m = data.Morphs[i];
                if (m.Indices == null || string.IsNullOrEmpty(m.Name) || !names.Add(m.Name)) continue;
                int before = effects.Count;
                Accumulate(i, 1, 0);
                if (touched.Count == 0 && effects.Count == before) continue;
                denseSize += buffer.Length;
                if (denseSize > 120000000)
                {
                    effects.RemoveRange(before, effects.Count - before);
                    truncated = true;
                    break;
                }
                mesh.AddBlendShapeFrame(m.Name, 100f, buffer, null, null);
                foreach (int v in touched) buffer[v] = Vector3.zero;
                touched.Clear();
            }
            if (truncated) Debug.LogWarning("PMX has too many morphs for its vertex count. Remaining blendshapes were skipped.");
            if (effects.Count != 0) rig.Effects = new PmxEffects(rig, data, effects);
        }
    }
}
