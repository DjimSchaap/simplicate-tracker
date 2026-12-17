using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SimplicateTracker
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static class WindowsUpdateInstaller
    {
        private static readonly Guid ClientId = new Guid("FE69B5B1-A3EA-43E2-B6D9-2A2D9E13855C");

        internal static void Start(string path, Uri source, string sha256)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) ||
                !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The update installer path is invalid.", "path");
            if (source == null || !source.IsAbsoluteUri || source.Scheme != Uri.UriSchemeHttps || source.UserInfo.Length != 0)
                throw new ArgumentException("The update installer needs its original HTTPS download URL.", "source");
            if (sha256 == null || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                throw new ArgumentException("The update installer checksum is invalid.", "sha256");

            string installerPath = Path.GetFullPath(path);
            SaveAttachment(installerPath, source);

            // Attachment services may change or remove the file. Hold a read handle from verification through launch.
            using (var installer = File.Open(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
            {
                string actual = BitConverter.ToString(hash.ComputeHash(installer)).Replace("-", string.Empty);
                if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The update installer no longer matches the release checksum.");

                using (Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    WorkingDirectory = Path.GetDirectoryName(installerPath),
                    UseShellExecute = true,
                    Verb = "open"
                }))
                {
                    if (process == null)
                        throw new InvalidOperationException("Windows did not start the update installer.");
                }
            }
        }

        private static void SaveAttachment(string path, Uri source)
        {
            IAttachmentExecute attachment = null;
            try
            {
                attachment = (IAttachmentExecute)new AttachmentServices();
                Guid clientId = ClientId;
                RequireSuccess(attachment.SetClientGuid(ref clientId));
                RequireSuccess(attachment.SetLocalPath(path));
                RequireSuccess(attachment.SetSource(source.AbsoluteUri));

                const int prompt = 1; // S_FALSE: Windows can prompt when the installer opens.
                int policy = attachment.CheckPolicy();
                if (policy != prompt)
                    RequireSuccess(policy);

                RequireSuccess(attachment.Save());
            }
            catch (COMException error)
            {
                throw new InvalidOperationException("Windows could not approve the downloaded installer. The update was not started.", error);
            }
            finally
            {
                if (attachment != null)
                    Marshal.ReleaseComObject(attachment);
            }
        }

        private static void RequireSuccess(int result)
        {
            if (result != 0)
                throw new COMException("Windows Attachment Services rejected the operation.", result);
        }

        [ComImport, Guid("4125DD96-E03A-4103-8F70-E0597D803B9C")]
        private class AttachmentServices
        {
        }

        // Preserve the Windows SDK's IUnknown method order, including the unused slots before Save.
        [ComImport, Guid("73DB1241-1E85-4581-8E4F-A81E1D0F8C57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAttachmentExecute
        {
            [PreserveSig] int SetClientTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int SetLocalPath([MarshalAs(UnmanagedType.LPWStr)] string path);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string filename);
            [PreserveSig] int SetSource([MarshalAs(UnmanagedType.LPWStr)] string source);
            [PreserveSig] int SetReferrer([MarshalAs(UnmanagedType.LPWStr)] string referrer);
            [PreserveSig] int CheckPolicy();
            [PreserveSig] int Prompt(IntPtr parent, int prompt, out int action);
            [PreserveSig] int Save();
        }
    }
}
