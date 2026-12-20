using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Configuration;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Newtonsoft.Json;
using RedisPerfdemo.Telemetry;

namespace RedisPerfdemo.TelemetryTests
{
    internal static class Program
    {
        private const string Secret = "sensitive-key-value-token";
        private const string ConnectionString = "InstrumentationKey=00000000-0000-0000-0000-000000000001";

        private static void Main()
        {
            try
            {
                Run().GetAwaiter().GetResult();
                VerifyAzureCacheOptions();
                Console.WriteLine("Application Insights and secure Redis configuration tests passed.");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Test failure type: " + ex.GetType().FullName);
                Console.WriteLine("Test failure message: " + ex.Message);
                Console.WriteLine(ex.StackTrace);
                Environment.ExitCode = 1;
            }
        }

        private static void VerifyAzureCacheOptions()
        {
            const string host = "sample.redis.cache.windows.net";
            const string password = "test-access-key-never-log";
            var options = RedisConnectionProvider.CreateAzureCacheOptions(host, password);
            Check(options.Ssl, "Azure Cache mode must enable TLS.");
            Check(options.SslHost == host, "TLS must validate against the configured cache host.");
            var endpoint = options.EndPoints.Single() as System.Net.DnsEndPoint;
            Check(endpoint != null && endpoint.Port == 6380 && endpoint.Host == host,
                "Azure Cache must use its DNS host and TLS port 6380.");
            Check(options.Password == password, "Azure Cache access key was not applied.");
            // TLS protocol selection and certificate validation are left to StackExchange.Redis/.NET defaults.

            ExpectConfigurationError(() => RedisConnectionProvider.CreateAzureCacheOptions(host, null));
            ExpectConfigurationError(() => RedisConnectionProvider.CreateAzureCacheOptions("redis://sample", password));
            ExpectConfigurationError(() => RedisConnectionProvider.CreateAzureCacheOptions(host + ":6379", password));
            ExpectConfigurationError(() => RedisConnectionProvider.CreateAzureCacheOptions("127.0.0.1", password));
        }

        private static void ExpectConfigurationError(Action action)
        {
            try { action(); }
            catch (ConfigurationErrorsException) { return; }
            throw new Exception("Invalid Azure Cache configuration must be rejected before connecting.");
        }

        private static async Task Run()
        {
            var channel = new MemoryChannel();
            Check(ApiTelemetry.Create(null, channel) == null, "Missing connection string must disable telemetry.");
            Check(ApiTelemetry.Create(" ", channel) == null, "Empty connection string must disable telemetry.");
            Check(channel.Items.Count == 0, "Disabled telemetry sent an event.");

            using (ApiTelemetry telemetry = ApiTelemetry.Create(ConnectionString, channel))
            {
                var handler = new ApiTelemetryHandler(telemetry.Track) { InnerHandler = new Responder() };
                using (var invoker = new HttpMessageInvoker(handler))
                {
                    await Send(invoker, HttpMethod.Get, "strings", HttpStatusCode.OK);
                    await Send(invoker, HttpMethod.Post, "lists/pop", HttpStatusCode.NotFound);
                    await Send(invoker, HttpMethod.Put, "strings", HttpStatusCode.BadRequest);
                    await Send(invoker, HttpMethod.Get, "hashes", HttpStatusCode.Conflict);
                    await Send(invoker, HttpMethod.Get, "ping", HttpStatusCode.ServiceUnavailable);
                    await Send(invoker, new HttpMethod(Secret), Secret, HttpStatusCode.MethodNotAllowed);
                    int count = channel.Items.Count;
                    using (var nonApi = new HttpRequestMessage(HttpMethod.Get, "http://localhost/"))
                    {
                        nonApi.Properties["test-status"] = HttpStatusCode.OK;
                        nonApi.Properties["test-throws"] = false;
                        await invoker.SendAsync(nonApi, CancellationToken.None);
                    }
                    Check(channel.Items.Count == count, "Non-API request was recorded.");
                    try
                    {
                        await Send(invoker, HttpMethod.Get, "sets", HttpStatusCode.InternalServerError, true);
                        throw new Exception("Expected handler exception.");
                    }
                    catch (InvalidOperationException) { }
                }

                EventTelemetry[] events = channel.Items.Cast<EventTelemetry>().ToArray();
                Check(events.Length == 7, "Unexpected event count.");
                Verify(events[0], "strings", "GET", "success", 200);
                Verify(events[1], "lists/pop", "POST", "not_found", 404);
                Verify(events[2], "strings", "PUT", "invalid_request", 400);
                Verify(events[3], "hashes", "GET", "redis_rejected", 409);
                Verify(events[4], "ping", "GET", "unavailable", 503);
                Verify(events[5], "unmatched", "OTHER", "client_error", 405);
                Verify(events[6], "sets", "GET", "server_error", 500);
                string serialized = JsonConvert.SerializeObject(events);
                Check(!serialized.Contains(Secret), "Sensitive request/exception data leaked into telemetry.");
                Check(!serialized.Contains("localhost"), "Request URL leaked into telemetry.");
            }
        }

        private static async Task Send(HttpMessageInvoker invoker, HttpMethod method, string route, HttpStatusCode status, bool throws = false)
        {
            using (var request = new HttpRequestMessage(method, "http://localhost/api/redis/" + route + "?key=" + Secret))
            {
                request.Headers.Add("X-Secret", Secret);
                request.Content = new StringContent(Secret);
                request.Properties["test-status"] = status;
                request.Properties["test-throws"] = throws;
                using (HttpResponseMessage response = await invoker.SendAsync(request, CancellationToken.None))
                    Check(response.StatusCode == status, "Unexpected response.");
            }
        }

        private static void Verify(EventTelemetry item, string operation, string method, string result, int status)
        {
            Check(item.Name == "RedisApiExecution", "Unexpected telemetry event.");
            Check(item.Properties.Count == 3 && item.Properties["operation"] == operation &&
                item.Properties["method"] == method && item.Properties["result"] == result, "Invalid telemetry properties.");
            Check(item.Metrics.Count == 2 && item.Metrics["statusCode"] == status &&
                item.Metrics["durationMs"] >= 0, "Invalid telemetry metrics.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private sealed class Responder : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if ((bool)request.Properties["test-throws"])
                    throw new InvalidOperationException(Secret);
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)request.Properties["test-status"]));
            }
        }

        private sealed class MemoryChannel : ITelemetryChannel
        {
            internal readonly List<ITelemetry> Items = new List<ITelemetry>();
            public bool? DeveloperMode { get; set; }
            public string EndpointAddress { get; set; }
            public void Send(ITelemetry item) { Items.Add(item); }
            public void Flush() { }
            public void Dispose() { }
        }
    }
}
