using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace RedisPerfdemo.Telemetry
{
    internal sealed class ApiTelemetryHandler : DelegatingHandler
    {
        private static readonly HashSet<string> Routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ping", "keys", "keys/exists", "keys/expiry", "keys/ttl",
            "strings", "strings/increment", "hashes", "lists", "lists/push", "lists/pop",
            "sets", "sets/contains", "sets/sample", "sorted-sets", "sorted-sets/score",
            "simulation/start", "server-info"
        };
        private readonly Action<string, string, int, double> record;

        internal ApiTelemetryHandler() : this(ApiTelemetry.Record) { }

        internal ApiTelemetryHandler(Action<string, string, int, double> record)
        {
            this.record = record ?? throw new ArgumentNullException(nameof(record));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string operation = Operation(request);
            if (operation == null)
                return await base.SendAsync(request, cancellationToken);

            string method = NormalizeMethod(request.Method.Method);
            Stopwatch stopwatch = Stopwatch.StartNew();
            int statusCode = 500;
            try
            {
                HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
                statusCode = (int)response.StatusCode;
                return response;
            }
            finally
            {
                stopwatch.Stop();
                record(operation, method, statusCode, stopwatch.Elapsed.TotalMilliseconds);
            }
        }

        private static string Operation(HttpRequestMessage request)
        {
            string appPath = HttpContext.Current == null ? "/" : HttpContext.Current.Request.ApplicationPath;
            return Operation(request.RequestUri.AbsolutePath, appPath);
        }

        internal static string Operation(string requestPath, string appPath)
        {
            if (string.IsNullOrEmpty(requestPath))
                return null;

            string path = requestPath;
            if (string.IsNullOrEmpty(appPath))
                appPath = "/";
            if (appPath != "/" && path.StartsWith(appPath + "/", StringComparison.OrdinalIgnoreCase))
                path = path.Substring(appPath.Length);
            const string prefix = "/api/redis";
            if (!path.Equals(prefix, StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                return null;
            string route = path.Substring(prefix.Length).Trim('/');
            if (route.StartsWith("simulation/runs/", StringComparison.OrdinalIgnoreCase))
            {
                string[] segments = route.Split('/');
                Guid runId;
                if (segments.Length == 3 && Guid.TryParse(segments[2], out runId))
                    return null;
                if (segments.Length == 4 && Guid.TryParse(segments[2], out runId) &&
                    string.Equals(segments[3], "stop", StringComparison.OrdinalIgnoreCase))
                    return "simulation/stop";
                return "unmatched";
            }
            return Routes.Contains(route) ? route.ToLowerInvariant() : "unmatched";
        }

        internal static bool IsRedisOperation(string operation)
        {
            return operation != null && !string.Equals(operation, "unmatched", StringComparison.Ordinal);
        }

        internal static string NormalizeMethod(string method)
        {
            switch (method.ToUpperInvariant())
            {
                case "GET": return "GET";
                case "POST": return "POST";
                case "PUT": return "PUT";
                case "DELETE": return "DELETE";
                default: return "OTHER";
            }
        }
    }
}
