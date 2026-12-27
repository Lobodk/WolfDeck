using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WolfDeck.Identity;

internal static partial class CurrentUserProtection
{
    private const int UiForbidden = 1;

    internal static byte[] Protect(byte[] plaintext, ReadOnlySpan<byte> purpose) => Transform(plaintext, purpose, true);
    internal static byte[] Unprotect(byte[] ciphertext, ReadOnlySpan<byte> purpose) => Transform(ciphertext, purpose, false);

    private static unsafe byte[] Transform(byte[] data, ReadOnlySpan<byte> purpose, bool protect)
    {
        fixed (byte* inputPointer = data, purposePointer = purpose)
        {
            var input = new Blob(data.Length, (nint)inputPointer);
            var entropy = new Blob(purpose.Length, (nint)purposePointer);
            bool succeeded = protect
                ? CryptProtectData(in input, 0, in entropy, 0, 0, UiForbidden, out var output)
                : CryptUnprotectData(in input, 0, in entropy, 0, 0, UiForbidden, out output);
            if (!succeeded)
                throw new CryptographicException("Windows could not protect or open the TLS identity.",
                    new Win32Exception(Marshal.GetLastPInvokeError()));

            var bytes = new Span<byte>((void*)output.Data, output.Length);
            try
            {
                return bytes.ToArray();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                _ = LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Blob(int length, nint data)
    {
        internal readonly int Length = length;
        internal readonly nint Data = data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(in Blob input, nint description, in Blob entropy,
        nint reserved, nint prompt, int flags, out Blob output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(in Blob input, nint description, in Blob entropy,
        nint reserved, nint prompt, int flags, out Blob output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
