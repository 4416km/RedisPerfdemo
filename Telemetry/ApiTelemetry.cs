using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using StackExchange.Redis.Profiling;

namespace RedisPerfdemo.Telemetry
{
    internal sealed class ApiTelemetry : IDisposable
    {
        private readonly TelemetryConfiguration configuration;
        private readonly TelemetryClient client;
        private static volatile ApiTelemetry current;

        private ApiTelemetry(TelemetryConfiguration configuration)
        {
            this.configuration = configuration;
            client = new TelemetryClient(configuration);
        }

        internal static ApiTelemetry Create(string connectionString, ITelemetryChannel channel = null)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                return null;

            var configuration = new TelemetryConfiguration();
            try
            {
                if (channel != null)
                    configuration.TelemetryChannel = channel;
                configuration.ConnectionString = connectionString;
                return new ApiTelemetry(configuration);
            }
            catch
            {
                configuration.Dispose();
                throw;
            }
        }

        internal static void Initialize(string connectionString)
        {
            Initialize(connectionString, null);
        }

        internal static void Initialize(string connectionString, ITelemetryChannel channel)
        {
            try
            {
                current = Create(connectionString, channel);
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights initialization failed. Check its connection string and SDK configuration.");
            }
        }

        internal static bool IsEnabled
        {
            get { return current != null; }
        }

        internal static void Record(string operation, string method, int statusCode, double elapsedMilliseconds)
        {
            ApiTelemetry telemetry = current;
            if (telemetry != null)
                telemetry.Track(operation, method, statusCode, elapsedMilliseconds,
                    RedisRequestProfiler.GetCurrentRequestTelemetry());
        }

        internal static void RecordDependencies(IEnumerable<IProfiledCommand> commands)
        {
            RecordDependencies(commands, RedisRequestProfiler.GetCurrentRequestTelemetry());
        }

        internal static void RecordDependencies(
            IEnumerable<IProfiledCommand> commands, RequestTelemetry requestTelemetry)
        {
            ApiTelemetry telemetry = current;
            if (telemetry != null)
                telemetry.TrackDependencies(commands, requestTelemetry);
        }

        internal static void RecordSimulationOperation(
            string pattern, string operation, bool succeeded, double elapsedMilliseconds,
            string errorCategory, RequestTelemetry parentRequest)
        {
            ApiTelemetry telemetry = current;
            if (telemetry != null)
                telemetry.TrackSimulationOperation(
                    pattern, operation, succeeded, elapsedMilliseconds, errorCategory, parentRequest);
        }

        internal static RequestTelemetry CreateRequestTelemetry(string operation, string method)
        {
            string operationId = Guid.NewGuid().ToString("N");
            string requestSpanId = Guid.NewGuid().ToString("N").Substring(0, 16);
            var requestTelemetry = new RequestTelemetry
            {
                Name = method + " Redis API " + operation,
                Id = "|" + operationId + "." + requestSpanId + ".",
                Timestamp = DateTimeOffset.UtcNow,
                Url = null,
                Context = { Operation = { Id = operationId } }
            };
            requestTelemetry.Properties.Add("method", method);
            return requestTelemetry;
        }

        internal static void RecordRequest(RequestTelemetry requestTelemetry, int statusCode, TimeSpan duration)
        {
            ApiTelemetry telemetry = current;
            if (telemetry == null || requestTelemetry == null)
                return;

            requestTelemetry.ResponseCode = statusCode.ToString(CultureInfo.InvariantCulture);
            requestTelemetry.Success = statusCode >= 200 && statusCode < 400;
            requestTelemetry.Duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
            telemetry.TrackRequest(requestTelemetry);
        }

        internal void Track(string operation, string method, int statusCode, double elapsedMilliseconds)
        {
            Track(operation, method, statusCode, elapsedMilliseconds, null);
        }

        private void Track(string operation, string method, int statusCode,
            double elapsedMilliseconds, RequestTelemetry requestTelemetry)
        {
            try
            {
                string result = statusCode >= 200 && statusCode < 400 ? "success" :
                    statusCode == 400 ? "invalid_request" :
                    statusCode == 404 ? "not_found" :
                    statusCode == 409 ? "redis_rejected" :
                    statusCode == 503 ? "unavailable" :
                    statusCode >= 500 ? "server_error" : "client_error";

                var telemetry = new EventTelemetry("RedisApiExecution");
                telemetry.Properties.Add("operation", operation);
                telemetry.Properties.Add("method", method);
                telemetry.Properties.Add("result", result);
                telemetry.Metrics.Add("statusCode", statusCode);
                telemetry.Metrics.Add("durationMs", elapsedMilliseconds);
                SetRequestCorrelation(telemetry, requestTelemetry);
                client.TrackEvent(telemetry);
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights event could not be recorded.");
            }
        }

        private void TrackDependencies(
            IEnumerable<IProfiledCommand> commands, RequestTelemetry requestTelemetry)
        {
            if (commands == null)
                return;

            foreach (IProfiledCommand command in commands)
            {
                try
                {
                    client.TrackDependency(RedisDependencyTelemetryMapper.Map(command, requestTelemetry));
                }
                catch (Exception)
                {
                    Trace.TraceError("Application Insights dependency could not be recorded.");
                }
            }
        }

        private void TrackRequest(RequestTelemetry requestTelemetry)
        {
            try
            {
                client.TrackRequest(requestTelemetry);
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights request could not be recorded.");
            }
        }

        private void TrackSimulationOperation(
            string pattern, string operation, bool succeeded, double elapsedMilliseconds,
            string errorCategory, RequestTelemetry parentRequest)
        {
            try
            {
                string patternName = pattern == "string-read-write" || pattern == "hash-read-write"
                    ? pattern
                    : "other";
                string command = operation == "SET" || operation == "GET" ||
                    operation == "HSET" || operation == "HGET" ||
                    operation == "EXPIRE" || operation == "DEL"
                    ? operation : "OTHER";
                var telemetry = new EventTelemetry("RedisSimulationOperation");
                telemetry.Properties.Add("pattern", patternName);
                telemetry.Properties.Add("operation", command);
                telemetry.Properties.Add("result", succeeded ? "success" : "error");
                if (errorCategory == "redis_error" ||
                    errorCategory == "redis_write_rejected" ||
                    errorCategory == "value_mismatch" ||
                    errorCategory == "redis_expiry_rejected" ||
                    errorCategory == "redis_cleanup_expiry_rejected")
                    telemetry.Properties.Add("errorCategory", errorCategory);
                telemetry.Metrics.Add("durationMs", Math.Max(0, elapsedMilliseconds));
                SetRequestCorrelation(telemetry, parentRequest);
                client.TrackEvent(telemetry);
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights simulation event could not be recorded.");
            }
        }

        private static void SetRequestCorrelation(ITelemetry telemetry, RequestTelemetry requestTelemetry)
        {
            if (requestTelemetry == null)
                return;

            telemetry.Context.Operation.Id = requestTelemetry.Context.Operation.Id;
            telemetry.Context.Operation.ParentId = requestTelemetry.Id;
        }

        internal static void Shutdown()
        {
            ApiTelemetry telemetry = current;
            current = null;
            if (telemetry != null)
                telemetry.Dispose();
        }

        public void Dispose()
        {
            client.Flush();
            configuration.Dispose();
        }
    }

    internal static class RedisDependencyTelemetryMapper
    {
        private static readonly HashSet<string> AllowedCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "DEL", "EXISTS", "EXPIRE", "GET", "HDEL", "HGET", "HSET", "INCRBY",
            "LPOP", "LPUSH", "LRANGE", "PING", "PTTL", "RPOP", "RPUSH", "SADD",
            "SET", "SISMEMBER", "SRANDMEMBER", "SREM", "ZADD", "ZRANGE", "ZREM", "ZSCORE"
        };

        internal static DependencyTelemetry Map(IProfiledCommand command)
        {
            return Map(command, null);
        }

        internal static DependencyTelemetry Map(IProfiledCommand command, RequestTelemetry requestTelemetry)
        {
            if (command == null)
                throw new ArgumentNullException(nameof(command));

            string commandName = NormalizeCommand(command.Command);
            var dependency = new DependencyTelemetry
            {
                Type = "Redis",
                Target = "redis",
                Name = commandName,
                Data = null,
                Timestamp = command.CommandCreated,
                Duration = NonNegative(command.ElapsedTime),
                Success = null
            };
            dependency.Metrics["creationToEnqueuedMs"] = Milliseconds(command.CreationToEnqueued);
            dependency.Metrics["enqueuedToSendingMs"] = Milliseconds(command.EnqueuedToSending);
            dependency.Metrics["sentToResponseMs"] = Milliseconds(command.SentToResponse);
            dependency.Metrics["responseToCompletionMs"] = Milliseconds(command.ResponseToCompletion);
            if (requestTelemetry != null)
            {
                dependency.Context.Operation.Id = requestTelemetry.Context.Operation.Id;
                dependency.Context.Operation.ParentId = requestTelemetry.Id;
            }
            return dependency;
        }

        private static string NormalizeCommand(string command)
        {
            if (string.IsNullOrEmpty(command))
                return "OTHER";

            string normalized = command.ToUpperInvariant();
            return AllowedCommands.Contains(normalized) ? normalized : "OTHER";
        }

        private static TimeSpan NonNegative(TimeSpan value)
        {
            return value < TimeSpan.Zero ? TimeSpan.Zero : value;
        }

        private static double Milliseconds(TimeSpan value)
        {
            return Math.Max(0, value.TotalMilliseconds);
        }
    }
}
