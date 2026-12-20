using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using StackExchange.Redis;

namespace RedisPerfdemo
{
    internal sealed class RedisServerInfoSnapshot
    {
        internal RedisServerInfoSnapshot(
            string connectionStatus, bool? tlsEnabled, IList<RedisServerNodeInfo> servers)
        {
            ConnectionStatus = connectionStatus;
            TlsEnabled = tlsEnabled;
            Servers = servers ?? new List<RedisServerNodeInfo>();
        }

        internal string ConnectionStatus { get; private set; }
        internal bool? TlsEnabled { get; private set; }
        internal IList<RedisServerNodeInfo> Servers { get; private set; }

        internal static RedisServerInfoSnapshot Unavailable()
        {
            return new RedisServerInfoSnapshot("unavailable", null, new List<RedisServerNodeInfo>());
        }
    }

    internal sealed class RedisServerNodeInfo
    {
        internal RedisServerNodeInfo(
            string host,
            int? port,
            bool connected,
            string infoStatus,
            string version,
            string mode,
            string role,
            long? uptimeSeconds,
            long? connectedClients)
        {
            Host = host;
            Port = port;
            Connected = connected;
            InfoStatus = infoStatus;
            Version = version;
            Mode = mode;
            Role = role;
            UptimeSeconds = uptimeSeconds;
            ConnectedClients = connectedClients;
        }

        internal string Host { get; private set; }
        internal int? Port { get; private set; }
        internal bool Connected { get; private set; }
        internal string InfoStatus { get; private set; }
        internal string Version { get; private set; }
        internal string Mode { get; private set; }
        internal string Role { get; private set; }
        internal long? UptimeSeconds { get; private set; }
        internal long? ConnectedClients { get; private set; }
    }

    internal static class RedisServerInfoMapper
    {
        internal static RedisServerNodeInfo CreateNode(
            EndPoint endpoint,
            bool connected,
            IEnumerable<IGrouping<string, KeyValuePair<string, string>>> info)
        {
            RedisServerEndpoint address = MapEndpoint(endpoint);
            string version = SafeVersion(FindValue(info, "redis_version"));
            string mode = SafeValue(FindValue(info, "redis_mode"), "standalone", "cluster", "sentinel");
            string role = SafeValue(FindValue(info, "role"), "master", "replica", "slave", "sentinel");
            long? uptime = SafeNonNegativeLong(FindValue(info, "uptime_in_seconds"));
            long? clients = SafeNonNegativeLong(FindValue(info, "connected_clients"));
            bool hasInfo = version != null || mode != null || role != null ||
                uptime.HasValue || clients.HasValue;

            return new RedisServerNodeInfo(
                address.Host,
                address.Port,
                connected,
                !connected ? "not_connected" : hasInfo ? "available" : "unavailable",
                connected ? version : null,
                connected ? mode : null,
                connected ? role : null,
                connected ? uptime : null,
                connected ? clients : null);
        }

        internal static RedisServerEndpoint MapEndpoint(EndPoint endpoint)
        {
            DnsEndPoint dnsEndpoint = endpoint as DnsEndPoint;
            if (dnsEndpoint != null)
            {
                string host = SafeDnsHost(dnsEndpoint.Host);
                int? port = ValidPort(dnsEndpoint.Port);
                return new RedisServerEndpoint(host, port);
            }

            IPEndPoint ipEndpoint = endpoint as IPEndPoint;
            if (ipEndpoint != null)
            {
                return new RedisServerEndpoint(
                    ipEndpoint.Address.ToString(), ValidPort(ipEndpoint.Port));
            }

            return new RedisServerEndpoint(null, null);
        }

        private static string FindValue(
            IEnumerable<IGrouping<string, KeyValuePair<string, string>>> sections,
            string key)
        {
            if (sections == null)
                return null;

            foreach (IGrouping<string, KeyValuePair<string, string>> section in sections)
            {
                if (section == null)
                    continue;

                foreach (KeyValuePair<string, string> pair in section)
                {
                    if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                        return pair.Value;
                }
            }

            return null;
        }

        private static string SafeVersion(string value)
        {
            Version version;
            return Version.TryParse(value, out version) ? version.ToString() : null;
        }

        private static string SafeValue(string value, params string[] allowedValues)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            return allowedValues.FirstOrDefault(
                allowed => string.Equals(value, allowed, StringComparison.OrdinalIgnoreCase));
        }

        private static long? SafeNonNegativeLong(string value)
        {
            long parsed;
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) &&
                parsed >= 0
                ? (long?)parsed
                : null;
        }

        private static string SafeDnsHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return null;

            IPAddress address;
            if (IPAddress.TryParse(host, out address))
                return address.ToString();

            if (host.Length > 253 || host.IndexOfAny(new[] { '@', '/', '\\', ':', ' ' }) >= 0 ||
                Uri.CheckHostName(host) != UriHostNameType.Dns)
                return null;

            return host;
        }

        private static int? ValidPort(int port)
        {
            return port >= 1 && port <= 65535 ? (int?)port : null;
        }
    }

    internal sealed class RedisServerEndpoint
    {
        internal RedisServerEndpoint(string host, int? port)
        {
            Host = host;
            Port = port;
        }

        internal string Host { get; private set; }
        internal int? Port { get; private set; }
    }
}
