using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MateEngine.Mmd
{
    // VMD uses fixed width Windows-31J strings. Unity players can strip I18N.CJK.
    internal static class MmdEncoding
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] input, int length,
            [Out] byte[] output, int capacity);
#endif
        static readonly Encoding Japanese = GetJapanese();

        static Encoding GetJapanese()
        {
            try { return Encoding.GetEncoding(932); }
            catch (Exception ex) when (ex is NotSupportedException || ex is ArgumentException) { return null; }
        }

        public static string Decode(byte[] bytes, int offset, int length)
        {
            int end = Array.IndexOf(bytes, (byte)0, offset, length);
            if (end >= 0) length = end - offset;
            if (length == 0) return string.Empty;
            if (Japanese != null) return Japanese.GetString(bytes, offset, length);
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            var buffer = new byte[length];
            Buffer.BlockCopy(bytes, offset, buffer, 0, length);
            // Unity Mono can truncate native WCHARs when marshalling a char[].
            // Windows writes UTF-16LE bytes, but capacity and count are in WCHARs.
            var utf16 = new byte[checked(length * 2)];
            int count = MultiByteToWideChar(932, 0, buffer, length, utf16, length);
            if (count > 0) return Encoding.Unicode.GetString(utf16, 0, count * 2);
#endif
            throw new InvalidDataException("This player needs Shift-JIS support for MMD motion names.");
        }
    }
}
