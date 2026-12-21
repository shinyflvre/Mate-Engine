using UnityEngine;

namespace MateEngine.Mmd
{
    // PMX texture references use -1 for no texture. For shared toon maps
    // Toon is the zero-based built-in gradient number, not a texture index.
    public sealed class PmxMaterial
    {
        public string Name, EnglishName, Memo;
        public Color Diffuse, Specular, Ambient, EdgeColor;
        public float Shininess, EdgeSize;
        public int Flags, Texture, Sphere, SphereMode, Toon, IndexCount;
        public bool SharedToon;
        internal Color Shadow;
    }

    // Metres, Unity coordinates, rotations in Unity quaternions.
    public sealed class PmxBody
    {
        public string Name;
        public int Bone, Group, Mask, Shape, Mode;
        public Vector3 Size, Position;
        public Quaternion Rotation;
        public float Mass, LinearDamping, AngularDamping, Restitution, Friction;
    }

    public sealed class PmxJoint
    {
        public string Name;
        public int Type, A, B;
        public Vector3 Position, LinearMin, LinearMax, AngularMin, AngularMax;
        public Quaternion Rotation;
        public Vector3 LinearSpring, AngularSpring;
    }
}
