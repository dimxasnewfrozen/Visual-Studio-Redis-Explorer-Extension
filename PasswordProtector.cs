using System;
using System.Security.Cryptography;
using System.Text;

namespace RedisExplorer
{
    /// <summary>
    /// Encrypts saved connection passwords with Windows DPAPI, scoped to the current
    /// user, so profiles.json never contains plain-text credentials.
    /// </summary>
    internal static class PasswordProtector
    {
        // Ties the encrypted blob to this extension so it can't be decrypted by other
        // DPAPI-consuming apps running as the same user.
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RedisExplorer.ConnectionProfile");

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return null;

            var bytes = Encoding.UTF8.GetBytes(plainText);
            var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }

        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return null;

            try
            {
                var protectedBytes = Convert.FromBase64String(protectedText);
                var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (CryptographicException)
            {
                return null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
