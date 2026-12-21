using System;
using System.Collections.Generic;
using UnityEngine;

namespace MateEngine.Mmd
{
    // PMX append/grant bones (e.g. twist helpers, linked knees, eyes) run after
    // both the Mecanim and VMD poses but before the rigid-body simulation.
    [DefaultExecutionOrder(22500)]
    public sealed class PmxRig : MonoBehaviour
    {
        public Transform[] Bones;
        public string[] Names;
        public Vector3[] RestPositions, BindPositions;
        public Quaternion[] RestRotations;
        public int[] Parents, Order;
        public Transform Pelvis;
        public Vector3 PelvisRestPosition;
        public SkinnedMeshRenderer Renderer;
        internal PmxEffects Effects;

        struct Grant
        {
            public int Target, Source, Layer;
            public float Ratio;
            public bool Translate, Rotate;
            public Quaternion BaseRotation;
            public Vector3 BasePosition;
        }
        Grant[] grants = Array.Empty<Grant>();
        bool applied;

        internal void CacheGrants(PmxBone[] definitions)
        {
            var list = new List<Grant>();
            for (int i = 0; i < definitions.Length; i++)
            {
                var b = definitions[i];
                if ((uint)b.Source >= definitions.Length || b.Source == i || b.Influence == 0) continue;
                list.Add(new Grant { Target = i, Source = b.Source, Layer = b.Layer, Ratio = b.Influence,
                    Translate = (b.Flags & 0x200) != 0, Rotate = (b.Flags & 0x100) != 0 });
            }
            list.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Target.CompareTo(b.Target));
            grants = list.ToArray();
        }

        // A helper not keyed this frame must not accumulate the previous frame's grant.
        void Update()
        {
            if (!applied) return;
            foreach (var g in grants)
            {
                Transform t = Bones[g.Target];
                if (!t) continue;
                if (g.Rotate) t.localRotation = g.BaseRotation;
                if (g.Translate) t.localPosition = g.BasePosition;
            }
            applied = false;
            Effects?.RestoreBones();
        }

        void LateUpdate()
        {
            Effects?.Apply();
            for (int i = 0; i < grants.Length; i++)
            {
                ref var g = ref grants[i];
                Transform t = Bones[g.Target], s = Bones[g.Source];
                if (!t || !s) continue;
                if (g.Rotate)
                {
                    g.BaseRotation = t.localRotation;
                    t.localRotation = g.BaseRotation * Quaternion.SlerpUnclamped(Quaternion.identity, s.localRotation, g.Ratio);
                }
                if (g.Translate)
                {
                    g.BasePosition = t.localPosition;
                    t.localPosition = g.BasePosition + (s.localPosition - RestPositions[g.Source]) * g.Ratio;
                }
            }
            applied = true;
        }
    }
}
