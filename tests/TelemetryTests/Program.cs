using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Configuration;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Newtonsoft.Json;
using RedisPerfdemo.Telemetry;
using StackExchange.Redis;
using StackExchange.Redis.Profiling;
using System.Web;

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
                VerifyRedisDependencyTelemetry();
                VerifyRequestProfilingAsync().GetAwaiter().GetResult();
                VerifyRedisConnectionSettings();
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

        private static void VerifyRedisDependencyTelemetry()
        {
            var dependency = RedisDependencyTelemetryMapper.Map(new FakeProfiledCommand(
                "get", DateTime.UtcNow, TimeSpan.FromMilliseconds(9),
                TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2),
                TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(2)));
            Check(dependency.Type == "Redis" && dependency.Target == "redis" &&
                dependency.Name == "GET", "Redis dependency identity was not normalized.");
            Check(dependency.Duration == TimeSpan.FromMilliseconds(9), "Total command timing was not mapped.");
            Check(dependency.Metrics.Count == 4 &&
                dependency.Metrics["creationToEnqueuedMs"] == 1 &&
                dependency.Metrics["enqueuedToSendingMs"] == 2 &&
                dependency.Metrics["sentToResponseMs"] == 4 &&
                dependency.Metrics["responseToCompletionMs"] == 2,
                "Redis command timing breakdown was not mapped.");
            Check(dependency.Data == null && dependency.Success == null,
                "Redis dependency must not include statement data or inferred success.");

            var unknown = RedisDependencyTelemetryMapper.Map(new FakeProfiledCommand(
                Secret, DateTime.UtcNow, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero));
            string serialized = JsonConvert.SerializeObject(new[] { dependency, unknown });
            Check(unknown.Name == "OTHER" && !serialized.Contains(Secret),
                "Unknown command or private Redis data leaked into dependency telemetry.");
        }

        private static async Task VerifyRequestProfilingAsync()
        {
            var channel = new MemoryChannel();
            HttpContext disabledContext = CreateContext("http://localhost/api/redis/strings");
            RedisRequestProfiler.Begin(disabledContext);
            Check(RedisRequestProfiler.GetCurrentSession(disabledContext) == null,
                "Missing Application Insights configuration must disable Redis profiling.");

            ApiTelemetry.Initialize(ConnectionString, channel);
            try
            {
                Check(RedisRequestProfiler.GetCurrentSession(null) == null,
                    "Non-HTTP operations must not receive a profiling session.");
                Check(RedisRequestProfiler.GetCurrentSession(CreateContext("http://localhost/")) == null,
                    "Non-Redis routes must not receive a profiling session.");

                var capped = new RedisRequestProfiler.RequestProfile("strings", "GET");
                for (int i = 0; i < RedisRequestProfiler.MaxCommandsPerRequest; i++)
                    Check(capped.TryGetSession() != null, "Profiling stopped before the per-request cap.");
                Check(capped.TryGetSession() == null, "Profiling exceeded the per-request cap.");
                capped.Finish();
                Check(capped.TryGetSession() == null, "Closed profiling session was reused.");

                RequestTelemetry[] requests = await Task.WhenAll(
                    VerifyAsyncRequestProfile("strings", "GET"),
                    VerifyAsyncRequestProfile("hashes", "HGET"));
                VerifyCorrelatedTelemetry(channel.Items.ToArray(), requests);
                Check(!JsonConvert.SerializeObject(channel.Items
                    .Where(item => item is EventTelemetry || item is DependencyTelemetry)).Contains(Secret),
                    "Redis endpoint or command data leaked into dependency telemetry.");
            }
            finally
            {
                ApiTelemetry.Shutdown();
            }
        }

        private static async Task<RequestTelemetry> VerifyAsyncRequestProfile(string route, string command)
        {
            HttpContext context = CreateContext("http://localhost/api/redis/" + route);
            RedisRequestProfiler.Begin(context);
            ProfilingSession session = RedisRequestProfiler.GetCurrentSession();
            Check(session != null, "Profiler callback did not resolve the current request session.");
            RequestTelemetry requestTelemetry = RedisRequestProfiler.GetCurrentRequestTelemetry();
            Check(requestTelemetry != null, "Request telemetry context was not created.");
            ApiTelemetry.Record(route, "GET", 200, 2);
            await Task.Yield();
            Check(RedisRequestProfiler.GetCurrentSession() == session,
                "Profiler callback did not preserve the request session across async flow.");
            Check(RedisRequestProfiler.GetCurrentRequestTelemetry() == requestTelemetry,
                "Request telemetry context did not preserve async request isolation.");
            ApiTelemetry.RecordDependencies(new[]
            {
                new FakeProfiledCommand(command, DateTime.UtcNow, TimeSpan.FromMilliseconds(9),
                    TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2),
                    TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(2))
            });
            RedisRequestProfiler.Finish(context);
            RedisRequestProfiler.Finish(context);
            Check(RedisRequestProfiler.GetCurrentSession() == null,
                "Profiler callback did not clear the completed request session.");
            Check(RedisRequestProfiler.GetCurrentRequestTelemetry() == null,
                "Request telemetry context was not cleared after request completion.");
            return requestTelemetry;
        }

        private static void VerifyCorrelatedTelemetry(ITelemetry[] items, RequestTelemetry[] requests)
        {
            RequestTelemetry[] recordedRequests = items.OfType<RequestTelemetry>().ToArray();
            EventTelemetry[] events = items.OfType<EventTelemetry>().ToArray();
            DependencyTelemetry[] dependencies = items.OfType<DependencyTelemetry>().ToArray();
            Check(recordedRequests.Length == requests.Length && events.Length == 2 && dependencies.Length == 2,
                "Each API request must emit a request, custom event, and Redis dependency; actual counts: " +
                recordedRequests.Length + ", " + events.Length + ", " + dependencies.Length + ".");
            Check(requests[0].Context.Operation.Id != requests[1].Context.Operation.Id &&
                requests[0].Id != requests[1].Id, "Concurrent API requests reused correlation IDs.");

            foreach (RequestTelemetry request in requests)
            {
                const string requestNamePrefix = "GET Redis API ";
                string route = request.Name.Substring(requestNamePrefix.Length);
                Check(request.Name.StartsWith(requestNamePrefix, StringComparison.Ordinal) &&
                    request.Properties["method"] == "GET" && request.Url == null &&
                    request.ResponseCode == "200" && (route == "strings" || route == "hashes"),
                    "Request telemetry must use safe request fields and omit the URL.");
                Check(recordedRequests.Contains(request),
                    "The request telemetry used as the dependency parent was not sent.");

                EventTelemetry eventTelemetry = events.Single(item => item.Properties["operation"] == route);
                DependencyTelemetry dependency = dependencies.Single(item =>
                    item.Name == (route == "strings" ? "GET" : "HGET"));
                VerifyParent(eventTelemetry, request);
                VerifyParent(dependency, request);
            }
        }

        private static void VerifyParent(ITelemetry child, RequestTelemetry request)
        {
            Check(child.Context.Operation.Id == request.Context.Operation.Id &&
                child.Context.Operation.ParentId == request.Id,
                "Telemetry item was not correlated to its own API request.");
        }

        private static HttpContext CreateContext(string url)
        {
            return new HttpContext(new HttpRequest("", url, ""), new HttpResponse(TextWriter.Null));
        }

        private static void VerifyRedisConnectionSettings()
        {
            const string localConnectionString = "localhost:6379,abortConnect=False";
            const string azureConnectionString =
                "sample.redis.cache.windows.net:6380,password=test-access-key-never-log,ssl=True,abortConnect=False,connectRetry=3";
            Check(RedisConnectionProvider.ResolveConnectionString(
                "remote:6380,ssl=True", localConnectionString) == "remote:6380,ssl=True",
                "RedisConnectionString environment variable must take precedence.");
            Check(RedisConnectionProvider.ResolveConnectionString(
                " ", localConnectionString) == localConnectionString,
                "RedisConnectionString app setting must be the environment fallback.");

            ExpectConfigurationError(() => RedisConnectionProvider.ResolveConnectionString(null, null));
            ExpectConfigurationError(() => RedisConnectionProvider.ResolveConnectionString(" ", " "));

            var localOptions = ConfigurationOptions.Parse(localConnectionString);
            Check(!localOptions.Ssl && !localOptions.AbortOnConnectFail,
                "Local standard connection string was not parsed correctly.");
            var localEndpoint = localOptions.EndPoints.Single() as DnsEndPoint;
            Check(localEndpoint != null && localEndpoint.Host == "localhost" && localEndpoint.Port == 6379,
                "Local standard connection string has the wrong endpoint.");

            var azureOptions = ConfigurationOptions.Parse(azureConnectionString);
            Check(azureOptions.Ssl && !azureOptions.AbortOnConnectFail && azureOptions.ConnectRetry == 3,
                "Azure Cache connection string must preserve TLS and connection retry behavior.");
            var azureEndpoint = azureOptions.EndPoints.Single() as DnsEndPoint;
            Check(azureEndpoint != null && azureEndpoint.Host == "sample.redis.cache.windows.net" &&
                azureEndpoint.Port == 6380,
                "Azure Cache standard connection string has the wrong endpoint.");
            Check(azureOptions.Password == "test-access-key-never-log",
                "Azure Cache access key was not parsed from the standard connection string.");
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

        private sealed class FakeProfiledCommand : IProfiledCommand
        {
            internal FakeProfiledCommand(string command, DateTime created, TimeSpan elapsed,
                TimeSpan createdToQueue, TimeSpan queuedToSending, TimeSpan sentToResponse,
                TimeSpan responseToCompletion)
            {
                Command = command;
                CommandCreated = created;
                ElapsedTime = elapsed;
                CreationToEnqueued = createdToQueue;
                EnqueuedToSending = queuedToSending;
                SentToResponse = sentToResponse;
                ResponseToCompletion = responseToCompletion;
            }

            public EndPoint EndPoint { get { return new DnsEndPoint(Secret, 6380); } }
            public int Db { get { return 0; } }
            public string Command { get; private set; }
            public CommandFlags Flags { get { return CommandFlags.None; } }
            public DateTime CommandCreated { get; private set; }
            public TimeSpan CreationToEnqueued { get; private set; }
            public TimeSpan EnqueuedToSending { get; private set; }
            public TimeSpan SentToResponse { get; private set; }
            public TimeSpan ResponseToCompletion { get; private set; }
            public TimeSpan ElapsedTime { get; private set; }
            public IProfiledCommand RetransmissionOf { get { return null; } }
            public RetransmissionReasonType? RetransmissionReason { get { return null; } }
        }

        private sealed class MemoryChannel : ITelemetryChannel
        {
            internal readonly ConcurrentQueue<ITelemetry> Items = new ConcurrentQueue<ITelemetry>();
            public bool? DeveloperMode { get; set; }
            public string EndpointAddress { get; set; }
            public void Send(ITelemetry item) { Items.Enqueue(item); }
            public void Flush() { }
            public void Dispose() { }
        }
    }
}
