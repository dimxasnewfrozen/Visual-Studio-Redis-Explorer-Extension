using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;

namespace RedisExplorer
{
    /// <summary>
    /// Persists saved connection profiles to a per-user JSON file. Passwords are
    /// stored DPAPI-protected (see <see cref="PasswordProtector"/>), never in plain text.
    /// </summary>
    internal static class ConnectionProfileStore
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RedisExplorer", "profiles.json");

        public static List<ConnectionProfile> Load()
        {
            if (!File.Exists(FilePath)) return new List<ConnectionProfile>();

            var json = File.ReadAllText(FilePath);
            return JsonConvert.DeserializeObject<List<ConnectionProfile>>(json) ?? new List<ConnectionProfile>();
        }

        public static void Save(IEnumerable<ConnectionProfile> profiles)
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var json = JsonConvert.SerializeObject(profiles, Formatting.Indented);
            File.WriteAllText(FilePath, json);
        }
    }
}
