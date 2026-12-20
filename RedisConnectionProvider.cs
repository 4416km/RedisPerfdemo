using System;
using System.Configuration;
using StackExchange.Redis;
using RedisPerfdemo.Telemetry;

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
            string connectionString = GetConnectionString();
            ConnectionMultiplexer multiplexer = ConnectionMultiplexer.Connect(connectionString);

            if (ApiTelemetry.IsEnabled)
                multiplexer.RegisterProfiler(RedisRequestProfiler.GetCurrentSession);

            return multiplexer;
        }

        internal static string ResolveConnectionString(string environmentValue, string appSettingValue)
        {
            string connectionString = string.IsNullOrWhiteSpace(environmentValue)
                ? appSettingValue
                : environmentValue;
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ConfigurationErrorsException("RedisConnectionString must be configured.");

            return connectionString;
        }

        private static string GetConnectionString()
        {
            return ResolveConnectionString(
                Environment.GetEnvironmentVariable("RedisConnectionString"),
                ConfigurationManager.AppSettings["RedisConnectionString"]);
        }
    }
}
