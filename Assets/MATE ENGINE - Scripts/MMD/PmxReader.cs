using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MateEngine.Mmd
{
    // Geometry is already in Unity model space. Nothing in this DTO owns a Unity object.
    public sealed class PmxData
    {
        public string Name, EnglishName;
        public float Version;
        public Vector3[] Vertices, Normals;
        public Vector2[] UV, Edges;
        public Vector4[] AdditionalUV;
        public BoneWeight[] Weights;
        public int[] Indices, Order;
        public string[] Textures;
        public PmxMaterial[] Materials;
        public PmxBone[] Bones;
        public PmxMorph[] Morphs;
        public PmxBody[] Bodies;
        public PmxJoint[] Joints;
    }

    public sealed class PmxBone
    {
        public string Name, EnglishName;
        public Vector3 Position;
        public int Parent, Layer, Flags, Source = -1;
        public float Influence;
    }

    public sealed class PmxMorph
    {
        public string Name, EnglishName;
        public int Type;
        public int[] Indices;
        public Vector3[] Deltas;
        public float[] Weights;
        public Quaternion[] Rotations;
        public Vector4[] UV;
        public PmxTint[] Tints;
    }

    public struct PmxTint
    {
        public bool Add;
        public Color Diffuse, Specular, Ambient, Edge, Texture, Sphere, Toon;
        public float Shininess, EdgeSize;
    }

    // Only managed reads and Unity value types here, so the file can be decoded off-thread.
    public sealed class PmxReader
    {
        const float Scale = 0.08f;
        const int MaxFile = 384 * 1024 * 1024;
        readonly BinaryReader reader;
        readonly PmxData data = new PmxData();
        Encoding encoding;
        int extra, vertex, texture, material, bone, morph, body;

        PmxReader(BinaryReader input) { reader = input; }

        public static PmxData Read(byte[] bytes)
        {
            if (bytes == null || bytes.Length > MaxFile) throw new InvalidDataException("Invalid PMX file size.");
            using var stream = new MemoryStream(bytes, false);
            using var binary = new BinaryReader(stream);
            try { return new PmxReader(binary).Parse(); }
            catch (EndOfStreamException ex) { throw new InvalidDataException($"Truncated PMX at {stream.Position}.", ex); }
        }

        InvalidDataException Invalid(string field) =>
            new InvalidDataException($"Invalid PMX {field} at byte {reader.BaseStream.Position}.");

        int U8() => reader.ReadByte();
        int Int() => reader.ReadInt32();
        float F()
        {
            float v = reader.ReadSingle();
            if (float.IsNaN(v) || float.IsInfinity(v)) throw Invalid("float");
            return v;
        }
        Vector3 V() => new Vector3(F(), F(), F());
        Vector3 Axes() => new Vector3(-F(), F(), -F());
        Vector3 Point()
        {
            Vector3 p = Axes() * Scale;
            if (p.sqrMagnitude > 1e10f) throw Invalid("model-space position");
            return p;
        }
        Color Rgb() => new Color(F(), F(), F(), 1);
        Color Rgba() => new Color(F(), F(), F(), F());

        int Width()
        {
            int w = U8();
            if (w != 1 && w != 2 && w != 4) throw Invalid("index width");
            return w;
        }
        int Id(int width) => width == 1 ? reader.ReadSByte() : width == 2 ? reader.ReadInt16() : Int();

        // Vertex references are unsigned. All other indices are signed with -1 for no reference.
        int VertexId()
        {
            int i = vertex == 1 ? U8() : vertex == 2 ? reader.ReadUInt16() : Int();
            if ((uint)i >= data.Vertices.Length) throw Invalid("vertex index");
            return i;
        }
        int Count(string name, int maximum, int minimumBytes)
        {
            int n = Int();
            if ((uint)n > maximum || (long)n * minimumBytes > reader.BaseStream.Length - reader.BaseStream.Position)
                throw Invalid(name);
            return n;
        }
        void Skip(int bytes)
        {
            var stream = reader.BaseStream;
            if (bytes < 0 || bytes > stream.Length - stream.Position) throw Invalid("record length");
            stream.Position += bytes;
        }
        string Text(int maximum = 32768)
        {
            int bytes = Count("text length", maximum, 1);
            if (bytes == 0) return string.Empty;
            return encoding.GetString(reader.ReadBytes(bytes)).TrimEnd('\0');
        }
        void SkipText() => Skip(Count("text length", MaxFile, 1));
        static string Primary(string local, string english) => string.IsNullOrWhiteSpace(local) ? english : local;

        PmxData Parse()
        {
            if (Int() != 0x20584D50) throw Invalid("signature");
            data.Version = F();
            if (Math.Abs(data.Version - 2f) > .001f && Math.Abs(data.Version - 2.1f) > .001f)
                throw Invalid("version (expected 2.0 or 2.1)");
            int header = U8();
            if (header < 8) throw Invalid("header");
            int code = U8();
            extra = U8();
            if (extra > 4 || code > 1) throw Invalid("header encoding or additional UV count");
            encoding = code == 0 ? Encoding.Unicode : Encoding.UTF8;
            vertex = Width(); texture = Width(); material = Width(); bone = Width(); morph = Width(); body = Width();
            Skip(header - 8);
            string local = Text();
            data.EnglishName = Text();
            data.Name = Primary(local, data.EnglishName);
            SkipText(); SkipText(); // Model comments.
            ReadMesh();
            ReadMaterials();
            ReadBones();
            ReadMorphs();
            SkipDisplayFrames();
            ReadPhysics();
            // The optional 2.1 soft-body section follows the joints. Only rigid bodies are simulated.
            return data;
        }

        void ReadMesh()
        {
            int n = Count("vertex count", 2000000, 37 + bone + extra * 16);
            if (n == 0) throw Invalid("empty mesh");
            data.Vertices = new Vector3[n];
            data.Normals = new Vector3[n];
            data.UV = new Vector2[n];
            if (extra != 0) data.AdditionalUV = new Vector4[n];
            data.Edges = new Vector2[n];
            data.Weights = new BoneWeight[n];
            int[] ids = new int[4];
            float[] values = new float[4];
            for (int i = 0; i < n; i++)
            {
                data.Vertices[i] = Point();
                data.Normals[i] = Axes().normalized;
                data.UV[i] = new Vector2(F(), 1 - F());
                if (extra != 0)
                {
                    data.AdditionalUV[i] = new Vector4(F(), 1 - F(), F(), F());
                    Skip(16 * (extra - 1));
                }
                data.Weights[i] = Skin(ids, values);
                data.Edges[i] = new Vector2(F(), 0f);
            }

            // 180 degrees about Y changes facing but preserves clockwise winding.
            n = Count("triangle index count", 12000000, vertex);
            if (n == 0 || n % 3 != 0) throw Invalid("triangle topology");
            data.Indices = new int[n];
            for (int i = 0; i < n; i++) data.Indices[i] = VertexId();
        }

        BoneWeight Skin(int[] ids, float[] weights)
        {
            int mode = U8();
            int n = mode switch { 0 => 1, 1 or 3 => 2, 2 or 4 => 4, _ => throw Invalid("skinning mode") };
            for (int j = 0; j < n; j++) ids[j] = Id(bone);
            if (n == 1) weights[0] = 1;
            else if (n == 2)
            {
                weights[0] = Mathf.Clamp01(F());
                weights[1] = 1 - weights[0];
                if (mode == 3) Skip(36); // SDEF C/R0/R1. Approximate SDEF and QDEF with linear skinning.
            }
            else for (int j = 0; j < n; j++) weights[j] = Mathf.Clamp01(F());

            // Unity requires decreasing weights and valid bone indices even for unused slots.
            for (int j = 0; j < n; j++)
            {
                if (ids[j] < 0) weights[j] = 0;
                for (int k = 0; k < j; k++)
                    if (ids[k] == ids[j]) { weights[k] += weights[j]; weights[j] = 0; }
            }
            for (int j = n; j < 4; j++) weights[j] = 0;
            float total = 0f;
            for (int j = 0; j < 4; j++)
            {
                if (weights[j] == 0) ids[j] = 0;
                total += weights[j];
                for (int k = j; k > 0 && weights[k] > weights[k - 1]; --k)
                {
                    (weights[k - 1], weights[k]) = (weights[k], weights[k - 1]);
                    (ids[k - 1], ids[k]) = (ids[k], ids[k - 1]);
                }
            }
            if (total <= 0f) return new BoneWeight { weight0 = 1f };
            return new BoneWeight
            {
                boneIndex0 = ids[0], boneIndex1 = ids[1], boneIndex2 = ids[2], boneIndex3 = ids[3],
                weight0 = weights[0] / total, weight1 = weights[1] / total, weight2 = weights[2] / total, weight3 = weights[3] / total
            };
        }

        void ReadMaterials()
        {
            data.Textures = new string[Count("texture count", 16384, 4)];
            for (int i = 0; i < data.Textures.Length; ++i) data.Textures[i] = Text();
            data.Materials = new PmxMaterial[Count("material count", 4096, 80)];
            int left = data.Indices.Length;
            for (int i = 0; i < data.Materials.Length; ++i)
            {
                var m = new PmxMaterial { Name = Text(), EnglishName = Text(), Diffuse = Rgba(), Specular = Rgb(),
                    Shininess = F(), Ambient = Rgb(), Flags = U8(), EdgeColor = Rgba(), EdgeSize = F(),
                    Texture = Id(texture), Sphere = Id(texture), SphereMode = U8(), SharedToon = U8() != 0 };
                m.Name = Primary(m.Name, m.EnglishName);
                m.Toon = m.SharedToon ? U8() : Id(texture);
                m.Memo = Text(4 * 1024 * 1024);
                m.IndexCount = Int();
                if (m.IndexCount < 0 || m.IndexCount > left || m.IndexCount % 3 != 0) throw Invalid("material index range");
                left -= m.IndexCount;
                data.Materials[i] = m;
            }
            if (left != 0) throw Invalid("unassigned triangles");
        }

        void ReadBones()
        {
            int n = Count("bone count", 16384, 26 + bone);
            if (n == 0) throw Invalid("empty skeleton");
            data.Bones = new PmxBone[n];
            for (int i = 0; i < n; i++)
            {
                var b = new PmxBone { Name = Text(), EnglishName = Text(), Position = Point(), Parent = Id(bone),
                    Layer = Int(), Flags = reader.ReadUInt16() };
                b.Name = Primary(b.Name, b.EnglishName);
                if (b.Parent < -1 || b.Parent >= n) throw Invalid("bone parent");
                Skip((b.Flags & 1) != 0 ? bone : 12);
                if ((b.Flags & 0x300) != 0) { b.Source = Id(bone); b.Influence = F(); }
                if ((b.Flags & 0x400) != 0) Skip(12);
                if ((b.Flags & 0x800) != 0) Skip(24);
                if ((b.Flags & 0x2000) != 0) Skip(4);
                if ((b.Flags & 0x20) != 0)
                {
                    // VMD playback solves foot and toe IK separately from Unity's humanoid rig.
                    Skip(bone + 8);
                    int links = Count("IK links", 4096, bone + 1);
                    for (int j = 0; j < links; j++) { Skip(bone); if (U8() != 0) Skip(24); }
                }
                data.Bones[i] = b;
            }
            foreach (var w in data.Weights)
                if (w.boneIndex0 >= n || w.boneIndex1 >= n || w.boneIndex2 >= n || w.boneIndex3 >= n)
                    throw Invalid("skin bone index");

            // Parents can be stored after their children. Validate before touching Transforms.
            int[] chain = new int[n], depth = new int[n];
            var order = new List<int>(n);
            for (int i = 0; i < n; ++i)
            {
                int len = 0, p = i;
                while (p >= 0 && depth[p] == 0)
                {
                    if (len >= n || len >= 240) throw Invalid("cyclic or excessively deep skeleton");
                    chain[len++] = p;
                    p = data.Bones[p].Parent;
                }
                int level = p < 0 ? 0 : depth[p];
                if (level + len > 240) throw Invalid("skeleton depth");
                while (len > 0)
                {
                    int j = chain[--len];
                    depth[j] = ++level;
                    order.Add(j);
                }
            }
            data.Order = order.ToArray();
        }

        void ReadMorphs()
        {
            data.Morphs = new PmxMorph[Count("morph count", 16384, 14)];
            int budget = 10000000;
            for (int i = 0; i < data.Morphs.Length; ++i)
            {
                var m = new PmxMorph { Name = Text(), EnglishName = Text() };
                m.Name = Primary(m.Name, m.EnglishName);
                U8(); // panel
                m.Type = U8();
                int stride = m.Type switch
                {
                    0 or 9 => morph + 4, 1 => vertex + 12, 2 => bone + 28,
                    3 or 4 or 5 or 6 or 7 => vertex + 16,
                    8 => material + 113, 10 => body + 25,
                    _ => throw Invalid("morph type")
                };
                int n = Count("morph offset count", budget, stride);
                budget -= n;
                switch (m.Type)
                {
                    case 0:
                    case 9:
                        m.Indices = new int[n];
                        m.Weights = new float[n];
                        for (int k = 0; k < n; ++k) { m.Indices[k] = Id(morph); m.Weights[k] = F(); }
                        break;
                    case 1:
                        m.Indices = new int[n];
                        m.Deltas = new Vector3[n];
                        for (int k = 0; k < n; ++k) { m.Indices[k] = VertexId(); m.Deltas[k] = Point(); }
                        break;
                    case 2:
                        if (n > data.Bones.Length * 4) throw Invalid("bone morph size");
                        m.Indices = new int[n];
                        m.Deltas = new Vector3[n];
                        m.Rotations = new Quaternion[n];
                        for (int k = 0; k < n; ++k)
                        {
                            int id = Id(bone);
                            if ((uint)id >= data.Bones.Length) throw Invalid("bone morph index");
                            m.Indices[k] = id;
                            m.Deltas[k] = Point();
                            m.Rotations[k] = new Quaternion(-F(), F(), -F(), F()).normalized;
                        }
                        break;
                    case 3: case 4:
                        m.Indices = new int[n];
                        m.UV = new Vector4[n];
                        for (int k = 0; k < n; ++k)
                        {
                            m.Indices[k] = VertexId();
                            m.UV[k] = new Vector4(F(), -F(), F(), F());
                        }
                        break;
                    case 5: case 6: case 7: Skip(n * stride); break; // Unused by the PMX shader.
                    case 8:
                        if (n > data.Materials.Length * 4) throw Invalid("material morph size");
                        m.Indices = new int[n];
                        m.Tints = new PmxTint[n];
                        for (int k = 0; k < n; ++k)
                        {
                            int id = Id(material);
                            if (id < -1 || id >= data.Materials.Length) throw Invalid("material morph index");
                            m.Indices[k] = id;
                            m.Tints[k] = new PmxTint { Add = U8() != 0, Diffuse = Rgba(), Specular = Rgb(), Shininess = F(),
                                Ambient = Rgb(), Edge = Rgba(), EdgeSize = F(), Texture = Rgba(), Sphere = Rgba(), Toon = Rgba() };
                        }
                        break;
                    case 10: Skip(n * stride); break;
                }
                data.Morphs[i] = m;
            }
        }

        void SkipDisplayFrames()
        {
            int n = Count("display frame count", 65536, 13);
            for (int i = 0; i < n; ++i)
            {
                SkipText(); SkipText(); U8();
                int entries = Count("display frame length", 1000000, 2);
                for (int j = 0; j < entries; ++j) Skip(U8() == 0 ? bone : morph);
            }
        }

        void ReadPhysics()
        {
            data.Bodies = new PmxBody[Count("rigid body count", 8192, 69 + bone)];
            for (int i = 0; i < data.Bodies.Length; ++i)
            {
                string name = Primary(Text(), Text());
                var b = new PmxBody { Name = name, Bone = Id(bone), Group = U8(), Mask = reader.ReadUInt16(), Shape = U8(),
                    Size = V() * Scale, Position = Point(), Rotation = Quaternion.Euler(Axes() * Mathf.Rad2Deg),
                    Mass = F(), LinearDamping = F(), AngularDamping = F(), Restitution = F(), Friction = F(), Mode = U8() };
                b.Size = new Vector3(Math.Abs(b.Size.x), Math.Abs(b.Size.y), Math.Abs(b.Size.z));
                if (b.Group > 15 || b.Shape > 2 || b.Mode > 2 || b.Bone < -1 || b.Bone >= data.Bones.Length)
                    throw Invalid("rigid body");
                data.Bodies[i] = b;
            }

            data.Joints = new PmxJoint[Count("joint count", 16384, 105 + body * 2)];
            for (int i = 0; i < data.Joints.Length; ++i)
            {
                var j = new PmxJoint { Name = Primary(Text(), Text()), Type = U8(), A = Id(body), B = Id(body),
                    Position = Point(), Rotation = Quaternion.Euler(Axes() * Mathf.Rad2Deg) };
                var lo = Axes() * Scale; var hi = Axes() * Scale;
                j.LinearMin = Vector3.Min(lo, hi); j.LinearMax = Vector3.Max(lo, hi);
                lo = Axes(); hi = Axes();
                j.AngularMin = Vector3.Min(lo, hi); j.AngularMax = Vector3.Max(lo, hi);
                j.LinearSpring = V(); j.AngularSpring = V();
                if (j.A < -1 || j.A >= data.Bodies.Length || j.B < -1 || j.B >= data.Bodies.Length)
                    throw Invalid("joint body index");
                data.Joints[i] = j;
            }
        }
    }
}
