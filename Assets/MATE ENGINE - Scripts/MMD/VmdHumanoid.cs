using System;
using System.Collections.Generic;
using UnityEngine;
using H = UnityEngine.HumanBodyBones;
using BoneTrack = MateEngine.Mmd.VmdMotion.Track<MateEngine.Mmd.VmdMotion.Pose>;

namespace MateEngine.Mmd
{
    // PMX axes are aligned with the model in its bind pose. Humanoid bind axes can
    // be arbitrary, so transfer each delta through the target parent's bind basis.
    sealed class VmdHumanoid
    {
        readonly Transform root;
        readonly VmdMotion motion;
        readonly Dictionary<H, Transform> bones = new();
        readonly Dictionary<string, SkeletonBone> skeleton = new(StringComparer.Ordinal);
        readonly Dictionary<Transform, Matrix4x4> bind = new();
        readonly List<Channel> channels = new();
        readonly BoneTrack mother, center, groove, waist, lower;
        readonly Channel pelvis, spine;
        readonly Vector3 hipsRest;
        internal float Scale { get; } = 1;

        sealed class Channel
        {
            internal Transform Target;
            internal Quaternion ParentInverse, BindRotation, Before;
            internal Vector3 BeforePosition;
            internal BoneTrack[] Tracks;

            internal void Apply(float frame, Quaternion prefix)
            {
                if (!Target) return;
                Quaternion rotation = prefix;
                foreach (var t in Tracks)
                    rotation *= VmdMotion.Sample(t, frame).Rotation;
                Target.localRotation = ParentInverse * rotation * BindRotation;
            }
        }

        internal VmdHumanoid(Animator animator, VmdMotion motion)
        {
            root = animator.transform;
            this.motion = motion;
            bind[root] = Matrix4x4.identity;
            if (animator.isHuman && animator.avatar && animator.avatar.isValid)
            {
                var desc = animator.avatar.humanDescription;
                if (desc.skeleton != null)
                    foreach (var b in desc.skeleton)
                        if (!string.IsNullOrEmpty(b.name)) skeleton.TryAdd(b.name, b);
                for (int i = 0; i < (int)H.LastBone; i++)
                {
                    var t = animator.GetBoneTransform((H)i);
                    if (t) bones.Add((H)i, t);
                }
            }

            // Some serialized avatars omit the source skeleton. Use inverse skin
            // bind poses before considering live transforms that may be mid-idle.
            if (skeleton.Count == 0)
            {
                foreach (var renderer in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!renderer.sharedMesh) continue;
                    var links = renderer.bones;
                    var matrices = renderer.sharedMesh.bindposes;
                    var meshSpace = root.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                    for (int i = 0; i < Math.Min(matrices.Length, links.Length); i++)
                        if (links[i]) bind.TryAdd(links[i], meshSpace * matrices[i].inverse);
                }
            }

            if (!Bone(H.Hips))
            {
                // A generic .me rig may have original MMD bone names.
                foreach (var t in animator.GetComponentsInChildren<Transform>(true))
                    if (t != root && motion.Bones.TryGetValue(VmdMotion.Name(t.name), out var track))
                        Add(t, Quaternion.identity, Quaternion.identity, track);
                return;
            }

            pelvis = Add(Bone(H.Hips), Quaternion.identity, Quaternion.identity);
            hipsRest = BindPosition(pelvis.Target);
            var foot = Bone(H.LeftFoot) ?? Bone(H.RightFoot);
            if (foot)
            {
                float height = hipsRest.y - BindPosition(foot).y;
                if (height > 0.0001f) Scale = height / 0.76f;
            }

            mother = Track("全ての親");
            center = Track("センター");
            groove = Track("グルーブ");
            waist = Track("腰");
            lower = Track("下半身");
            var chest = Bone(H.Chest);
            var upperChest = Bone(H.UpperChest);
            spine = Add(Bone(H.Spine), Quaternion.identity, Quaternion.identity, Track("上半身"),
                !chest ? Track("上半身2") : null, !chest && !upperChest ? Track("上半身3") : null);
            BindChannel(H.Chest, Track("上半身2"), !upperChest ? Track("上半身3") : null);
            BindChannel(H.UpperChest, Track("上半身3"));
            BindChannel(H.Neck, Track("首"));
            BindChannel(H.Head, !Bone(H.Neck) ? Track("首") : null, Track("頭"));
            BindChannel(H.LeftEye, Track("両目"), Track("左目"));
            BindChannel(H.RightEye, Track("両目"), Track("右目"));
            BindChannel(H.LeftUpperLeg, Track("左足"));
            BindChannel(H.RightUpperLeg, Track("右足"));
            BindChannel(H.LeftLowerLeg, Track("左ひざ", "左膝"));
            BindChannel(H.RightLowerLeg, Track("右ひざ", "右膝"));
            BindChannel(H.LeftFoot, Track("左足首"));
            BindChannel(H.RightFoot, Track("右足首"));
            BindChannel(H.LeftToes, Track("左つま先", "左足先EX"));
            BindChannel(H.RightToes, Track("右つま先", "右足先EX"));
            Arm("左", -1, H.LeftShoulder, H.LeftUpperArm, H.LeftLowerArm, H.LeftHand, H.LeftThumbProximal);
            Arm("右", 1, H.RightShoulder, H.RightUpperArm, H.RightLowerArm, H.RightHand, H.RightThumbProximal);
        }

        internal Transform Bone(H id) => bones.TryGetValue(id, out var t) ? t : null;
        internal Vector3 BindPosition(Transform t) => Bind(t).GetColumn(3);
        internal Matrix4x4 Bind(Transform t)
        {
            if (!t) return Matrix4x4.identity;
            if (bind.TryGetValue(t, out var matrix)) return matrix;
            var local = skeleton.TryGetValue(t.name, out var rest)
                ? Matrix4x4.TRS(rest.position, rest.rotation, rest.scale)
                : Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);
            return bind[t] = Bind(t.parent) * local;
        }

        BoneTrack Track(string name, string alternate = null)
        {
            if (motion.Bones.TryGetValue(name, out var track)) return track;
            return alternate != null && motion.Bones.TryGetValue(alternate, out track) ? track : null;
        }

        Channel Add(Transform bone, Quaternion parentCorrection, Quaternion correction, params BoneTrack[] tracks)
        {
            if (!bone) return null;
            var channel = new Channel
            {
                Target = bone, Tracks = tracks, Before = bone.localRotation, BeforePosition = bone.localPosition,
                ParentInverse = Quaternion.Inverse(parentCorrection * Bind(bone.parent).rotation),
                BindRotation = correction * Bind(bone).rotation
            };
            channels.Add(channel);
            return channel;
        }

        void BindChannel(H id, params BoneTrack[] tracks) =>
            Add(Bone(id), Quaternion.identity, Quaternion.identity, tracks);

        void Arm(string side, int sign, H shoulder, H upper, H elbow, H wrist, H firstFinger)
        {
            var arm = Bone(upper);
            var forearm = Bone(elbow);
            if (!arm || !forearm) return;

            // Convert the target T pose to the typical MMD A pose before applying
            // the motion. Correct the basis for every downstream finger as well.
            Vector3 direction = BindPosition(forearm) - BindPosition(arm);
            var correction = direction.sqrMagnitude < 1e-10f ? Quaternion.identity :
                Quaternion.FromToRotation(direction, new Vector3(sign, -0.75f, 0));
            var shoulderParent = Track(side + "肩P");
            var shoulderTrack = Track(side + "肩");
            BindChannel(shoulder, shoulderParent, shoulderTrack);
            Add(arm, Quaternion.identity, correction, Bone(shoulder) ? null : shoulderParent,
                Bone(shoulder) ? null : shoulderTrack, Track(side + "腕"), Track(side + "腕捩", side + "腕捻"));
            Add(forearm, correction, correction, Track(side + "ひじ", side + "肘"), Track(side + "手捩", side + "手捻"));
            Add(Bone(wrist), correction, correction, Track(side + "手首"));
            string[] fingers = { "親指", "人指", "中指", "薬指", "小指" };
            for (int finger = 0; finger < fingers.Length; finger++)
            {
                for (int joint = 0; joint < 3; joint++)
                {
                    var target = Bone(firstFinger + (finger * 3 + joint));
                    int index = finger == 0 ? joint : joint + 1;
                    var track = Track(side + fingers[finger] + index,
                        finger == 1 ? side + "人差指" + index : null);
                    Add(target, correction, correction, track);
                }
            }
        }

        internal void Apply(float frame)
        {
            if (pelvis == null)
            {
                foreach (var c in channels)
                {
                    if (!c.Target) continue;
                    var pose = VmdMotion.Sample(c.Tracks[0], frame);
                    c.Target.SetLocalPositionAndRotation(c.BeforePosition + pose.Offset,
                        c.ParentInverse * pose.Rotation * c.BindRotation);
                }
                return;
            }

            var m = VmdMotion.Sample(mother, frame);
            var c0 = VmdMotion.Sample(center, frame);
            var g = VmdMotion.Sample(groove, frame);
            var w = VmdMotion.Sample(waist, frame);
            var l = VmdMotion.Sample(lower, frame);
            Quaternion body = m.Rotation * c0.Rotation * g.Rotation * w.Rotation;
            var offset = new Vector3(0, 0.12f * Scale, 0);
            Vector3 position = m.Offset * Scale + m.Rotation * (hipsRest - offset + c0.Offset * Scale) +
                m.Rotation * c0.Rotation * (g.Offset * Scale + g.Rotation * (offset + w.Offset * Scale)) +
                body * (l.Offset * Scale);
            if (pelvis.Target) pelvis.Target.position = root.TransformPoint(position);

            // MMD upper and lower body controls share a parent. In Unity the
            // spine is a child of hips and must cancel the lower-body rotation.
            Quaternion undoLower = Quaternion.Inverse(l.Rotation);
            foreach (var channel in channels)
                channel.Apply(frame, channel == pelvis ? body * l.Rotation :
                    channel == spine ? undoLower : Quaternion.identity);
        }

        internal void Reset()
        {
            foreach (var c in channels)
            {
                if (!c.Target) continue;
                c.Target.localRotation = c.Before;
                if (pelvis == null || c == pelvis) c.Target.localPosition = c.BeforePosition;
            }
        }
    }
}
