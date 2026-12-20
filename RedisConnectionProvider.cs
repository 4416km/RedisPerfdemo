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
            string connectionString = Environment.GetEnvironmentVariable("RedisConnectionString");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString = ConfigurationManager.AppSettings["RedisConnectionString"];
            }

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ConfigurationErrorsException(
                    "Set the RedisConnectionString application setting or environment variable.");
            }

            return ConnectionMultiplexer.Connect(connectionString);
        }
    }
}
