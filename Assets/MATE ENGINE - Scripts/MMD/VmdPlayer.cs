using System;
using System.Collections.Generic;
using UnityEngine;
using BoneTrack = MateEngine.Mmd.VmdMotion.Track<MateEngine.Mmd.VmdMotion.Pose>;
using Pose = MateEngine.Mmd.VmdMotion.Pose;

namespace MateEngine.Mmd
{
    // One binding per avatar and song. The media player supplies the same absolute time
    // for poses, IK, expressions and audio, including during backwards seeks.
    public sealed class VmdPlayer
    {
        readonly Animator animator;
        readonly VmdMotion motion;
        readonly PmxRig pmx;
        readonly VmdHumanoid humanoid;
        readonly VmdFace face;
        readonly BoneTrack[] tracks;
        readonly VmdLeg left, right;
        readonly Dictionary<string, int> indices;
        readonly BoneTrack mother, groove, waist;
        readonly UnityEngine.Pose[] previous;
        readonly List<(int index, BoneTrack track, bool prepend)> folded = new();
        int centerIndex = -1;

        public VmdPlayer(Animator animator, VmdMotion motion)
        {
            if (!animator) throw new ArgumentNullException(nameof(animator));
            this.animator = animator;
            this.motion = motion ?? throw new ArgumentNullException(nameof(motion));
            pmx = animator.GetComponent<PmxRig>();
            face = new VmdFace(animator, motion);
            if (!motion.HasBones) return;

            if (pmx)
            {
                tracks = new BoneTrack[pmx.Bones.Length];
                indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < tracks.Length; i++)
                {
                    string name = VmdMotion.Name(pmx.Names[i]);
                    indices.TryAdd(name, i);
                    motion.Bones.TryGetValue(name, out tracks[i]);
                }
                // English-only imported rigs can still consume Japanese dances
                // via the Humanoid avatar prepared by PmxImporter.
                if (!indices.ContainsKey("上半身") && !indices.ContainsKey("左腕") &&
                    (motion.Bones.ContainsKey("上半身") || motion.Bones.ContainsKey("左腕")))
                    pmx = null;
            }
            if (pmx)
            {
                previous = new UnityEngine.Pose[tracks.Length + 1];
                for (int i = 0; i < tracks.Length; i++)
                {
                    var bone = pmx.Bones[i];
                    previous[i] = new UnityEngine.Pose(bone.localPosition, bone.localRotation);
                }
                if (pmx.Pelvis)
                    previous[tracks.Length] = new UnityEngine.Pose(pmx.Pelvis.localPosition, pmx.Pelvis.localRotation);
                // Semi-standard MMD motion channels can exist even when their controls
                // are missing from an older PMX skeleton.
                if (indices.TryGetValue("センター", out int index))
                {
                    centerIndex = index;
                    if (!indices.ContainsKey("全ての親")) motion.Bones.TryGetValue("全ての親", out mother);
                    if (!indices.ContainsKey("グルーブ")) motion.Bones.TryGetValue("グルーブ", out groove);
                    if (!indices.ContainsKey("腰")) motion.Bones.TryGetValue("腰", out waist);
                }
                void Fold(string control, string receiver, bool prepend = false)
                {
                    if (!indices.ContainsKey(control) && indices.TryGetValue(receiver, out int i) &&
                        motion.Bones.TryGetValue(control, out var track))
                        folded.Add((i, track, prepend));
                }
                Fold("上半身2", "上半身");
                Fold("上半身3", indices.ContainsKey("上半身2") ? "上半身2" : "上半身");
                foreach (string side in new[] { "左", "右" })
                {
                    Fold(side + "肩P", side + "肩", true);
                    Fold(side + "腕捩", side + "腕");
                    Fold(side + "手捩", side + "ひじ");
                    Fold(side + "親指0", side + "親指1", true);
                    Fold("両目", side + "目", true);
                }
            }
            else humanoid = new VmdHumanoid(animator, motion);
            left = Leg("左", HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
            right = Leg("右", HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
        }

        public void Sample(float seconds)
        {
            if (!animator) return;
            float frame = Mathf.Clamp(seconds, 0, motion.Duration) * VmdMotion.FramesPerSecond;
            if (pmx && tracks != null) ApplyPmx(frame);
            humanoid?.Apply(frame);
            left?.Apply(frame);
            right?.Apply(frame);
            face.Apply(frame);
        }

        public void Reset()
        {
            face.Reset();
            if (!animator) return;
            if (pmx && previous != null)
            {
                for (int i = 0; i < previous.Length; i++)
                {
                    var bone = i < pmx.Bones.Length ? pmx.Bones[i] : pmx.Pelvis;
                    if (bone) bone.SetLocalPositionAndRotation(previous[i].position, previous[i].rotation);
                }
            }
            humanoid?.Reset();
        }

        void ApplyPmx(float frame)
        {
            if (pmx.Pelvis)
                pmx.Pelvis.SetLocalPositionAndRotation(pmx.PelvisRestPosition, Quaternion.identity);
            for (int i = 0; i < tracks.Length; i++)
            {
                var bone = pmx.Bones[i];
                if (!bone) continue;
                var pose = VmdMotion.Sample(tracks[i], frame);
                Vector3 p = pmx.RestPositions[i] + pose.Offset;
                Quaternion r = pmx.RestRotations[i] * pose.Rotation;
                if (i == centerIndex)
                {
                    var g = VmdMotion.Sample(groove, frame);
                    var m = VmdMotion.Sample(mother, frame);
                    var w = VmdMotion.Sample(waist, frame);
                    p = m.Offset + m.Rotation * (p + r * (g.Offset + g.Rotation * w.Offset));
                    r = m.Rotation * r * g.Rotation * w.Rotation;
                }
                bone.SetLocalPositionAndRotation(p, r);
            }
            foreach (var channel in folded)
            {
                var bone = pmx.Bones[channel.index];
                if (!bone) continue;
                var extra = VmdMotion.Sample(channel.track, frame).Rotation;
                bone.localRotation = channel.prepend ? extra * bone.localRotation : bone.localRotation * extra;
            }
        }

        Transform Native(string name)
            => pmx && indices.TryGetValue(name, out int i) ? pmx.Bones[i] : null;

        VmdLeg Leg(string side, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones foot, HumanBodyBones toes)
        {
            Transform Get(HumanBodyBones id, string name) =>
                pmx ? Native(side + name) : humanoid.Bone(id);
            var thigh = Get(upper, "足");
            var knee = Get(lower, "ひざ") ?? Native(side + "膝");
            var ankle = Get(foot, "足首");
            if (!thigh || !knee || !ankle || !knee.IsChildOf(thigh) || !ankle.IsChildOf(knee)) return null;
            var toe = Get(toes, "つま先");
            var footIk = Native(side + "足IK");
            var toeIk = Native(side + "つま先IK");
            Vector3 Rest(string name, Transform bone) => pmx
                ? pmx.BindPositions[indices[side + name]] : humanoid.BindPosition(bone);
            var ankleBind = Rest("足首", ankle);
            var toeBind = toe ? Rest("つま先", toe) : ankleBind;
            return new VmdLeg(animator.transform, motion, side, thigh, knee, ankle, toe,
                footIk, toeIk, ankleBind, toeBind, pmx ? Quaternion.identity : humanoid.Bind(ankle).rotation,
                pmx ? 1f : humanoid.Scale, pmx && mother != null, pmx && !Native(side + "足IK親"));
        }
    }

    // Analytic two-link leg IK. Use the actual target leg lengths so different
    // proportions work without scaling the animated hierarchy or stretching bones.
    sealed class VmdLeg
    {
        readonly Transform root, thigh, knee, ankle, toe, target, toeTarget;
        readonly VmdMotion motion;
        readonly string footName, toeName;
        readonly Vector3 ankleRest, toeRest;
        readonly Quaternion ankleBasis;
        readonly float scale;
        readonly BoneTrack mother, parent, foot, end, center, ankleFk;
        readonly bool missingMother, missingParent;

        internal VmdLeg(Transform root, VmdMotion motion, string side, Transform thigh, Transform knee, Transform ankle,
            Transform toe, Transform target, Transform toeTarget, Vector3 ankleRest, Vector3 toeRest,
            Quaternion ankleBasis, float scale, bool missingMother, bool missingParent)
        {
            this.root = root; this.motion = motion;
            this.thigh = thigh; this.knee = knee; this.ankle = ankle; this.toe = toe;
            this.target = target; this.toeTarget = toeTarget; this.scale = scale;
            this.ankleRest = ankleRest; this.toeRest = toeRest; this.ankleBasis = ankleBasis;
            this.missingMother = missingMother; this.missingParent = missingParent;
            footName = side + "足IK"; toeName = side + "つま先IK";
            motion.Bones.TryGetValue("全ての親", out mother);
            motion.Bones.TryGetValue("センター", out center);
            motion.Bones.TryGetValue(footName + "親", out parent);
            motion.Bones.TryGetValue(footName, out foot);
            motion.Bones.TryGetValue(toeName, out end);
            motion.Bones.TryGetValue(side + "足首", out ankleFk);
        }

        internal void Apply(float frame)
        {
            if (!ankle || !knee || !thigh || (foot == null && parent == null && end == null)) return;
            bool applyFoot = motion.IkEnabled(footName, frame);
            bool applyToe = toe && motion.IkEnabled(toeName, frame) && (end != null || (applyFoot && toeTarget));
            if (!applyFoot && !applyToe) return;

            var world = VmdMotion.Sample(mother, frame);
            var pivot = VmdMotion.Sample(parent, frame);
            var goal = VmdMotion.Sample(foot, frame);
            Vector3 basePoint = new Vector3(ankleRest.x, 0, ankleRest.z);
            Vector3 point = basePoint + pivot.Offset * scale +
                pivot.Rotation * (ankleRest - basePoint + goal.Offset * scale);
            Quaternion orientation = world.Rotation * pivot.Rotation * goal.Rotation;
            point = world.Offset * scale + world.Rotation * point;
            bool direct = target && !missingMother && !(missingParent && parent != null);
            Vector3 worldGoal = direct ? target.position : root.TransformPoint(point);
            Quaternion worldOrientation = direct ? target.rotation : root.rotation * orientation;
            if (applyFoot)
            {
                Vector3 forward = root.rotation * world.Rotation *
                    VmdMotion.Sample(center, frame).Rotation * Vector3.forward;
                Solve(worldGoal, forward);
                ankle.rotation = worldOrientation * VmdMotion.Sample(ankleFk, frame).Rotation * ankleBasis;
            }
            if (applyToe)
            {
                Vector3 toeGoal = direct && toeTarget ? toeTarget.position :
                    root.TransformPoint(point + orientation * (toeRest - ankleRest + VmdMotion.Sample(end, frame).Offset * scale));
                Align(ankle, toe.position, toeGoal);
            }
        }

        void Solve(Vector3 goal, Vector3 forward)
        {
            Vector3 origin = thigh.position;
            Vector3 axis = goal - origin;
            float distance = axis.magnitude;
            float upper = (knee.position - origin).magnitude;
            float lower = (ankle.position - knee.position).magnitude;
            if (distance < 1e-6f || upper < 1e-6f || lower < 1e-6f) return;
            axis /= distance;
            distance = Mathf.Clamp(distance, Mathf.Max(0.000001f, Mathf.Abs(upper - lower)), upper + lower);
            float along = (upper * upper + distance * distance - lower * lower) / (2 * distance);
            float height = Mathf.Sqrt(Mathf.Max(0, upper * upper - along * along));
            Vector3 pole = Vector3.ProjectOnPlane(forward, axis);
            if (pole.sqrMagnitude < 0.0001f) pole = Vector3.ProjectOnPlane(root.up, axis);
            var kneeGoal = origin + axis * along + pole.normalized * height;
            Align(thigh, knee.position, kneeGoal);
            Align(knee, ankle.position, origin + axis * distance);
        }

        static void Align(Transform joint, Vector3 current, Vector3 target)
        {
            var a = current - joint.position;
            var b = target - joint.position;
            if (a.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f)
                joint.rotation = Quaternion.FromToRotation(a, b) * joint.rotation;
        }
    }
}
