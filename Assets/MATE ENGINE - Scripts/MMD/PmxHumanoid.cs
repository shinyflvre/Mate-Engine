using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using H = UnityEngine.HumanBodyBones;

namespace MateEngine.Mmd
{
    // PMX stores a spatial bind pose, not Unity human-muscle axes. Derive a
    // separate T-pose for AvatarBuilder without modifying the mesh bind pose.
    internal sealed class PmxHumanoid
    {
        readonly Dictionary<string, Transform> aliases = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<H, Transform> mapped = new Dictionary<H, Transform>();
        readonly HashSet<Transform> assigned = new HashSet<Transform>();
        readonly PmxRig rig;

        static string Key(string name) => (name ?? "").Normalize(NormalizationForm.FormKC)
            .Replace(" ", "").Replace("_", "").Replace(".", "").Replace("-", "");

        public PmxHumanoid(PmxRig rig, PmxBone[] definitions)
        {
            this.rig = rig;
            // Keep the author's primary names ahead of translated aliases.
            for (int i = 0; i < definitions.Length; i++) Alias(definitions[i].Name, rig.Bones[i]);
            for (int i = 0; i < definitions.Length; i++) Alias(definitions[i].EnglishName, rig.Bones[i]);
        }

        void Alias(string s, Transform t)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            string k = Key(s);
            if (!aliases.ContainsKey(k)) aliases.Add(k, t);
        }

        Transform Map(H bone, bool required, Transform ancestor, params string[] names)
        {
            foreach (string name in names)
            {
                if (!aliases.TryGetValue(Key(name), out var t) || assigned.Contains(t)) continue;
                if (ancestor && !t.IsChildOf(ancestor)) continue;
                mapped.Add(bone, t);
                assigned.Add(t);
                return t;
            }
            if (required) throw new InvalidDataException($"Cannot build a Humanoid avatar. PMX bone '{names[0]}' ({bone}) is missing or not in the expected chain.");
            return null;
        }

        void Side(bool left, Transform chest, Transform head)
        {
            string jp = left ? "左" : "右";
            string side = left ? "Left" : "Right";
            string letter = left ? "L" : "R";
            Transform Link(H human, bool required, Transform parent, string part, string english, params string[] other)
            {
                var names = new List<string> { jp + part, human.ToString(), side + english, english + letter, letter + english };
                names.AddRange(other);
                return Map(human, required, parent, names.ToArray());
            }
            Transform leg = Link(left ? H.LeftUpperLeg : H.RightUpperLeg, true, null, "足", "leg", jp + "脚", side + "thigh", "thigh" + letter, jp + "足D");
            Transform knee = Link(left ? H.LeftLowerLeg : H.RightLowerLeg, true, leg, "ひざ", "knee", jp + "膝", jp + "ひざD", "calf" + letter);
            Transform foot = Link(left ? H.LeftFoot : H.RightFoot, true, knee, "足首", "ankle", jp + "足首D", "foot" + letter);
            Link(left ? H.LeftToes : H.RightToes, false, foot, "つま先", "toe", jp + "足先EX", jp + "爪先");
            Link(left ? H.LeftEye : H.RightEye, false, head, "目", "eye");
            Transform shoulder = Link(left ? H.LeftShoulder : H.RightShoulder, false, chest, "肩", "shoulder");
            Transform arm = Link(left ? H.LeftUpperArm : H.RightUpperArm, true, chest, "腕", "arm", jp + "上腕", "upperarm" + letter);
            if (shoulder && !arm.IsChildOf(shoulder)) mapped.Remove(left ? H.LeftShoulder : H.RightShoulder);
            Transform elbow = Link(left ? H.LeftLowerArm : H.RightLowerArm, true, arm, "ひじ", "elbow", jp + "肘", "forearm" + letter, jp + "前腕");
            Transform hand = Link(left ? H.LeftHand : H.RightHand, true, elbow, "手首", "wrist", jp + "手", "hand" + letter);

            string[] fingers = { "親指", "人指", "中指", "薬指", "小指" };
            string[] digits = { "thumb", "fore", "middle", "third", "little" };
            for (int f = 0; f < fingers.Length; ++f)
            {
                int offset = (int)(left ? H.LeftThumbProximal : H.RightThumbProximal) + f * 3;
                Transform previous = hand;
                bool baseThumb = aliases.ContainsKey(jp + "親指0") || aliases.ContainsKey("thumb0" + letter);
                for (int j = 0; j < 3; j++)
                {
                    int number = f == 0 && baseThumb ? j : j + 1;
                    string segment = fingers[f] + number;
                    var t = Link((H)(offset + j), false, previous, segment, digits[f] + number,
                        jp + (f == 1 ? "人差指" + number : segment),
                        jp + (f == 1 ? "人差し指" + number : segment),
                        jp + (j == 2 ? fingers[f] + "先" : segment));
                    if (!t) break;
                    previous = t;
                }
            }
        }

        void AddPelvis(Transform spine)
        {
            // MMD's upper and lower bodies are siblings. Preserve this independent
            // motion for VMD and insert a common joint for Mecanim's hips.
            Transform left = mapped[H.LeftUpperLeg], right = mapped[H.RightUpperLeg];
            Transform common = spine.parent;
            while (common && (!left.IsChildOf(common) || !right.IsChildOf(common))) common = common.parent;
            if (!common || left == common || right == common || left.IsChildOf(spine) || right.IsChildOf(spine))
                throw new InvalidDataException("PMX spine and legs do not form a supported humanoid hierarchy.");
            Transform pelvis = new GameObject("ME_PMX_Hips").transform;
            pelvis.SetParent(common, false);
            pelvis.position = (left.position + right.position) * .5f;
            foreach (var t in new[] { spine, left, right })
            {
                if (t.IsChildOf(pelvis)) continue;
                var branch = t;
                while (branch.parent != common) branch = branch.parent;
                branch.SetParent(pelvis, true);
            }
            rig.Pelvis = pelvis;
            rig.PelvisRestPosition = pelvis.localPosition;
            mapped.Add(H.Hips, pelvis);
            for (int i = 0; i < rig.Bones.Length; i++)
            {
                rig.RestPositions[i] = rig.Bones[i].localPosition;
                rig.RestRotations[i] = Quaternion.identity;
            }
        }

        void Point(H start, H end, Vector3 axis)
        {
            if (!mapped.TryGetValue(start, out var a) || !mapped.TryGetValue(end, out var b)) return;
            Vector3 direction = b.position - a.position;
            if (direction.sqrMagnitude < 0.00000001f)
                throw new InvalidDataException($"PMX has a zero-length {start} bone.");
            a.rotation = Quaternion.FromToRotation(direction, axis) * a.rotation;
        }

        public Avatar Build()
        {
            var spine = Map(H.Spine, true, null, "上半身", "upper body", "spine", "spine1", "body");
            var chest = Map(H.Chest, false, spine, "上半身2", "upper body 2", "chest", "spine2");
            var upper = chest ? Map(H.UpperChest, false, chest, "上半身3", "upper body 3", "upper chest", "spine3") : null;
            var torso = upper ? upper : chest ? chest : spine;
            var neck = Map(H.Neck, false, torso, "首", "neck");
            var head = Map(H.Head, true, neck ? neck : torso, "頭", "head");
            Side(true, torso, head);
            Side(false, torso, head);
            AddPelvis(spine);

            Point(H.LeftUpperArm, H.LeftLowerArm, Vector3.left);
            Point(H.LeftLowerArm, H.LeftHand, Vector3.left);
            Point(H.RightUpperArm, H.RightLowerArm, Vector3.right);
            Point(H.RightLowerArm, H.RightHand, Vector3.right);
            Point(H.LeftUpperLeg, H.LeftLowerLeg, Vector3.down);
            Point(H.LeftLowerLeg, H.LeftFoot, Vector3.down);
            Point(H.RightUpperLeg, H.RightLowerLeg, Vector3.down);
            Point(H.RightLowerLeg, H.RightFoot, Vector3.down);

            var humanNames = HumanTrait.BoneName;
            var human = new List<HumanBone>();
            for (int i = 0; i < (int)H.LastBone; i++)
            {
                if (!mapped.TryGetValue((H)i, out var t)) continue;
                human.Add(new HumanBone { boneName = t.name, humanName = humanNames[i],
                    limit = new HumanLimit { useDefaultValues = true } });
            }
            var skeleton = new List<SkeletonBone>();
            foreach (var t in rig.GetComponentsInChildren<Transform>(true))
                skeleton.Add(new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale });
            var description = new HumanDescription {
                human = human.ToArray(), skeleton = skeleton.ToArray(),
                upperArmTwist = .5f, lowerArmTwist = .5f, upperLegTwist = .5f, lowerLegTwist = .5f,
                armStretch = .05f, legStretch = .05f, feetSpacing = 0, hasTranslationDoF = false
            };
            Avatar avatar = AvatarBuilder.BuildHumanAvatar(rig.gameObject, description);
            foreach (var t in rig.Bones) t.localRotation = Quaternion.identity;
            if (!avatar || !avatar.isHuman || !avatar.isValid)
            {
                if (avatar) UnityEngine.Object.Destroy(avatar);
                throw new InvalidDataException("Unity could not create a Humanoid avatar from this PMX skeleton.");
            }
            return avatar;
        }
    }
}
