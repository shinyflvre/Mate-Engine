using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace MateEngine.Mmd
{
    // A folder may hold a single motion + audio, or several same-stem pairs.
    // Filenames are matched within one directory only. Never load a remote URI.
    public sealed class VmdSong
    {
        public string Title, MotionPath, AudioPath;
        readonly List<string> overlays = new List<string>();
        internal IReadOnlyList<string> Overlays => overlays;

        static string Stem(string path) => Path.GetFileNameWithoutExtension(path);
        static readonly string[] suffixes = { "facial", "face", "lip", "lips", "expressions", "表情", "リップ", "口パク" };
        static bool Extra(string name) => suffixes.Any(s => name == s || name.EndsWith("_" + s, StringComparison.Ordinal)
            || name.EndsWith("-" + s, StringComparison.Ordinal) || name.EndsWith("." + s, StringComparison.Ordinal));

        public static IEnumerable<VmdSong> Discover(List<string> paths)
        {
            var groups = paths.Where(p => p.EndsWith(".vmd", StringComparison.OrdinalIgnoreCase) || Format(p) != AudioType.UNKNOWN)
                .GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var files = group.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                var motions = files.Where(p => p.EndsWith(".vmd",StringComparison.OrdinalIgnoreCase) && VmdMotion.HasDance(p)).ToList();
                var body = motions.Where(p => !Extra(Stem(p).ToLowerInvariant())).ToList();
                if (body.Count == 0) body = motions;
                var sounds = files.Where(p => Format(p) != AudioType.UNKNOWN).ToList();
                var folder = Path.GetFileName(group.Key);
                foreach (string path in body)
                {
                    string name = Stem(path), key = name.ToLowerInvariant();
                    bool generic = key == "motion" || key == "dance" || key == "body" || key == "モーション";
                    var song = new VmdSong { Title = generic && body.Count == 1 && !string.IsNullOrEmpty(folder) ? folder : name, MotionPath = path };
                    song.AudioPath = sounds.Find(p => string.Equals(Stem(p), name, StringComparison.OrdinalIgnoreCase));
                    if (song.AudioPath == null && body.Count == 1)
                        song.AudioPath = sounds.Find(p => string.Equals(Stem(p), folder, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(Stem(p), "music", StringComparison.OrdinalIgnoreCase))
                            ?? (sounds.Count == 1 ? sounds[0] : null);
                    foreach (string extra in motions)
                    {
                        if (body.Contains(extra)) continue;
                        string stem = Stem(extra).ToLowerInvariant();
                        if (stem.StartsWith(key + "_", StringComparison.Ordinal) || stem.StartsWith(key + ".", StringComparison.Ordinal)
                            || stem.StartsWith(key + "-", StringComparison.Ordinal) || (body.Count == 1 && suffixes.Contains(stem)))
                            song.overlays.Add(extra);
                    }
                    yield return song;
                }
            }
        }

        // The mod picker imports a local copy. Keep the soundtrack and facial
        // tracks next to it, never copy unrelated files from a user's folder.
        public static VmdSong Install(string source, string mods)
        {
            string path = Path.GetFullPath(source);
            var song = Discover(Directory.GetFiles(Path.GetDirectoryName(path)).ToList())
                .FirstOrDefault(s => string.Equals(s.MotionPath, path, StringComparison.OrdinalIgnoreCase));
            if (song == null) throw new InvalidDataException("Choose the character's VMD motion file.");
            string root = Path.Combine(mods, "MMD");
            string title = song.Title.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(title)) throw new InvalidDataException("Invalid motion name.");
            string folder = Path.Combine(root, title);
            if (path.StartsWith(Path.GetFullPath(mods) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return song;
            for (int n = 2; Directory.Exists(folder) || File.Exists(folder); ++n)
                folder = Path.Combine(root, title + " (" + n + ")");
            Directory.CreateDirectory(folder);
            var copied = new List<string>();
            void Copy(string from, string filename)
            {
                var target = Path.Combine(folder, filename);
                File.Copy(from, target, false);
                copied.Add(target);
            }
            try
            {
                if (song.AudioPath != null) Copy(song.AudioPath, "music" + Path.GetExtension(song.AudioPath));
                for (int i = 0; i < song.overlays.Count; ++i)
                    Copy(song.overlays[i], "motion_" + i + "_facial.vmd");
                Copy(song.MotionPath, "motion.vmd");
                var result = Discover(copied).Single();
                File.WriteAllLines(Path.Combine(folder, ".mate-import"), copied.Select(Path.GetFileName));
                return result;
            }
            catch
            {
                foreach (string file in copied) File.Delete(file);
                throw;
            }
        }

        public static void RemoveCompanions(string path)
        {
            if (string.IsNullOrEmpty(path) || Path.GetFileName(path) != "motion.vmd") return;
            string folder = Path.GetDirectoryName(path);
            string root = Path.GetFullPath(Path.Combine(Application.persistentDataPath, "Mods", "MMD"));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)), root, StringComparison.OrdinalIgnoreCase)
                || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            string manifest = Path.Combine(folder, ".mate-import");
            if (!File.Exists(manifest)) return;
            foreach (string name in File.ReadLines(manifest))
            {
                if (Path.GetFileName(name) != name) continue;
                if ((Stem(name) == "music" && Format(name) != AudioType.UNKNOWN)
                    || (name.StartsWith("motion_", StringComparison.Ordinal) && name.EndsWith("_facial.vmd", StringComparison.Ordinal)))
                    File.Delete(Path.Combine(folder, name));
            }
            File.Delete(manifest);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }

        public VmdMotion Read()
        {
            long remaining = VmdMotion.MaxBytes;
            VmdMotion Load(string path)
            {
                var n = new FileInfo(path).Length;
                if (n <= 0 || n > remaining) throw new InvalidDataException("Invalid VMD file size.");
                remaining -= n;
                return VmdMotion.Read(File.ReadAllBytes(path));
            }
            var motion = Load(MotionPath);
            foreach (string path in overlays) motion.Merge(Load(path));
            return motion;
        }

        public UnityWebRequest OpenAudio()
        {
            var uri = new Uri(Path.GetFullPath(AudioPath));
            if (!uri.IsFile || uri.IsUnc) throw new InvalidDataException("Only local dance music is supported.");
            return UnityWebRequestMultimedia.GetAudioClip(uri.AbsoluteUri, Format(AudioPath));
        }

        static AudioType Format(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".mp3": return AudioType.MPEG;
                case ".wav": return AudioType.WAV;
                case ".ogg": return AudioType.OGGVORBIS;
                default: return AudioType.UNKNOWN;
            }
        }
    }
}
