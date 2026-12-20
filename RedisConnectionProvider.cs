using System;
using System.Configuration;
using StackExchange.Redis;

namespace RedisPerfdemo
{
    public static class RedisConnectionProvider
    {
        private static readonly object SyncRoot = new object();
        private static ConnectionMultiplexer connection;

        public static IDatabase GetDatabase()
        {
            return GetConnection().GetDatabase();
        }

        public static TimeSpan Ping()
        {
            return GetDatabase().Ping();
        }

        public static void Dispose()
        {
            lock (SyncRoot)
            {
                if (connection != null)
                {
                    connection.Dispose();
                    connection = null;
                }
            }
        }

        private static ConnectionMultiplexer GetConnection()
        {
            lock (SyncRoot)
            {
                if (connection == null)
                {
                    connection = CreateConnection();
                }

                return connection;
            }
        }

        private static ConnectionMultiplexer CreateConnection()
        {
            string mode = GetSetting("RedisConnectionMode");
            if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "Local", StringComparison.OrdinalIgnoreCase))
            {
                string connectionString = GetSetting("RedisConnectionString");
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new ConfigurationErrorsException(
                        "Set RedisConnectionString or select AzureCache mode with RedisHost and RedisPassword.");
                }

                return ConnectionMultiplexer.Connect(connectionString);
            }

            if (!string.Equals(mode, "AzureCache", StringComparison.OrdinalIgnoreCase))
            {
                throw new ConfigurationErrorsException(
                    "RedisConnectionMode must be Local or AzureCache.");
            }

            return ConnectionMultiplexer.Connect(CreateAzureCacheOptions(
                GetSetting("RedisHost"), GetSetting("RedisPassword")));
        }

        internal static ConfigurationOptions CreateAzureCacheOptions(string host, string password)
        {
            if (string.IsNullOrWhiteSpace(host) || !string.Equals(host, host.Trim(), StringComparison.Ordinal) ||
                Uri.CheckHostName(host) != UriHostNameType.Dns || host.Contains(":") ||
                host.Contains("/") || host.Contains(","))
            {
                throw new ConfigurationErrorsException(
                    "RedisHost must be the Azure Cache DNS host name without a scheme or port.");
            }

            if (string.IsNullOrWhiteSpace(password))
            {
                throw new ConfigurationErrorsException(
                    "RedisPassword is required in AzureCache mode. Store the cache access key as an application setting.");
            }

            var options = new ConfigurationOptions
            {
                Ssl = true,
                SslHost = host,
                Password = password,
                AbortOnConnectFail = false,
                ConnectRetry = 3
            };
            options.EndPoints.Add(host, 6380);
            return options;
        }

        private static string GetSetting(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? ConfigurationManager.AppSettings[name] : value;
        }
    }
}
