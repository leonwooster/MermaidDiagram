using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Windows DPAPI through P/Invoke of <c>crypt32!CryptProtectData</c> / <c>CryptUnprotectData</c>
    /// (spec §3.1.4, decision C5: no ProtectedData package). Uses <c>CRYPTPROTECT_UI_FORBIDDEN</c>
    /// only, so the scope is the current Windows user, exactly like
    /// <c>ProtectedData.Protect(…, DataProtectionScope.CurrentUser)</c>. Unmanaged copies of the
    /// input are zeroed before they are freed; DPAPI output is released with <c>LocalFree</c>.
    /// Only call it behind <see cref="OperatingSystem.IsWindows"/>.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class DpapiAiDataProtector : IAiDataProtector
    {
        /// <summary>Never show a UI prompt.</summary>
        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        public byte[] Protect(byte[] plaintext, byte[] entropy) => Transform(plaintext, entropy, protect: true);

        public byte[] Unprotect(byte[] protectedData, byte[] entropy) => Transform(protectedData, entropy, protect: false);

        private static byte[] Transform(byte[] input, byte[] entropy, bool protect)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (entropy == null) throw new ArgumentNullException(nameof(entropy));

            var inputPtr = IntPtr.Zero;
            var entropyPtr = IntPtr.Zero;
            var output = default(NativeMethods.DATA_BLOB);
            try
            {
                inputPtr = Allocate(input);
                entropyPtr = Allocate(entropy);
                var inputBlob = new NativeMethods.DATA_BLOB { cbData = input.Length, pbData = inputPtr };
                var entropyBlob = new NativeMethods.DATA_BLOB { cbData = entropy.Length, pbData = entropyPtr };

                var ok = protect
                    ? NativeMethods.CryptProtectData(ref inputBlob, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
                    : NativeMethods.CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
                if (!ok)
                {
                    var code = Marshal.GetLastWin32Error();
                    throw new CryptographicException(protect ? $"DPAPI protect failed (error {code})." : $"DPAPI unprotect failed (error {code}).");
                }
                if (output.cbData < 0 || (output.cbData > 0 && output.pbData == IntPtr.Zero))
                {
                    throw new CryptographicException("DPAPI returned no data.");
                }

                var result = new byte[output.cbData];
                if (output.cbData > 0) Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    // Unprotect output is plaintext: wipe it before releasing it.
                    if (!protect) Wipe(output.pbData, output.cbData);
                    NativeMethods.LocalFree(output.pbData);
                }
                Free(inputPtr, input?.Length ?? 0);
                Free(entropyPtr, entropy?.Length ?? 0);
            }
        }

        private static IntPtr Allocate(byte[] data)
        {
            var ptr = Marshal.AllocHGlobal(System.Math.Max(1, data.Length));
            if (data.Length > 0) Marshal.Copy(data, 0, ptr, data.Length);
            return ptr;
        }

        private static void Free(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero) return;
            Wipe(ptr, length);
            Marshal.FreeHGlobal(ptr);
        }

        private static void Wipe(IntPtr ptr, int length)
        {
            if (ptr == IntPtr.Zero || length <= 0) return;
            Marshal.Copy(new byte[length], 0, ptr, length);
        }

        private static class NativeMethods
        {
            [StructLayout(LayoutKind.Sequential)]
            internal struct DATA_BLOB
            {
                public int cbData;
                public IntPtr pbData;
            }

            [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CryptProtectData(
                ref DATA_BLOB pDataIn,
                string? szDataDescr,
                ref DATA_BLOB pOptionalEntropy,
                IntPtr pvReserved,
                IntPtr pPromptStruct,
                int dwFlags,
                out DATA_BLOB pDataOut);

            [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CryptUnprotectData(
                ref DATA_BLOB pDataIn,
                IntPtr ppszDataDescr,
                ref DATA_BLOB pOptionalEntropy,
                IntPtr pvReserved,
                IntPtr pPromptStruct,
                int dwFlags,
                out DATA_BLOB pDataOut);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern IntPtr LocalFree(IntPtr hMem);
        }
    }
}
