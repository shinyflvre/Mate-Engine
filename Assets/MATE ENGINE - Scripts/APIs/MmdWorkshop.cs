using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MateEngine.Mmd
{
    // Workshop payloads are explicit file sets. Never publish an entire Downloads
    // folder, or import arbitrary files into the recursive mod scanner.
    internal static class MmdWorkshop
    {
        internal const string AvatarTag = "MMD", DanceTag = "VMD";
        internal const string Preview = "mate-model-preview.png";
        const string Marker = ".mate-workshop";
        static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
            { ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".sph", ".spa" };

        internal static bool IsPmx(string path) => string.Equals(Path.GetExtension(path), ".pmx", StringComparison.OrdinalIgnoreCase);
        internal static bool IsVmd(string path) => string.Equals(Path.GetExtension(path), ".vmd", StringComparison.OrdinalIgnoreCase);
        static bool Regular(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        static string Number(ulong id) => id.ToString(CultureInfo.InvariantCulture);
        static string Cache(string root) => Path.Combine(root, "MMD", "Workshop");
        internal static string DanceKey(ulong id, string localTitle) =>
            id == 0 ? localTitle : "vmd:workshop:" + Number(id);

        internal static ulong DanceId(string path, string mods)
        {
            if (!IsVmd(path)) return 0;
            var item = Directory.GetParent(Path.GetFullPath(path))?.Parent;
            if (item?.Parent == null || !string.Equals(item.Parent.FullName, Path.GetFullPath(Cache(mods)), StringComparison.OrdinalIgnoreCase)) return 0;
            return ulong.TryParse(item.Name, out var id) && File.Exists(Path.Combine(item.FullName, Marker)) ? id : 0;
        }

        static void Copy(string source, string destination)
        {
            if (!Regular(source)) throw new InvalidDataException("Linked Workshop files are not supported.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            File.Copy(source, destination, false);
        }

        internal static string PackModel(string source, string destination)
        {
            if (!IsPmx(source) || !Regular(source) || new FileInfo(source).Length > 384L * 1024 * 1024)
                throw new InvalidDataException("Invalid PMX Workshop model.");
            string root = Path.GetDirectoryName(Path.GetFullPath(source));
            var model = PmxReader.Read(File.ReadAllBytes(source));
            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remaining = 512L * 1024 * 1024;
            void Texture(string reference)
            {
                if (string.IsNullOrWhiteSpace(reference) || !Images.Contains(Path.GetExtension(reference))) return;
                string file;
                try { file = PmxTextures.Resolve(root, reference.Replace('\\','/')); }
                catch (FileNotFoundException) { return; }
                catch (DirectoryNotFoundException) { return; }
                catch (InvalidDataException) { return; }
                if (!File.Exists(file) || !copied.Add(file)) return;
                long bytes = new FileInfo(file).Length;
                if (bytes > 96L * 1024 * 1024 || bytes > remaining)
                    throw new InvalidDataException("PMX textures exceed the model limits.");
                remaining -= bytes;
                Copy(file, Path.Combine(destination, Path.GetRelativePath(root, file)));
            }
            void FromTable(int index)
            {
                if ((uint)index < model.Textures.Length) Texture(model.Textures[index]);
            }
            foreach (var m in model.Materials)
            {
                FromTable(m.Texture);
                if (m.SphereMode >= 1 && m.SphereMode <= 3) FromTable(m.Sphere);
                if (!m.SharedToon) FromTable(m.Toon);
                else if ((uint)m.Toon < 10)
                {
                    string name = "toon" + (m.Toon + 1).ToString("00", CultureInfo.InvariantCulture) + ".bmp";
                    Texture(File.Exists(Path.Combine(root, name)) ? name : "toon/" + name);
                }
            }
            string target = Path.Combine(destination, Path.GetFileName(source));
            Copy(source, target);
            return target;
        }

        internal static VmdSong Song(string source)
        {
            string path = Path.GetFullPath(source);
            var files = Directory.EnumerateFiles(Path.GetDirectoryName(path)).Where(Regular).ToList();
            return VmdSong.Discover(files).FirstOrDefault(s => string.Equals(s.MotionPath, path, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("No character motion found in this VMD.");
        }

        internal static string PackSong(VmdSong song, string destination)
        {
            long remaining = VmdMotion.MaxBytes - new FileInfo(song.MotionPath).Length;
            foreach (var file in song.Overlays) remaining -= new FileInfo(file).Length;
            if (remaining < 0) throw new InvalidDataException("VMD motion exceeds the player limit.");
            if (song.AudioPath != null) Copy(song.AudioPath, Path.Combine(destination, "music" + Path.GetExtension(song.AudioPath)));
            for (int i = 0; i < song.Overlays.Count; ++i)
                Copy(song.Overlays[i], Path.Combine(destination, "motion_" + i + "_facial.vmd"));
            string target = Path.Combine(destination, "motion.vmd");
            Copy(song.MotionPath, target);
            return target;
        }

        // Skip camera-only files and prefer a model or body over auxiliary tracks.
        internal static string FindSource(string directory)
        {
            var queue = new Queue<string>();
            queue.Enqueue(directory);
            for (int n = 0; n < 128 && queue.Count > 0; ++n)
            {
                var current = queue.Dequeue();
                if (!Regular(current)) continue;
                var files = Directory.EnumerateFiles(current).Where(Regular).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                string file = files.FirstOrDefault(IsPmx) ?? VmdSong.Discover(files).FirstOrDefault()?.MotionPath;
                if (file != null) return file;
                foreach (string sub in Directory.EnumerateDirectories(current).Where(Regular).Take(128 - queue.Count))
                    queue.Enqueue(sub);
            }
            return null;
        }

        static string Title(string source, VmdSong song, ulong id)
        {
            var meta = Path.Combine(Path.GetDirectoryName(source), "metadata.json");
            string title = song.Title;
            if (File.Exists(meta) && Regular(meta) && new FileInfo(meta).Length < 65536)
            {
                try { title = (string)JObject.Parse(File.ReadAllText(meta))["title"] ?? title; }
                catch (Newtonsoft.Json.JsonException) { }
            }
            title = new string(title.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c)).Take(100).ToArray()).Trim().TrimEnd('.');
            if (title.Length == 0 || title == Number(id)) title = "VMD " + Number(id);
            return title;
        }

        // Match actual files against our own inventory, never use a path read
        // from the manifest as a deletion target. Leave user additions alone.
        static string Signature(string root, string file)
        {
            var info = new FileInfo(file);
            return info.Length + "|" + info.LastWriteTimeUtc.Ticks + "|" + Path.GetRelativePath(root, file);
        }

        static string[] Manifest(string item, ulong id)
        {
            string path = Path.Combine(item, Marker);
            if (!Regular(item) || !File.Exists(path) || !Regular(path) || new FileInfo(path).Length > 4 * 1024 * 1024)
                throw new IOException("Unmanaged Workshop folder.");
            var lines = File.ReadAllLines(path);
            if (lines.Length < 3 || lines[0] != "MateEngine MMD 1 " + Number(id))
                throw new IOException("Invalid Workshop inventory.");
            return lines;
        }

        static IEnumerable<string> Contents(string dir)
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                if (!Regular(file)) throw new IOException("Linked Workshop cache file.");
                yield return file;
            }
            foreach (string child in Directory.EnumerateDirectories(dir))
            {
                if (!Regular(child)) throw new IOException("Linked Workshop cache folder.");
                foreach (string file in Contents(child)) yield return file;
            }
        }

        // Each published ID owns one replaceable directory. Stage outside Mods
        // so a partially copied dance can never appear in the player.
        internal static bool Install(string source, string root, ulong id, uint timestamp, out string target)
        {
            bool model = IsPmx(source);
            string cache = Cache(root), item = Path.Combine(cache, Number(id));
            string marker = Path.Combine(item, Marker);
            string stamp = timestamp + "|" + new FileInfo(source).Length + "|" + File.GetLastWriteTimeUtc(source).Ticks;
            var song = model ? null : Song(source);
            string relative = model ? Path.GetFileName(source) : Path.Combine(Title(source, song, id), "motion.vmd");
            target = Path.Combine(item, relative);
            Directory.CreateDirectory(cache);
            if (!Regular(cache) || !Regular(Path.GetDirectoryName(cache))) throw new IOException("Invalid Workshop cache path.");
            if (Directory.Exists(item))
            {
                var previous = Manifest(item, id);
                var expected = new HashSet<string>(previous.Skip(2), StringComparer.OrdinalIgnoreCase);
                bool extra = false;
                foreach (string file in Contents(item))
                    if (file != marker && !expected.Remove(Signature(item, file))) extra = true;
                if (File.Exists(target) && previous[1] == stamp && expected.Count == 0) return false;
                if (extra) throw new IOException("Workshop cache includes local changes. Keeping the current copy.");
            }
            string stage = Path.Combine(Path.GetDirectoryName(root), ".mate-stage-" + Guid.NewGuid().ToString("N"));
            string old = stage + ".old";
            try
            {
                if (model) PackModel(source, stage);
                else
                {
                    string dance = Path.GetDirectoryName(Path.Combine(stage, relative));
                    PackSong(song, dance);
                    var thumbnail = Path.Combine(Path.GetDirectoryName(source), "thumb.png");
                    if (File.Exists(thumbnail) && new FileInfo(thumbnail).Length <= 2 * 1024 * 1024)
                        Copy(thumbnail, Path.Combine(dance, "thumb.png"));
                }
                var inventory = new List<string> { "MateEngine MMD 1 " + Number(id), stamp };
                inventory.AddRange(Contents(stage).Select(file => Signature(stage, file)));
                File.WriteAllLines(Path.Combine(stage, Marker), inventory);
                if (Directory.Exists(item)) Directory.Move(item, old);
                try { Directory.Move(stage, item); }
                catch
                {
                    if (Directory.Exists(old)) Directory.Move(old, item);
                    throw;
                }
                if (Directory.Exists(old)) Directory.Delete(old, true);
                return true;
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        internal static bool Prune(string root, HashSet<ulong> subscribed)
        {
            string cache = Cache(root);
            if (!Directory.Exists(cache) || !Regular(cache) || !Regular(Path.GetDirectoryName(cache))) return false;
            bool removed = false;
            foreach (string item in Directory.GetDirectories(cache))
            {
                if (!ulong.TryParse(Path.GetFileName(item), out ulong id) || subscribed.Contains(id)) continue;
                try
                {
                    var owned = new HashSet<string>(Manifest(item, id).Skip(2), StringComparer.OrdinalIgnoreCase);
                    var files = Contents(item).Where(f => owned.Contains(Signature(item, f))).ToArray();
                    foreach (string file in files)
                    {
                        File.Delete(file);
                        removed = true;
                        string dir = Path.GetDirectoryName(file);
                        while (dir != item && !Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            Directory.Delete(dir);
                            dir = Path.GetDirectoryName(dir);
                        }
                    }
                    File.Delete(Path.Combine(item, Marker));
                    if (!Directory.EnumerateFileSystemEntries(item).Any()) Directory.Delete(item);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return removed;
        }
    }
}
