using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace RedisPerfdemo.Telemetry
{
    internal sealed class ApiTelemetry : IDisposable
    {
        private readonly TelemetryConfiguration configuration;
        private readonly TelemetryClient client;
        private static ApiTelemetry current;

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
            try
            {
                current = Create(connectionString);
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights initialization failed. Check its connection string and SDK configuration.");
            }
        }

        internal static void Record(string operation, string method, int statusCode, double elapsedMilliseconds)
        {
            ApiTelemetry telemetry = current;
            if (telemetry != null)
                telemetry.Track(operation, method, statusCode, elapsedMilliseconds);
        }

        internal void Track(string operation, string method, int statusCode, double elapsedMilliseconds)
        {
            try
            {
                string result = statusCode >= 200 && statusCode < 400 ? "success" :
                    statusCode == 400 ? "invalid_request" :
                    statusCode == 404 ? "not_found" :
                    statusCode == 409 ? "redis_rejected" :
                    statusCode == 503 ? "unavailable" :
                    statusCode >= 500 ? "server_error" : "client_error";

                client.TrackEvent("RedisApiExecution", new Dictionary<string, string>
                {
                    { "operation", operation },
                    { "method", method },
                    { "result", result }
                }, new Dictionary<string, double>
                {
                    { "statusCode", statusCode },
                    { "durationMs", elapsedMilliseconds }
                });
            }
            catch (Exception)
            {
                Trace.TraceError("Application Insights event could not be recorded.");
            }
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
}
