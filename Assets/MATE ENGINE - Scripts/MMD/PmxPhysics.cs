using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MateEngine.Mmd
{
    // PMX bodies live in model coordinates in a private physics world. Moving
    // or scaling a desktop window must not launch its hair across the screen.
    [DefaultExecutionOrder(25000)]
    public sealed class PmxPhysics : MonoBehaviour
    {
        const float Step = 1f / 120f;
        const int LayerBase = 12;
        Scene world;
        PhysicsScene simulation;
        Part[] bodies;
        readonly List<Part> driven = new List<Part>();
        readonly List<Part> anchors = new List<Part>();
        readonly List<Part> contacts = new List<Part>();
        readonly List<Part> skirt = new List<Part>();
        Transform leftThigh, rightThigh, head;
        Quaternion lastHead;
        Vector3 leftHip, rightHip;
        float thighLength;
        bool dirty = true;
        float remainder;

        sealed class Part
        {
            public Rigidbody body;
            public Collider shape;
            public Transform bone;
            public int mode, order, groupBit, mask;
            public float radius;
            public Vector3 offset, targetPosition, lastPosition, position, displayPosition;
            public Vector3 bind, outward, restPosition;
            public bool followsHead, fixedLength;
            public Vector3 previousCenter;
            public Quaternion previousOrientation;
            public Quaternion rotation, targetRotation, lastRotation, orientation, displayRotation, filteredRotation;
            public List<Part> obstacles;
        }

        public static void Install(PmxRig rig, PmxData data)
        {
            if (data.Bodies.Length == 0) return;
            if (data.Bodies.Length > 2048 || data.Joints.Length > 4096)
            {
                Debug.LogWarning("[PMX] Too many rigid bodies or joints. Loading the avatar without secondary physics.");
                return;
            }
            var solver = rig.gameObject.AddComponent<PmxPhysics>();
            try { solver.Build(rig, data); }
            catch (Exception ex)
            {
                Debug.LogWarning("[PMX] Physics could not start: " + ex.Message);
                solver.enabled = false;
                Destroy(solver);
            }
        }

        void Build(PmxRig rig, PmxData data)
        {
            world = SceneManager.CreateScene("PMX physics " + GetInstanceID(), new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            simulation = world.GetPhysicsScene();
            var container = new GameObject("MMD colliders");
            SceneManager.MoveGameObjectToScene(container, world);
            var order = new int[rig.Order.Length];
            for (int i = 0; i < order.Length; ++i) order[rig.Order[i]] = i;
            var animator = rig.GetComponent<Animator>();
            if (animator && animator.isHuman) head = animator.GetBoneTransform(HumanBodyBones.Head);
            var assets = GetComponent<MmdAssets>();
            bodies = new Part[data.Bodies.Length];
            for (int i = 0; i < bodies.Length; ++i)
            {
                var def = data.Bodies[i];
                var go = new GameObject(def.Name);
                go.transform.SetParent(container.transform, false);
                go.transform.SetPositionAndRotation(def.Position, def.Rotation);
                go.layer = LayerBase + def.Group;
                var collider = Shape(go, def);
                // In the file a set bit enables a collision. Unity expects the complement.
                // Contacts with animation-driven bodies use the compliant pass below.
                bool fixedBody = def.Mode == 0 || def.Mass <= 0f;
                int mask = fixedBody ? 0 : def.Mask;
                collider.excludeLayers = (~mask & 0xFFFF) << LayerBase;
                collider.contactOffset = .0015f;
                collider.sharedMaterial = assets.Own(new PhysicsMaterial {
                    dynamicFriction = Mathf.Clamp(def.Friction, 0, .22f), staticFriction = Mathf.Clamp(def.Friction, 0, .22f),
                    bounciness = Mathf.Clamp(def.Restitution, 0f, .12f)
                });
                var rb = go.AddComponent<Rigidbody>();
                rb.isKinematic = fixedBody;
                rb.mass = Mathf.Clamp(def.Mass, .005f, 100f);
                rb.linearDamping = 3f + Damping(def.LinearDamping);
                rb.angularDamping = 7f + Damping(def.AngularDamping);
                if (!rb.isKinematic)
                {
                    // Thin capsules can spin much faster about the long axis than a joint can correct.
                    Vector3 inertia = rb.inertiaTensor;
                    float minimum = Mathf.Max(inertia.x, inertia.y, inertia.z, .0016f * rb.mass) * .5f;
                    rb.inertiaTensor = Vector3.Max(inertia, Vector3.one * minimum);
                }
                rb.maxAngularVelocity = 14f;
                rb.maxLinearVelocity = 12f;
                rb.maxDepenetrationVelocity = Mathf.Clamp(def.Size.x * 6f, .08f, .6f);
                rb.solverIterations = 12;
                rb.solverVelocityIterations = 4;
                var p = bodies[i] = new Part { body = rb, shape = collider, mode = def.Mode, targetPosition = def.Position,
                    groupBit = 1 << def.Group, mask = def.Mask, radius = collider.bounds.extents.magnitude,
                    targetRotation = def.Rotation, offset = def.Position, rotation = def.Rotation };
                if (fixedBody) anchors.Add(p);
                if (def.Bone < 0) continue;
                p.bone = rig.Bones[def.Bone];
                p.order = order[def.Bone];
                p.restPosition = rig.RestPositions[def.Bone];
                p.followsHead = head && p.bone != head && p.bone.IsChildOf(head);
                p.offset -= rig.BindPositions[def.Bone];
                if (!rb.isKinematic) driven.Add(p);
            }
            driven.Sort((a,b) => a.order.CompareTo(b.order));
            PrepareSkirt(rig);
            foreach (var p in bodies)
            {
                if (p.body.isKinematic || p.mask == 0) continue;
                foreach (var a in anchors)
                {
                    if ((p.mask & a.groupBit) == 0 || (a.mask & p.groupBit) == 0) continue;
                    (p.obstacles ??= new List<Part>()).Add(a);
                }
                if (p.obstacles != null) contacts.Add(p);
            }
            foreach (var joint in data.Joints) Connect(joint);
        }

        static float Damping(float d) => -Mathf.Log(Mathf.Max(.0001f, 1f - Mathf.Clamp01(d)));

        static bool SkirtBone(Transform t)
        {
            string key = VmdMotion.Name(t.name);
            return key.Contains("スカート") || key.Contains("裙") ||
                key.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void PrepareSkirt(PmxRig rig)
        {
            var animator = rig.GetComponent<Animator>();
            if (!animator || !animator.isHuman) return;
            leftThigh = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            rightThigh = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            var knee = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            if (!leftThigh || !rightThigh || !knee) return;
            leftHip = transform.InverseTransformPoint(leftThigh.position);
            rightHip = transform.InverseTransformPoint(rightThigh.position);
            thighLength = (transform.InverseTransformPoint(knee.position) - leftHip).magnitude;
            if (thighLength < .001f) return;
            Vector3 centre = (leftHip + rightHip) * .5f;
            foreach (var p in driven)
            {
                if (!SkirtBone(p.bone) || !p.bone.parent || SkirtBone(p.bone.parent) ||
                    p.bone.IsChildOf(leftThigh) || p.bone.IsChildOf(rightThigh)) continue;
                p.bind = transform.InverseTransformPoint(p.bone.position);
                var radial = p.bind - centre;
                if (Mathf.Abs(radial.y) > thighLength * .65f) continue;
                p.outward = new Vector3(radial.x * .7f, 0f, radial.z).normalized;
                skirt.Add(p);
            }
        }

        // A fast knee can cross a thin panel between two physics steps. Use the
        // continuous swing of each thigh as a minimum opening angle for the panels
        // in its path. Keep the free motion of the hem and the opposite side.
        void Lift(Part panel, Transform leg, Vector3 hip)
        {
            Transform parent = panel.bone.parent;
            var down = parent.InverseTransformDirection(leg.rotation * Vector3.down);
            var forward = new Vector3(down.x, 0f, down.z);
            if (forward.sqrMagnitude < .00001f) return;
            forward.Normalize();
            float alignment = Vector3.Dot(forward, panel.outward);
            if (alignment <= -.25f) return;
            var axis = Vector3.Cross(Vector3.down, forward);
            float side = Mathf.Abs(Vector3.Dot(panel.bind - hip, axis)) / thighLength;
            float width = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(.27f, .66f, side));
            float facing = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-.23f, .46f, alignment));
            float height = Mathf.Max(0, panel.bind.y - hip.y) / thighLength;
            float free = height * 80f;
            float swingAngle = Mathf.Min(105f, Vector3.Angle(Vector3.down, down));
            float angle = swingAngle - free;
            if (angle <= 0f) return;
            float target = (angle + Mathf.Min(4f, angle * .18f)) * width * facing;
            if (target <= 0) return;
            var current = panel.bone.localRotation * Vector3.down;
            float swing = Mathf.Atan2(Vector3.Dot(current, forward), -current.y) * Mathf.Rad2Deg;
            float weight = Mathf.SmoothStep(0f, 1f, target / 10f);
            if (swing < target)
                panel.bone.localRotation = Quaternion.AngleAxis((target - swing) * weight, axis) * panel.bone.localRotation;
            // Low waistbands have almost no clearance when the thigh approaches
            // horizontal. Move the pivot just outside the thigh's tangent plane.
            Vector3 normal = Quaternion.AngleAxis(swingAngle, axis) * forward;
            float gap = Vector3.Dot(panel.bind - hip, normal);
            float extra = Mathf.Clamp(.275f * thighLength - gap, 0, .26f * thighLength);
            if (panel.mode == 1) panel.bone.localPosition += normal * (extra * weight * width * facing);
        }

        static Collider Shape(GameObject go, PmxBody def)
        {
            Vector3 size = Vector3.Max(Vector3.one * .0005f, Vector3.Min(def.Size, Vector3.one * 10));
            if (def.Shape == 1)
            {
                var box = go.AddComponent<BoxCollider>();
                box.size = 2f * size;
                return box;
            }
            if (def.Shape == 2)
            {
                var cap = go.AddComponent<CapsuleCollider>();
                cap.radius = size.x;
                cap.height = size.y + 2f * size.x;
                return cap;
            }
            var sphere = go.AddComponent<SphereCollider>();
            sphere.radius = size.x;
            return sphere;
        }

        static ConfigurableJointMotion Limited(float limit) =>
            limit < .00001f ? ConfigurableJointMotion.Locked : ConfigurableJointMotion.Limited;

        static JointDrive Drive(float spring, float mass)
        {
            float k = Mathf.Clamp(spring, 0, 10000);
            return new JointDrive { positionSpring = k, positionDamper = .4f * Mathf.Sqrt(k * mass), maximumForce = k > 0 ? 1000 : 0 };
        }

        void Connect(PmxJoint def)
        {
            if (def.A < 0 || def.B < 0 || def.A == def.B) return;
            var a = bodies[def.A].body;
            var b = bodies[def.B].body;
            if (a.isKinematic && b.isKinematic) return;
            if (def.LinearMax.sqrMagnitude + def.LinearMin.sqrMagnitude < 1e-10f)
            {
                var x = bodies[def.A];
                var y = bodies[def.B];
                if (x.bone && y.bone)
                {
                    if (y.bone.parent == x.bone) y.fixedLength = true;
                    if (x.bone.parent == y.bone) x.fixedLength = true;
                }
            }
            // Put the joint on the dynamic body and express both anchors in bind space.
            bool reverse = b.isKinematic;
            if (reverse) (a,b) = (b,a);
            var j = b.gameObject.AddComponent<ConfigurableJoint>();
            j.autoConfigureConnectedAnchor = false;
            j.connectedBody = a;
            j.anchor = b.transform.InverseTransformPoint(def.Position);
            j.connectedAnchor = a.transform.InverseTransformPoint(def.Position);
            var frame = Quaternion.Inverse(b.rotation) * def.Rotation;
            j.axis = frame * Vector3.right;
            j.secondaryAxis = frame * Vector3.up;
            j.enablePreprocessing = true;
            j.enableCollision = false;
            // Projection can tear closed rings of skirt joints apart when anchors disagree.
            j.projectionMode = JointProjectionMode.None;
            // PhysX uses one radius for all limited linear axes and symmetric swing.
            var range = Vector3.Max(Vector3.Max(def.LinearMax, -def.LinearMin), Vector3.zero);
            j.xMotion = Limited(range.x);
            j.yMotion = Limited(range.y);
            j.zMotion = Limited(range.z);
            j.linearLimit = new SoftJointLimit { limit = Mathf.Min(10, Mathf.Max(range.x, Mathf.Max(range.y, range.z))) };
            j.xDrive = Drive(def.LinearSpring.x, b.mass);
            j.yDrive = Drive(def.LinearSpring.y, b.mass);
            j.zDrive = Drive(def.LinearSpring.z, b.mass);
            Vector3 lo = def.AngularMin * Mathf.Rad2Deg, hi = def.AngularMax * Mathf.Rad2Deg;
            if (reverse) (lo,hi) = (-hi,-lo);
            var swing = Vector3.Max(-lo, hi);
            j.angularXMotion = Limited(swing.x);
            j.angularYMotion = Limited(swing.y);
            j.angularZMotion = Limited(swing.z);
            j.lowAngularXLimit = new SoftJointLimit { limit = Mathf.Clamp(lo.x,-177,0) };
            j.highAngularXLimit = new SoftJointLimit { limit = Mathf.Clamp(hi.x,0,177) };
            j.angularYLimit = new SoftJointLimit { limit = Mathf.Clamp(swing.y,.1f,177) };
            j.angularZLimit = new SoftJointLimit { limit = Mathf.Clamp(swing.z,.1f,177) };
            j.angularXDrive = AngularDrive(def.AngularSpring.x);
            j.angularYZDrive = AngularDrive(Mathf.Max(def.AngularSpring.y,def.AngularSpring.z));
        }

        static JointDrive AngularDrive(float strength)
        {
            float k = Mathf.Clamp(strength * 16f, 0f, 2400f);
            return new JointDrive { positionSpring = k, positionDamper = 1.4f * Mathf.Sqrt(k),
                maximumForce = k > 0 ? 1000 : 0, useAcceleration = true };
        }

        // A kinematic leg has infinite effective mass in PhysX. For small attached
        // bodies resolve overlaps with bounded normal velocity, keeping the joints
        // in charge of tangential motion. Use the actual PMX boxes, spheres and capsules.
        void ResolveContacts()
        {
            foreach (var p in contacts)
            {
                Vector3 pos = p.body.position;
                Quaternion rotation = p.body.rotation;
                Vector3 correction = Vector3.zero;
                foreach (var a in p.obstacles)
                {
                    float range = a.radius + p.radius;
                    if ((pos - a.position).sqrMagnitude > range * range) continue;
                    if (!Physics.ComputePenetration(p.shape, pos, rotation, a.shape, a.position, a.orientation,
                            out var normal, out float depth)) continue;
                    float speed = Vector3.Dot(p.body.linearVelocity + correction, normal);
                    float push = Mathf.Min(depth * 24f, .8f) - speed;
                    if (push > 0) correction += normal * (.35f * push);
                }
                if (correction.sqrMagnitude > 1e-8f)
                    p.body.AddForce(Vector3.ClampMagnitude(correction, .55f), ForceMode.VelocityChange);
            }
        }

        public void ResetPose() => dirty = true;

        void OnEnable() => ResetPose();

        static bool Valid(Vector3 v) => v.sqrMagnitude < 1e8f;

        static bool Valid(Quaternion q) => Mathf.Abs(Quaternion.Dot(q, q) - 1f) < .01f;

        void LateUpdate()
        {
            if (bodies == null || !simulation.IsValid()) return;
            Vector3 scale = transform.lossyScale;
            if (!Valid(scale) || Mathf.Abs(scale.x) < .00001f || Mathf.Abs(scale.y) < .00001f || Mathf.Abs(scale.z) < .00001f)
            {
                dirty = true;
                return;
            }
            Quaternion inv = Quaternion.Inverse(transform.rotation);
            Quaternion headFrame = head ? inv * head.rotation : Quaternion.identity;
            if (!Valid(headFrame)) { dirty = true; return; }
            if (Mathf.Abs(Quaternion.Dot(lastHead, headFrame)) < .57f) dirty = true;
            float dt = Time.unscaledDeltaTime;
            if (dt > .18f) dirty = true;
            foreach (var p in anchors)
            {
                if (!p.bone) continue;
                Quaternion r = inv * p.bone.rotation;
                p.targetPosition = transform.InverseTransformPoint(p.bone.position) + r * p.offset;
                p.targetRotation = r * p.rotation;
                if (!Valid(p.targetPosition) || !Valid(p.targetRotation)) { dirty = true; return; }
                if ((p.body.position - p.targetPosition).sqrMagnitude > .25f) dirty = true;
            }
            if (dirty)
            {
                var rebase = headFrame * Quaternion.Inverse(Valid(lastHead) ? lastHead : headFrame);
                foreach (var p in driven)
                {
                    if (!p.bone) continue;
                    if (p.mode == 1 || p.followsHead) p.bone.localPosition = p.restPosition;
                    if (p.followsHead)
                        p.bone.rotation = transform.rotation * (Valid(p.displayRotation) ? rebase * p.displayRotation : headFrame);
                }
                foreach (var p in bodies)
                {
                    if (p.bone)
                    {
                        var r = inv * p.bone.rotation;
                        p.targetPosition = transform.InverseTransformPoint(p.bone.position) + r * p.offset;
                        p.targetRotation = r * p.rotation;
                    }
                    if (!Valid(p.targetPosition) || !Valid(p.targetRotation)) return;
                    p.previousCenter = p.body.position = p.targetPosition;
                    p.previousOrientation = p.body.rotation = p.targetRotation;
                    p.lastPosition = p.targetPosition;
                    p.lastRotation = p.targetRotation;
                    if (p.bone)
                    {
                        p.filteredRotation = p.displayRotation = p.followsHead
                            ? inv * p.bone.rotation : p.bone.localRotation;
                        p.displayPosition = p.bone.localPosition;
                    }
                    if (p.body.isKinematic) continue;
                    p.body.linearVelocity = Vector3.zero;
                    p.body.angularVelocity = Vector3.zero;
                }
                dirty = false;
                remainder = 0f;
                // Continue through display and skirt correction when seeking or pausing.
                dt = 0f;
            }
            lastHead = headFrame;
            dt = Mathf.Clamp(dt, 0f, Step * 10);
            remainder += dt;
            int steps = dt > 0f ? (int)(remainder / Step) : 0;
            remainder -= steps * Step;
            for (int n = steps; n > 0; --n)
            {
                float t = 1f - (remainder + (n - 1) * Step) / dt;
                foreach (var p in anchors)
                {
                    p.position = Vector3.Lerp(p.lastPosition, p.targetPosition, t);
                    p.orientation = Quaternion.Slerp(p.lastRotation, p.targetRotation, t);
                    p.body.MovePosition(p.position);
                    p.body.MoveRotation(p.orientation);
                }
                ResolveContacts();
                if (n == 1)
                {
                    foreach (var p in driven)
                    {
                        p.previousOrientation = p.body.rotation;
                        if (p.mode == 1 && !p.followsHead && !p.fixedLength) p.previousCenter = p.body.position;
                    }
                }
                simulation.Simulate(Step);
            }
            foreach (var p in anchors)
            {
                p.lastPosition = p.targetPosition;
                p.lastRotation = p.targetRotation;
            }
            Quaternion headInv = Quaternion.Inverse(headFrame);
            float phase = Mathf.Clamp01(remainder / Step);
            float response = 1f - Mathf.Exp(-78f * dt);
            foreach (var p in driven)
            {
                if (!p.bone) continue;
                var r = Quaternion.Slerp(p.previousOrientation, p.body.rotation, phase) * Quaternion.Inverse(p.rotation);
                if (!Valid(r) || !Valid(p.body.position))
                {
                    dirty = true;
                    continue;
                }
                if (p.followsHead)
                {
                    var relative = headInv * r;
                    float weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.12f, .76f, Mathf.Abs(relative.w)));
                    var target = Quaternion.Slerp(headFrame, r, weight);
                    p.filteredRotation = Quaternion.Slerp(p.filteredRotation, target, response);
                    var next = Quaternion.Slerp(p.displayRotation, p.filteredRotation, response);
                    p.displayRotation = Quaternion.RotateTowards(p.displayRotation, next, 410f * dt);
                    p.bone.SetLocalPositionAndRotation(p.restPosition,
                        Quaternion.Inverse(p.bone.parent.rotation) * (transform.rotation * p.displayRotation));
                    continue;
                }
                if (p.mode == 1 && p.fixedLength) p.bone.localPosition = p.restPosition;
                else if (p.mode == 1)
                {
                    var center = Vector3.Lerp(p.previousCenter, p.body.position, phase);
                    var local = p.bone.parent.InverseTransformPoint(transform.TransformPoint(center - r * p.offset));
                    var delta = local - p.restPosition;
                    float limit = Mathf.Clamp(.25f * p.restPosition.magnitude, .008f, .06f);
                    p.bone.localPosition = p.restPosition + Vector3.ClampMagnitude(delta, limit);
                }
                p.bone.rotation = transform.rotation * r;
            }
            // Filter in parent space, so the character's own animation stays
            // responsive. The filter also bridges frames above the simulation rate.
            float blend = 1f - Mathf.Exp(-55f * dt);
            foreach (var p in driven)
            {
                if (!p.bone || p.followsHead) continue;
                p.filteredRotation = Quaternion.Slerp(p.filteredRotation, p.bone.localRotation, blend);
                var target = Quaternion.Slerp(p.displayRotation, p.filteredRotation, blend);
                p.displayRotation = Quaternion.RotateTowards(p.displayRotation, target, 460f * dt);
                p.bone.localRotation = p.displayRotation;
                if (p.mode != 1) continue;
                p.displayPosition = Vector3.Lerp(p.displayPosition, p.bone.localPosition, blend);
                p.bone.localPosition = p.displayPosition;
            }
            foreach (var panel in skirt)
            {
                Lift(panel, leftThigh, leftHip);
                Lift(panel, rightThigh, rightHip);
            }
        }

        void OnDestroy()
        {
            if (world.IsValid() && world.isLoaded && gameObject.scene.isLoaded)
                SceneManager.UnloadSceneAsync(world);
        }
    }
}
