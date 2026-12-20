using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SecretProtector
{
    const string Prefix = "dpapi:";
    const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB dataIn, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DATA_BLOB dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DATA_BLOB dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DATA_BLOB dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        byte[] result = Transform(Encoding.UTF8.GetBytes(plain), true);
        return result != null ? Prefix + Convert.ToBase64String(result) : "";
    }

    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        try
        {
            byte[] result = Transform(Convert.FromBase64String(stored.Substring(Prefix.Length)), false);
            return result != null ? Encoding.UTF8.GetString(result) : "";
        }
        catch (FormatException)
        {
            return "";
        }
    }

    static byte[] Transform(byte[] input, bool protect)
    {
        var dataIn = new DATA_BLOB { cbData = input.Length, pbData = Marshal.AllocHGlobal(input.Length) };
        var dataOut = new DATA_BLOB();
        try
        {
            Marshal.Copy(input, 0, dataIn.pbData, input.Length);
            bool ok = protect
                ? CryptProtectData(ref dataIn, "MateEngine", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut)
                : CryptUnprotectData(ref dataIn, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut);
            if (!ok || dataOut.pbData == IntPtr.Zero) return null;
            byte[] output = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, output, 0, dataOut.cbData);
            return output;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(dataIn.pbData);
            if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
        }
    }
}
