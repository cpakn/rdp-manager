using System;
using System.Runtime.InteropServices;

namespace RdpManager
{
    /// <summary>
    /// Windows DPAPI (CurrentUser scope) via P/Invoke — no external packages.
    /// Encrypts secrets so they are readable only by the same Windows user on this machine.
    /// </summary>
    internal static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr,
            IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        /// <summary>Encrypt a UTF-8 string → base64. Null/empty returns "".</summary>
        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = System.Text.Encoding.UTF8.GetBytes(plain);
            var inBlob = new DATA_BLOB();
            var outBlob = new DATA_BLOB();
            try
            {
                inBlob.pbData = Marshal.AllocHGlobal(data.Length);
                inBlob.cbData = data.Length;
                Marshal.Copy(data, 0, inBlob.pbData, data.Length);

                if (!CryptProtectData(ref inBlob, "RdpManager", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                byte[] enc = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, enc, 0, outBlob.cbData);
                return Convert.ToBase64String(enc);
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        /// <summary>
        /// Encrypt a password the way mstsc expects in an .rdp file ("password 51:b:&lt;hex&gt;"):
        /// DPAPI (current user) over the UTF-16LE bytes, hex-encoded. Readable only by this user.
        /// </summary>
        public static string ProtectForRdpFile(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = System.Text.Encoding.Unicode.GetBytes(plain);
            var inBlob = new DATA_BLOB();
            var outBlob = new DATA_BLOB();
            try
            {
                inBlob.pbData = Marshal.AllocHGlobal(data.Length);
                inBlob.cbData = data.Length;
                Marshal.Copy(data, 0, inBlob.pbData, data.Length);

                if (!CryptProtectData(ref inBlob, "psw", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

                byte[] enc = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, enc, 0, outBlob.cbData);
                return Convert.ToHexString(enc);
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                Array.Clear(data, 0, data.Length);
            }
        }

        /// <summary>Decrypt a base64 blob produced by <see cref="Protect"/>. Returns "" on failure/empty.</summary>
        public static string Unprotect(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            byte[] data;
            try { data = Convert.FromBase64String(base64); }
            catch { return ""; }

            var inBlob = new DATA_BLOB();
            var outBlob = new DATA_BLOB();
            try
            {
                inBlob.pbData = Marshal.AllocHGlobal(data.Length);
                inBlob.cbData = data.Length;
                Marshal.Copy(data, 0, inBlob.pbData, data.Length);

                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                    return "";

                byte[] dec = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, dec, 0, outBlob.cbData);
                return System.Text.Encoding.UTF8.GetString(dec);
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
    }
}
