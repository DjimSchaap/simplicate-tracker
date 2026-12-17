using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SimplicateTracker
{
    [SupportedOSPlatform("macos")]
    internal static class MacStateProtection
    {
        private const int NonceLength = 12;
        private const int TagLength = 16;
        private const int HeaderLength = NonceLength + TagLength;

        // Keep the variable-size pending queue in state.dat. Only its encryption key goes in Keychain.
        internal static byte[] Protect(byte[] data, bool allowKeyCreation)
        {
            using var cipher = OpenCipher(allowKeyCreation);
            var encrypted = new byte[HeaderLength + data.Length];
            var nonce = encrypted.AsSpan(0, NonceLength);
            RandomNumberGenerator.Fill(nonce);
            cipher.Encrypt(nonce, data, encrypted.AsSpan(HeaderLength), encrypted.AsSpan(NonceLength, TagLength));
            return encrypted;
        }

        internal static byte[] Unprotect(byte[] encrypted)
        {
            if (encrypted.Length < HeaderLength)
                throw new CryptographicException("The saved tracker state is incomplete.");

            using var cipher = OpenCipher(allowKeyCreation: false);
            var data = new byte[encrypted.Length - HeaderLength];
            cipher.Decrypt(encrypted.AsSpan(0, NonceLength), encrypted.AsSpan(HeaderLength),
                encrypted.AsSpan(NonceLength, TagLength), data);
            return data;
        }

        private static AesGcm OpenCipher(bool allowKeyCreation)
        {
            var key = new byte[32];
            try
            {
                MacKeychain.ReadStateKey(key, allowKeyCreation);
                return new AesGcm(key, TagLength);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    [SupportedOSPlatform("macos")]
    internal static class MacKeychain
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const int ItemNotFound = -25300;
        private const uint Utf8 = 0x08000100;
        private static readonly nint SecurityLibrary = NativeLibrary.Load(Security);
        private static readonly nint FoundationLibrary = NativeLibrary.Load(Foundation);

        internal static void ReadStateKey(byte[] key, bool allowKeyCreation)
        {
            nint attributes = CFDictionaryCreateMutable(0, 0,
                NativeLibrary.GetExport(FoundationLibrary, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(FoundationLibrary, "kCFTypeDictionaryValueCallBacks"));
            nint result = 0;
            try
            {
                CFDictionarySetValue(attributes, Constant("kSecClass"), Constant("kSecClassGenericPassword"));
                SetString(attributes, "kSecAttrService", "Simplicate Time Tracker");
                SetString(attributes, "kSecAttrAccount", "State encryption key");
                nint returnData = Constant("kSecReturnData");
                CFDictionarySetValue(attributes, returnData,
                    Marshal.ReadIntPtr(NativeLibrary.GetExport(FoundationLibrary, "kCFBooleanTrue")));

                int status = SecItemCopyMatching(attributes, out result);
                if (status == ItemNotFound && allowKeyCreation)
                {
                    CFDictionaryRemoveValue(attributes, returnData);
                    RandomNumberGenerator.Fill(key);
                    nint value = CFDataCreate(0, key, key.Length);
                    CFDictionarySetValue(attributes, Constant("kSecValueData"), value);
                    CFRelease(value);
                    CheckStatus(SecItemAdd(attributes, 0));
                    return;
                }

                CheckStatus(status);
                if (result == 0 || CFDataGetLength(result) != key.Length)
                    throw new CryptographicException("The saved tracker key is invalid.");
                Marshal.Copy(CFDataGetBytePtr(result), key, 0, key.Length);
            }
            finally
            {
                if (result != 0)
                    CFRelease(result);
                CFRelease(attributes);
            }
        }

        private static nint Constant(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(SecurityLibrary, name));

        private static void SetString(nint attributes, string field, string text)
        {
            nint value = CFStringCreateWithCString(0, text, Utf8);
            CFDictionarySetValue(attributes, Constant(field), value);
            CFRelease(value);
        }

        private static void CheckStatus(int status)
        {
            if (status != 0)
                throw new CryptographicException($"The tracker could not access its key in macOS Keychain (error {status}).");
        }

        [DllImport(Security)]
        private static extern int SecItemCopyMatching(nint query, out nint result);
        [DllImport(Security)]
        private static extern int SecItemAdd(nint attributes, nint result);
        [DllImport(Foundation)]
        private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keyCallbacks, nint valueCallbacks);
        [DllImport(Foundation)]
        private static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);
        [DllImport(Foundation)]
        private static extern void CFDictionaryRemoveValue(nint dictionary, nint key);
        [DllImport(Foundation)]
        private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
        [DllImport(Foundation)]
        private static extern nint CFDataCreate(nint allocator, byte[] bytes, nint length);
        [DllImport(Foundation)]
        private static extern nint CFDataGetLength(nint data);
        [DllImport(Foundation)]
        private static extern nint CFDataGetBytePtr(nint data);
        [DllImport(Foundation)]
        private static extern void CFRelease(nint value);
    }
}
