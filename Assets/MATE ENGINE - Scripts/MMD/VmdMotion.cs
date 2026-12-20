using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MateEngine.Mmd
{
    // All positions and rotations leaving the reader are in the same model space as the PMX importer.
    public sealed class VmdMotion
    {
        public const int FramesPerSecond = 30;
        public float Duration { get; private set; }
        public bool HasBones => Bones.Count != 0;
        public bool HasMorphs => Morphs.Count != 0;
        internal readonly Dictionary<string, Track<Pose>> Bones = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, Track<float>> Morphs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Track<bool>> switches = new(StringComparer.OrdinalIgnoreCase);
        static readonly byte[] header = Encoding.ASCII.GetBytes("Vocaloid Motion Data 0002");
        static readonly byte[] legacyHeader = Encoding.ASCII.GetBytes("Vocaloid Motion Data file");

        // Match full-width numbers, half-width kana and variations of "ＩＫ".
        internal static string Name(string value) => (value ?? "").Trim().Normalize(NormalizationForm.FormKC);

        public void Merge(VmdMotion other)
        {
            if (other == null || ReferenceEquals(other, this)) return;
            foreach (var kv in other.Bones) Bones[kv.Key] = kv.Value;
            foreach (var kv in other.Morphs) Morphs[kv.Key] = kv.Value;
            foreach (var kv in other.switches) switches[kv.Key] = kv.Value;
            Duration = Mathf.Max(Duration, other.Duration);
        }

        static int NameWidth(byte[] data)
        {
            bool modern = true, legacy = true;
            for (int i = 0; i < header.Length; i++)
            {
                modern &= data[i] == header[i];
                legacy &= data[i] == legacyHeader[i];
            }
            if (!modern && !legacy) throw new InvalidDataException("Unknown VMD header");
            return modern ? 20 : 10;
        }

        // Do not list a camera/light file as a dance. This reads only the prefix.
        public static bool HasDance(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var input = new BinaryReader(stream);
                if (stream.Length < 44 || stream.Length > MaxBytes) return false;
                int width = NameWidth(input.ReadBytes(30));
                stream.Position = 30 + width;
                uint count = input.ReadUInt32();
                int stride = 111;
                if (count == 0) { count = input.ReadUInt32(); stride = 23; }
                return count != 0 && count <= MaxKeys && count <= (stream.Length - stream.Position) / stride;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                return false;
            }
        }

        internal readonly struct Pose
        {
            internal readonly Vector3 Offset;
            internal readonly Quaternion Rotation;
            // Each byte in a column belongs to one of X, Y, Z and rotation.
            readonly uint x1, y1, x2, y2;
            internal Pose(Vector3 offset, Quaternion rotation, uint x1 = 0, uint y1 = 0, uint x2 = 0, uint y2 = 0)
            {
                Offset = offset; Rotation = rotation;
                this.x1 = x1; this.y1 = y1; this.x2 = x2; this.y2 = y2;
            }

            internal static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);
            static float Cubic(float t, float a, float b)
            {
                float s = 1 - t;
                return t * (3 * s * (s * a + t * b) + t * t);
            }
            float Ease(int bit, float time)
            {
                const float unit = 1f / 127f;
                float ax = ((x1 >> bit) & 127) * unit, ay = ((y1 >> bit) & 127) * unit;
                float bx = ((x2 >> bit) & 127) * unit, by = ((y2 >> bit) & 127) * unit;
                if (ax == ay && bx == by) return time;
                // Solve Bx(u) = time, then sample By(u). The destination key owns the curve.
                float lo = 0, hi = 1;
                for (int i = 0; i < 13; i++)
                {
                    float mid = (lo + hi) * 0.5f;
                    if (Cubic(mid, ax, bx) < time) lo = mid; else hi = mid;
                }
                return Cubic((lo + hi) * 0.5f, ay, by);
            }

            internal Pose From(Pose previous, float t)
            {
                if (t <= 0f) return previous;
                Vector3 p = previous.Offset;
                if (p.x != Offset.x) p.x += (Offset.x - p.x) * Ease(0, t);
                if (p.y != Offset.y) p.y += (Offset.y - p.y) * Ease(8, t);
                if (p.z != Offset.z) p.z += (Offset.z - p.z) * Ease(16, t);
                return new Pose(p, Quaternion.SlerpUnclamped(previous.Rotation, Rotation, Ease(24, t)));
            }
        }

        internal sealed class Track<T>
        {
            readonly List<(int frame, T value)> keys = new();
            internal void Add(int frame, T value) => keys.Add((frame, value));
            internal void Sort() => keys.Sort((a, b) => a.frame.CompareTo(b.frame));

            // Random access keeps seeking independent of previous frames.
            internal T Segment(float frame, out T next, out float fraction)
            {
                int lo = 0, hi = keys.Count;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (keys[mid].frame <= frame) lo = mid + 1; else hi = mid;
                }
                var key = keys[Math.Max(0, lo - 1)];
                fraction = 0;
                next = key.value;
                if (lo > 0 && lo < keys.Count)
                {
                    next = keys[lo].value;
                    fraction = (frame - key.frame) / (keys[lo].frame - key.frame);
                }
                return key.value;
            }
            internal int FirstFrame => keys[0].frame;
        }

        internal static Pose Sample(Track<Pose> track, float frame)
        {
            if (track == null) return Pose.Identity;
            var first = track.Segment(frame, out var next, out float t);
            return next.From(first, t);
        }

        internal static float Sample(Track<float> track, float frame)
        {
            var first = track.Segment(frame, out var next, out float t);
            return Mathf.LerpUnclamped(first, next, t);
        }

        internal bool IkEnabled(string bone, float frame)
        {
            return !switches.TryGetValue(bone, out var track) || frame < track.FirstFrame ||
                   track.Segment(frame, out _, out _);
        }

        public const int MaxBytes = 192 * 1024 * 1024;
        const int MaxKeys = 2000000;
        public static VmdMotion Read(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 44 || bytes.Length > MaxBytes)
                throw new InvalidDataException("Invalid VMD file size");
            return new Reader(bytes).Read();
        }

        // Only managed data is created here so the caller can parse large motions off the main thread.
        sealed class Reader
        {
            readonly byte[] data;
            readonly VmdMotion result = new();
            readonly Dictionary<(ulong, ulong, uint), string> names = new();
            int pos, lastFrame, budget = MaxKeys;
            internal Reader(byte[] bytes) { data = bytes; }
            int Count(int stride, int max)
            {
                if (data.Length - pos < 4) throw new InvalidDataException("Truncated VMD count");
                int n = (int)UInt();
                if (n < 0 || n > max || n > (data.Length - pos) / stride)
                    throw new InvalidDataException("Invalid VMD section length");
                return n;
            }
            uint UInt() { pos += 4; return BitConverter.ToUInt32(data, pos - 4); }
            float Number()
            {
                pos += 4;
                float f = BitConverter.ToSingle(data, pos - 4);
                if (!(Math.Abs(f) <= 1000000f)) throw new InvalidDataException("Invalid VMD number");
                return f;
            }
            int Frame()
            {
                uint f = UInt();
                if (f > 16777215) throw new InvalidDataException("VMD frame exceeds playback precision");
                return (int)f;
            }
            string Label(int length)
            {
                ulong a = 0, b = 0;
                uint c = 0;
                int i = 0;
                for (; i < length && data[pos + i] != 0; i++)
                {
                    uint v = data[pos + i];
                    if (i < 8) a |= (ulong)v << (i * 8);
                    else if (i < 16) b |= (ulong)v << ((i - 8) * 8);
                    else c |= v << ((i - 16) * 8);
                }
                var key = (a, b, c);
                if (!names.TryGetValue(key, out string name))
                {
                    if (names.Count >= 32768) throw new InvalidDataException("Too many VMD tracks");
                    name = i > 0 ? Name(MmdEncoding.Decode(data, pos, i)) : "";
                    names.Add(key, name);
                }
                pos += length;
                return name;
            }
            void Add<T>(Dictionary<string, Track<T>> tracks, string name, int frame, T value)
            {
                if (--budget < 0) throw new InvalidDataException("Too many VMD keys");
                if (name.Length == 0) return;
                if (!tracks.TryGetValue(name, out var track)) tracks.Add(name, track = new Track<T>());
                track.Add(frame, value);
                lastFrame = Math.Max(lastFrame, frame);
            }
            internal VmdMotion Read()
            {
                pos = 30 + NameWidth(data);
                int n = Count(111, budget);
                for (int i = 0; i < n; i++)
                {
                    string bone = Label(15);
                    int frame = Frame();
                    var offset = new Vector3(-Number(), Number(), -Number()) * 0.08f;
                    var q = new Quaternion(-Number(), Number(), -Number(), Number()).normalized;
                    var key = new Pose(offset, q, UInt(), UInt(), UInt(), UInt());
                    pos += 48; // Redundant shifted copies of interpolation channels.
                    Add(result.Bones, bone, frame, key);
                }

                if (pos < data.Length)
                {
                    n = Count(23, budget);
                    for (int i = 0; i < n; i++) Add(result.Morphs, Label(15), Frame(), Number());
                }
                if (!result.HasBones && !result.HasMorphs)
                    throw new InvalidDataException("VMD has no model or facial motion");

                // Skip camera, light and shadow entirely, including their duration.
                Skip(61); Skip(28); Skip(9);
                if (pos < data.Length)
                {
                    n = Count(9, MaxKeys);
                    for (int i = 0; i < n; i++)
                    {
                        if (data.Length - pos < 9) throw new InvalidDataException("Truncated VMD IK property");
                        int frame = Frame();
                        pos++; // Ignore visibility changes on a desktop avatar.
                        int enabled = Count(21, budget);
                        for (int j = 0; j < enabled; j++) Add(result.switches, Label(20), frame, data[pos++] != 0);
                    }
                }
                foreach (var track in result.Bones.Values) track.Sort();
                foreach (var track in result.Morphs.Values) track.Sort();
                foreach (var track in result.switches.Values) track.Sort();
                result.Duration = Math.Max(1, lastFrame) / (float)FramesPerSecond;
                return result;
            }
            void Skip(int stride)
            {
                if (pos == data.Length) return;
                int count = Count(stride, MaxBytes / stride);
                pos += count * stride;
            }
        }
    }
}
