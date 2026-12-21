using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MateEngine.Mmd
{
    // One cache and one allocation budget per avatar. Map names in a PMX may
    // use either slash convention, Japanese filenames, and .sph/.spa extensions
    // on otherwise ordinary image files. Detect the encoding from the contents.
    internal sealed class PmxTextures
    {
        const int MiB = 1024 * 1024;
        const int MaxEncodedBytes = 96 * MiB;
        readonly string directory;
        readonly string[] names;
        readonly MmdAssets owner;
        readonly Dictionary<string, Texture2D> cache = new Dictionary<string, Texture2D>(
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        readonly Dictionary<Texture2D, Color> ramps = new Dictionary<Texture2D, Color>();
        internal Color Shadow(Texture2D texture) =>
            ramps.TryGetValue(texture, out var shade) ? shade : new Color(.83f, .79f, .86f);
        long bytesLeft = 512L * MiB;
        long pixelsLeft = 128L * MiB;
        int warnings;

        internal PmxTextures(string modelPath, string[] names, MmdAssets owner)
        {
            directory = Path.GetDirectoryName(Path.GetFullPath(modelPath));
            this.names = names;
            this.owner = owner;
        }

        internal Texture2D SharedToon(int n)
        {
            string name = "toon" + (n + 1).ToString("00") + ".bmp";
            return Open(name, true, true) ?? Open("toon/" + name, true, true);
        }

        internal Texture2D Get(int index, bool ramp = false) =>
            (uint)index < names.Length ? Open(names[index], false, ramp) : null;

        Texture2D Open(string reference, bool optional, bool ramp)
        {
            if (string.IsNullOrWhiteSpace(reference)) return null;
            string file = reference.Replace('\\', '/');
            if (cache.TryGetValue(file, out var cached)) return cached;
            cache[file] = null;
            try
            {
                string path = Resolve(directory, file);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length < 18 || stream.Length > MaxEncodedBytes || stream.Length > bytesLeft)
                        throw new InvalidDataException("Texture file size outside limits.");
                    bytesLeft -= stream.Length;
                    var bytes = new byte[(int)stream.Length];
                    int p = 0;
                    while (p < bytes.Length)
                    {
                        int n = stream.Read(bytes, p, bytes.Length - p);
                        if (n == 0) throw new EndOfStreamException();
                        p += n;
                    }
                    var result = Decode(bytes, ramp);
                    // Capture the shadow end of the ramp before releasing the CPU pixels.
                    if (ramp)
                    {
                        var a = result.GetPixelBilinear(.5f, .08f);
                        var b = result.GetPixelBilinear(.5f, .92f);
                        ramps[result] = a.grayscale < b.grayscale ? a : b;
                        result.Apply(false, true);
                    }
                    result.name = Path.GetFileName(path);
                    cache[file] = result;
                    return result;
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException ||
                                      e is ArgumentException || e is UnauthorizedAccessException ||
                                      e is NotSupportedException || e is UnityException ||
                                      e is OverflowException)
            {
                if (!optional && warnings++ < 10)
                    Debug.LogWarning("[PMX] Skipping texture " + file.Substring(0, Math.Min(file.Length, 200)) + " (" + e.Message + ")");
                return null;
            }
        }

        internal static string Resolve(string directory, string file)
        {
            // Only read ordinary files below the selected model's directory.
            // Never follow absolute, UNC, ADS, parent, or reparse-point paths.
            if (file.Length > 2048 || file.StartsWith("/") || file.IndexOf(':') >= 0)
                throw new InvalidDataException("Invalid relative texture path.");
            string[] parts = file.Split('/');
            foreach (string part in parts)
            {
                if (part == "." || part.Length == 0) continue;
                if (part == ".." || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Invalid texture filename.");
            }
            string CheckedPath(string[] segments)
            {
                string current = directory;
                foreach (string part in segments)
                {
                    if (part == "." || part.Length == 0) continue;
                    current = Path.Combine(current, part);
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Texture link is not allowed.");
                }
                if (current == directory) throw new InvalidDataException("Empty texture path.");
                return current;
            }
            try { return CheckedPath(parts); }
            catch (IOException e) when (parts.Length > 1 && (e is FileNotFoundException || e is DirectoryNotFoundException))
            {
                // A flattened archive may put the referenced texture beside the PMX.
                return CheckedPath(new[] { parts[parts.Length - 1] });
            }
        }

        void CheckSize(int width, int height)
        {
            long pixels = (long)width * height;
            int max = Math.Min(8192, SystemInfo.maxTextureSize);
            if (width <= 0 || height <= 0 || width > max || height > max || pixels > pixelsLeft)
                throw new InvalidDataException("Texture dimensions exceed the avatar budget.");
            pixelsLeft -= pixels;
        }

        Texture2D Decode(byte[] b, bool ramp)
        {
            if (b[0] == 'B' && b[1] == 'M') return Bitmap(b, ramp);
            if (b[0] == 137 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' && b.Length >= 33)
                CheckSize(Big32(b, 16), Big32(b, 20));
            else if (b[0] == 255 && b[1] == 216)
                CheckJpeg(b);
            else
                return Targa(b, ramp);

            var image = new Texture2D(2, 2, TextureFormat.RGBA32, true, false);
            try
            {
                if (!ImageConversion.LoadImage(image, b, !ramp))
                    throw new InvalidDataException("Invalid PNG or JPEG.");
                return owner.Own(image);
            }
            catch
            {
                UnityEngine.Object.Destroy(image);
                throw;
            }
        }

        static int Big16(byte[] b, int p) => (b[p] << 8) | b[p + 1];
        static int Big32(byte[] b, int p) => (Big16(b, p) << 16) | Big16(b, p + 2);

        void CheckJpeg(byte[] b)
        {
            int p = 2;
            while (p + 8 < b.Length && b[p] == 255)
            {
                while (p < b.Length && b[p] == 255) ++p;
                if (p + 8 >= b.Length) break;
                int marker = b[p++];
                if (marker == 0xda || marker == 0xd9) break;
                int len = Big16(b, p);
                if (len < 2 || p + len > b.Length) break;
                if (marker >= 0xc0 && marker <= 0xc3 && len >= 8)
                {
                    CheckSize(Big16(b, p + 5), Big16(b, p + 3));
                    return;
                }
                p += len;
            }
            throw new InvalidDataException("Missing JPEG size.");
        }

        Texture2D Upload(Color32[] pixels, int width, int height, bool ramp)
        {
            var image = owner.Own(new Texture2D(width, height, TextureFormat.RGBA32, true, false));
            image.SetPixels32(pixels);
            image.Apply(true, !ramp);
            return image;
        }

        static Color32 Bgr(byte[] bytes, int p, bool alpha) =>
            new Color32(bytes[p + 2], bytes[p + 1], bytes[p], alpha ? bytes[p + 3] : (byte)255);

        Texture2D Bitmap(byte[] b, bool ramp)
        {
            if (b.Length < 54) throw new InvalidDataException("Truncated BMP header.");
            int start = BitConverter.ToInt32(b, 10), header = BitConverter.ToInt32(b, 14);
            int w = BitConverter.ToInt32(b, 18), h = BitConverter.ToInt32(b, 22);
            int bits = BitConverter.ToUInt16(b, 28), compression = BitConverter.ToInt32(b, 30);
            bool standardMasks = compression == 3 && bits == 32 && b.Length >= 66 &&
                BitConverter.ToUInt32(b, 54) == 0xff0000 && BitConverter.ToUInt32(b, 58) == 0xff00 &&
                BitConverter.ToUInt32(b, 62) == 0xff;
            if (header < 40 || header > b.Length - 14 || start < header + 14 ||
                (bits != 8 && bits != 24 && bits != 32) || (compression != 0 && !standardMasks))
                throw new InvalidDataException("Unsupported BMP layout.");
            bool flip = h < 0;
            h = Math.Abs(h);
            CheckSize(w, h);
            int step = bits / 8;
            int stride = (w * step + 3) & ~3;
            if ((long)start + stride * h > b.Length) throw new InvalidDataException("Truncated BMP data.");
            var pixels = new Color32[w * h];
            bool hasAlpha = false;
            for (int y = 0; y < h; ++y)
            {
                int row = (flip ? h - 1 - y : y) * w;
                for (int x = 0; x < w; ++x)
                {
                    int p = start + stride * y + step * x;
                    if (bits == 8)
                    {
                        p = 14 + header + 4 * b[p];
                        if (p + 4 > start) throw new InvalidDataException("Invalid BMP palette index.");
                    }
                    Color32 c = Bgr(b, p, bits == 32);
                    hasAlpha |= c.a != 0;
                    pixels[row + x] = c;
                }
            }
            // BI_RGB may reserve the fourth byte as unused padding.
            if (!hasAlpha && compression == 0)
                for (int i = 0; i < pixels.Length; ++i) pixels[i].a = 255;
            return Upload(pixels, w, h, ramp);
        }

        Texture2D Targa(byte[] b, bool ramp)
        {
            int type = b[2], bits = b[16], desc = b[17];
            if (b[1] != 0 || (type != 2 && type != 10) || (bits != 24 && bits != 32) || (desc & 192) != 0)
                throw new InvalidDataException("Unknown image format.");
            int w = BitConverter.ToUInt16(b, 12), h = BitConverter.ToUInt16(b, 14);
            CheckSize(w, h);
            int p = 18 + b[0], step = bits / 8;
            var pixels = new Color32[w * h];
            int i = 0;
            while (i < pixels.Length)
            {
                if (p >= b.Length) throw new InvalidDataException("Truncated TGA.");
                int packet = type == 10 ? b[p++] : 0;
                bool repeat = (packet & 128) != 0;
                int count = 1 + (packet & 127);
                if (i + count > pixels.Length || p + step * (repeat ? 1 : count) > b.Length)
                    throw new InvalidDataException("Truncated TGA packet.");
                for (int j = 0; j < count; ++j, ++i)
                {
                    int x = i % w, y = i / w;
                    if ((desc & 16) != 0) x = w - 1 - x;
                    if ((desc & 32) != 0) y = h - 1 - y;
                    pixels[x + y * w] = Bgr(b, p, step == 4);
                    if (!repeat) p += step;
                }
                if (repeat) p += step;
            }
            return Upload(pixels, w, h, ramp);
        }
    }
}
