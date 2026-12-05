using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace Scarlett.Updates
{
    internal static class InstallerTrust
    {
        internal static void Verify(string path, X509Certificate2 expected, bool requireTrusted)
        {
            VerifySignature(path, requireTrusted);
            using (var signer = X509Certificate.CreateFromSignedFile(path))
            {
                if (!string.Equals(signer.GetCertHashString(), expected.Thumbprint, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The installer signature does not match its package certificate.");
            }
        }

        internal static void VerifySignature(string path, bool requireTrusted)
        {
            int result = VerifyFile(path);
            const int UntrustedRoot = unchecked((int)0x800B0109);
            const int IncompleteChain = unchecked((int)0x800B010A);
            // Experimental signers may not yet be trusted. Never accept hash, timestamp, or explicit distrust failures.
            if (result != 0 && (requireTrusted || (result != UntrustedRoot && result != IncompleteChain)))
                throw new InvalidDataException($"Windows rejected the installer signature (0x{result:X8}).");
        }

        private static int VerifyFile(string path)
        {
            var file = new FileInfo
            {
                Size = (uint)Marshal.SizeOf(typeof(FileInfo)),
                Path = path,
            };
            var pointer = Marshal.AllocHGlobal((int)file.Size);
            try
            {
                Marshal.StructureToPtr(file, pointer, false);
                var data = new TrustData
                {
                    Size = (uint)Marshal.SizeOf(typeof(TrustData)),
                    Ui = 2, Choice = 1, File = pointer, Flags = 0x1000,
                };
                var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            finally
            {
                Marshal.DestroyStructure(pointer, typeof(FileInfo));
                Marshal.FreeHGlobal(pointer);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo
        {
            internal uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
            internal IntPtr Handle, KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal uint Size;
            internal IntPtr Callback, Client;
            internal uint Ui, Revocation, Choice;
            internal IntPtr File;
            internal uint StateAction;
            internal IntPtr State, Url;
            internal uint Flags, Context;
            internal IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    }
}
