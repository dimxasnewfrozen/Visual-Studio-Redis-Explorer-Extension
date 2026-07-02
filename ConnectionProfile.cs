namespace RedisExplorer
{
    public class ConnectionProfile
    {
        public string Name { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public int Database { get; set; }
        public bool UseSsl { get; set; }

        /// <summary>
        /// DPAPI-protected (current user) password, base64-encoded. Null if no password was set.
        /// </summary>
        public string ProtectedPassword { get; set; }
    }
}
