using System;
using System.Collections.Generic;
using System.Configuration;
using System.Net;
using System.Threading.Tasks;
using StackExchange.Redis;
using RedisPerfdemo.Telemetry;

namespace RedisPerfdemo
{
    public static class RedisConnectionProvider
    {
        private static readonly object SyncRoot = new object();
        private static ConnectionMultiplexer connection;
        private static bool sslEnabled;
        private static bool adminCommandsAllowed;

        public static IDatabase GetDatabase()
        {
            return GetConnection().GetDatabase();
        }

        public static TimeSpan Ping()
        {
            return GetDatabase().Ping();
        }

        internal static async Task<RedisServerInfoSnapshot> GetServerInfoAsync()
        {
            ConnectionMultiplexer multiplexer = GetConnection();
            bool tlsEnabled;
            bool canReadServerInfo;
            lock (SyncRoot)
            {
                tlsEnabled = sslEnabled;
                canReadServerInfo = adminCommandsAllowed;
            }

            bool connected = multiplexer.IsConnected;
            EndPoint[] endpoints = multiplexer.GetEndPoints();
            var servers = new List<RedisServerNodeInfo>();
            foreach (EndPoint endpoint in endpoints)
            {
                IServer server = multiplexer.GetServer(endpoint);
                bool serverConnected = connected && server.IsConnected;
                if (!serverConnected)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, false, null));
                    continue;
                }

                if (!canReadServerInfo)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, null));
                    continue;
                }

                try
                {
                    var info = await server.InfoAsync().ConfigureAwait(false);
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, info));
                }
                catch (RedisCommandException)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, null));
                }
                catch (RedisException)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, null));
                }
                catch (TimeoutException)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, null));
                }
                catch (InvalidOperationException)
                {
                    servers.Add(RedisServerInfoMapper.CreateNode(endpoint, true, null));
                }
            }

            return new RedisServerInfoSnapshot(
                connected ? "connected" : "disconnected", tlsEnabled, servers);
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
                sslEnabled = false;
                adminCommandsAllowed = false;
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
            ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
            ConnectionMultiplexer multiplexer = ConnectionMultiplexer.Connect(options);
            sslEnabled = options.Ssl;
            adminCommandsAllowed = options.AllowAdmin;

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
