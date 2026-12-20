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
using RedisPerfdemo.Controllers;
using RedisPerfdemo.Telemetry;
using RedisPerfdemo.Simulation;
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
                VerifySimulationTelemetryRoutes();
                VerifyRedisStringSimulationAsync().GetAwaiter().GetResult();
                VerifyRedisHashSimulationAsync().GetAwaiter().GetResult();
                VerifyRedisConnectionSettings();
                VerifyRedisServerInfoSafety();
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

        private static async Task VerifyRedisStringSimulationAsync()
        {
            var channel = new MemoryChannel();
            ApiTelemetry.Initialize(ConnectionString, channel);
            try
            {
                var store = new FakeSimulationStore();
                RedisSimulationCoordinator coordinator = null;
                Func<CancellationToken, Task> queuedWork = null;
                Guid runId = Guid.Empty;
                coordinator = new RedisSimulationCoordinator(
                    () => store,
                    work => queuedWork = work,
                    async (duration, token) =>
                    {
                        coordinator.Stop(runId);
                        await Task.Yield();
                    },
                    TimeSpan.FromSeconds(5));

                RequestTelemetry parent = ApiTelemetry.CreateRequestTelemetry("simulation/start", "POST");
                RedisSimulationSnapshot started = coordinator.Start(
                    RedisSimulationRun.StringPatternName, 5, parent);
                runId = started.Id;
                Check(started.Status == "running", "Simulation did not start in the running state.");
                try
                {
                    coordinator.Start(RedisSimulationRun.StringPatternName, 5);
                    throw new Exception("A second concurrent simulation was accepted.");
                }
                catch (SimulationAlreadyRunningException) { }
                ExpectArgumentError(() => coordinator.Start("unsupported", 5));
                ExpectArgumentError(() => coordinator.Start(RedisSimulationRun.StringPatternName, 4));

                await queuedWork(CancellationToken.None);
                RedisSimulationSnapshot stopped = coordinator.Get(runId);
                Check(stopped.Status == "stopped" && stopped.TotalOperations == 4 &&
                    stopped.SuccessCount == 4 && stopped.FailureCount == 0,
                    "Simulation did not complete SET/GET/expiry/DEL cleanup after stop.");
                Check(string.Join(",", store.Operations) == "SET,GET,EXPIRE,DEL" &&
                    store.StringExpiry == TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(5) &&
                    store.ExpiryValues.Last() == TimeSpan.FromMinutes(5),
                    "Simulation issued unexpected Redis operations.");
                try
                {
                    coordinator.Start(RedisSimulationRun.StringPatternName, 5);
                    throw new Exception("Simulation start cooldown was not enforced.");
                }
                catch (SimulationRateLimitException) { }

                var events = channel.Items.OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation").ToArray();
                Check(events.Length == 4, "Each Redis simulation operation must emit one event.");
                string[] expectedStringOperations = { "SET", "GET", "EXPIRE", "DEL" };
                for (int i = 0; i < events.Length; i++)
                {
                    Check(events[i].Properties["pattern"] == "string-read-write" &&
                        events[i].Properties["operation"] == expectedStringOperations[i] &&
                        events[i].Properties["result"] == "success" &&
                        events[i].Metrics.ContainsKey("durationMs") &&
                        events[i].Context.Operation.Id == parent.Context.Operation.Id &&
                        events[i].Context.Operation.ParentId == parent.Id,
                        "Simulation telemetry fields or request correlation were incorrect.");
                }

                var failingStore = new FakeSimulationStore { SetResult = false, ReadValue = "different-private-value" };
                RedisSimulationCoordinator failingCoordinator = null;
                Func<CancellationToken, Task> failingWork = null;
                Guid failingRunId = Guid.Empty;
                failingCoordinator = new RedisSimulationCoordinator(
                    () => failingStore,
                    work => failingWork = work,
                    async (duration, token) =>
                    {
                        failingCoordinator.Stop(failingRunId);
                        await Task.Yield();
                    },
                    TimeSpan.Zero);
                RedisSimulationSnapshot failingRun = failingCoordinator.Start(RedisSimulationRun.StringPatternName, 5);
                failingRunId = failingRun.Id;
                await failingWork(CancellationToken.None);
                RedisSimulationSnapshot failedOperations = failingCoordinator.Get(failingRunId);
                Check(failedOperations.FailureCount == 2 &&
                    failedOperations.Operations[0].ErrorCategory == "redis_write_rejected" &&
                    failedOperations.Operations[1].ErrorCategory == "value_mismatch",
                    "Simulation operation failures were not captured safely.");
                EventTelemetry[] allEvents = channel.Items.OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation").ToArray();
                Check(allEvents.Length == 8 &&
                    allEvents.Count(item => item.Properties["result"] == "error") == 2 &&
                    allEvents.Any(item => item.Properties.ContainsKey("errorCategory") &&
                        item.Properties["errorCategory"] == "redis_write_rejected") &&
                    allEvents.Any(item => item.Properties.ContainsKey("errorCategory") &&
                        item.Properties["errorCategory"] == "value_mismatch"),
                    "Simulation failure telemetry did not contain safe error classifications.");
                string serialized = JsonConvert.SerializeObject(allEvents);
                Check(!serialized.Contains(store.Key) && !serialized.Contains(store.Value) &&
                    !store.Key.EndsWith(stopped.Id.ToString("N"), StringComparison.Ordinal) &&
                    !serialized.Contains(failingStore.Key) && !serialized.Contains(failingStore.Value) &&
                    !serialized.Contains(failingStore.ReadValue) && !serialized.Contains(Secret),
                    "Redis simulation key, value, or secret leaked into telemetry.");

                var boundedRun = new RedisSimulationRun(RedisSimulationRun.StringPatternName, 5, null);
                for (int i = 0; i < RedisSimulationCoordinator.MaximumOperationHistory + 5; i++)
                    boundedRun.RecordOperation("GET", true, i, null);
                RedisSimulationSnapshot boundedSnapshot = boundedRun.GetSnapshot();
                Check(boundedSnapshot.Operations.Count == RedisSimulationCoordinator.MaximumOperationHistory &&
                    boundedSnapshot.Operations[0].Sequence == 6 &&
                    boundedSnapshot.TotalOperations == RedisSimulationCoordinator.MaximumOperationHistory + 5,
                    "Simulation operation history was not bounded.");
                boundedRun.RequestStop();
                boundedRun.Complete(false, true);

                var maximumRun = new RedisSimulationRun(
                    RedisSimulationRun.StringPatternName, RedisSimulationCoordinator.MaximumDurationSeconds, null);
                Check(RedisSimulationCoordinator.MaximumDurationSeconds == 3600 &&
                    maximumRun.MaximumCycles == 3600 &&
                    maximumRun.KeyExpiry == TimeSpan.FromMinutes(65),
                    "Maximum run duration, cycle bound, and key expiry do not align.");
                maximumRun.RequestStop();
                maximumRun.Complete(false, true);

                var boundaryStore = new FakeSimulationStore();
                RedisSimulationCoordinator boundaryCoordinator = null;
                Func<CancellationToken, Task> boundaryWork = null;
                boundaryCoordinator = new RedisSimulationCoordinator(
                    () => boundaryStore,
                    work => boundaryWork = work,
                    (duration, token) => Task.Delay(duration, token),
                    TimeSpan.Zero);
                RedisSimulationSnapshot maximumDuration =
                    boundaryCoordinator.Start(RedisSimulationRun.StringPatternName, 3600);
                Check(maximumDuration.DurationSeconds == 3600, "Maximum supported duration was rejected.");
                ExpectArgumentError(() => boundaryCoordinator.Start(RedisSimulationRun.StringPatternName, 3601));
                boundaryCoordinator.Stop(maximumDuration.Id);
                await boundaryWork(CancellationToken.None);
                Check(boundaryCoordinator.Get(maximumDuration.Id).Status == "stopped" &&
                    boundaryStore.Operations.SequenceEqual(new[] { "DEL" }),
                    "Stopped simulation did not clean up without starting a Redis cycle.");
            }
            finally
            {
                ApiTelemetry.Shutdown();
            }
        }

        private static async Task VerifyRedisHashSimulationAsync()
        {
            var channel = new MemoryChannel();
            ApiTelemetry.Initialize(ConnectionString, channel);
            try
            {
                var store = new FakeSimulationStore();
                RedisSimulationCoordinator coordinator = null;
                Func<CancellationToken, Task> queuedWork = null;
                Guid runId = Guid.Empty;
                coordinator = new RedisSimulationCoordinator(
                    () => store,
                    work => queuedWork = work,
                    async (duration, token) =>
                    {
                        coordinator.Stop(runId);
                        await Task.Yield();
                    },
                    TimeSpan.Zero);
                RequestTelemetry parent = ApiTelemetry.CreateRequestTelemetry("simulation/start", "POST");
                RedisSimulationSnapshot started = coordinator.Start(
                    RedisSimulationRun.HashPatternName, 5, parent);
                runId = started.Id;
                Check(started.Pattern == RedisSimulationRun.HashPatternName,
                    "Hash simulation did not retain its selected pattern.");

                await queuedWork(CancellationToken.None);
                RedisSimulationSnapshot result = coordinator.Get(runId);
                Check(result.Status == "stopped" && result.SuccessCount == 5 &&
                    result.FailureCount == 0 &&
                    store.Operations.SequenceEqual(new[] { "HSET", "EXPIRE", "HGET", "EXPIRE", "DEL" }),
                    "Hash simulation did not perform HSET/EXPIRE/HGET and cleanup.");
                Check(store.Key.StartsWith("redisperfdemo:simulation:", StringComparison.Ordinal) &&
                    store.Field.StartsWith("field-", StringComparison.Ordinal) &&
                    store.Value.StartsWith("simulation-", StringComparison.Ordinal) &&
                    store.ExpiryValues.First() == TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(5) &&
                    store.ExpiryValues.Last() == TimeSpan.FromMinutes(5),
                    "Hash simulation did not use duration-aware and cleanup TTLs.");
                EventTelemetry[] events = channel.Items.OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation").ToArray();
                Check(events.Length == 5, "Each Hash Redis operation must emit one event.");
                string[] expectedOperations = { "HSET", "EXPIRE", "HGET", "EXPIRE", "DEL" };
                for (int i = 0; i < events.Length; i++)
                {
                    Check(events[i].Properties["pattern"] == RedisSimulationRun.HashPatternName &&
                        events[i].Properties["operation"] == expectedOperations[i] &&
                        events[i].Properties["result"] == "success" &&
                        events[i].Context.Operation.Id == parent.Context.Operation.Id &&
                        events[i].Context.Operation.ParentId == parent.Id,
                        "Hash operation telemetry was incorrect or not correlated to its request.");
                }

                var maximumStore = new FakeSimulationStore();
                RedisSimulationCoordinator maximumCoordinator = null;
                Func<CancellationToken, Task> maximumWork = null;
                maximumCoordinator = new RedisSimulationCoordinator(
                    () => maximumStore,
                    work => maximumWork = work,
                    (duration, token) => Task.CompletedTask,
                    TimeSpan.Zero);
                int eventsBeforeMaximumRun = channel.Items.Count;
                RedisSimulationSnapshot maximumStarted = maximumCoordinator.Start(
                    RedisSimulationRun.HashPatternName, RedisSimulationCoordinator.MaximumDurationSeconds);
                await maximumWork(CancellationToken.None);
                RedisSimulationSnapshot maximumResult = maximumCoordinator.Get(maximumStarted.Id);
                EventTelemetry[] maximumEvents = channel.Items.ToArray().Skip(eventsBeforeMaximumRun)
                    .OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation").ToArray();
                Check(maximumResult.Status == "completed" &&
                    maximumResult.TotalOperations == 7203 &&
                    maximumResult.Operations.Count == RedisSimulationCoordinator.MaximumOperationHistory &&
                    maximumResult.SuccessCount == 7203 && maximumResult.FailureCount == 0 &&
                    maximumEvents.Length == 7203 &&
                    maximumEvents.Count(item => item.Properties["operation"] == "HSET") == 3600 &&
                    maximumEvents.Count(item => item.Properties["operation"] == "HGET") == 3600 &&
                    maximumEvents.Count(item => item.Properties["operation"] == "EXPIRE") == 2 &&
                    maximumEvents.Count(item => item.Properties["operation"] == "DEL") == 1 &&
                    maximumStore.ExpiryValues.First() == TimeSpan.FromMinutes(65) &&
                    maximumStore.ExpiryValues.Last() == TimeSpan.FromMinutes(5),
                    "Maximum-duration Hash simulation exceeded its cycle, history, telemetry, or TTL bounds.");

                string privateSnapshot = JsonConvert.SerializeObject(result);
                string privateTelemetry = JsonConvert.SerializeObject(events);
                Check(!privateSnapshot.Contains(store.Key) && !privateSnapshot.Contains(store.Field) &&
                    !privateSnapshot.Contains(store.Value) &&
                    !store.Key.EndsWith(started.Id.ToString("N"), StringComparison.Ordinal) &&
                    !privateTelemetry.Contains(store.Key) && !privateTelemetry.Contains(store.Field) &&
                    !privateTelemetry.Contains(store.Value) && !privateTelemetry.Contains(Secret),
                    "Hash key, field, value, or exception data leaked into results or telemetry.");

                var stopDuringHashStore = new FakeSimulationStore();
                RedisSimulationCoordinator stopDuringHashCoordinator = null;
                Func<CancellationToken, Task> stopDuringHashWork = null;
                Guid stopDuringHashId = Guid.Empty;
                stopDuringHashCoordinator = new RedisSimulationCoordinator(
                    () => stopDuringHashStore,
                    work => stopDuringHashWork = work,
                    (duration, token) => Task.Delay(duration, token),
                    TimeSpan.Zero);
                stopDuringHashStore.HashSetCompleted = () => stopDuringHashCoordinator.Stop(stopDuringHashId);
                RedisSimulationSnapshot stopDuringHashRun = stopDuringHashCoordinator.Start(
                    RedisSimulationRun.HashPatternName, 5);
                stopDuringHashId = stopDuringHashRun.Id;
                await stopDuringHashWork(CancellationToken.None);
                RedisSimulationSnapshot stoppedDuringHash = stopDuringHashCoordinator.Get(stopDuringHashId);
                Check(stoppedDuringHash.Status == "stopped" &&
                    stopDuringHashStore.Operations.SequenceEqual(new[] { "HSET", "EXPIRE", "EXPIRE", "DEL" }) &&
                    stopDuringHashStore.ExpiryValues.Last() == TimeSpan.FromMinutes(5),
                    "Stopping during HSET skipped TTL application or key cleanup.");

                var mismatchStore = new FakeSimulationStore { ReadValue = "private-hash-mismatch" };
                int priorEventCount = channel.Items.Count;
                RedisSimulationCoordinator mismatchCoordinator = null;
                Func<CancellationToken, Task> mismatchWork = null;
                Guid mismatchRunId = Guid.Empty;
                mismatchCoordinator = new RedisSimulationCoordinator(
                    () => mismatchStore,
                    work => mismatchWork = work,
                    async (duration, token) =>
                    {
                        mismatchCoordinator.Stop(mismatchRunId);
                        await Task.Yield();
                    },
                    TimeSpan.Zero);
                RedisSimulationSnapshot mismatchRun = mismatchCoordinator.Start(
                    RedisSimulationRun.HashPatternName, 5);
                mismatchRunId = mismatchRun.Id;
                await mismatchWork(CancellationToken.None);
                RedisSimulationSnapshot mismatch = mismatchCoordinator.Get(mismatchRunId);
                Check(mismatch.FailureCount == 1 &&
                    mismatch.Operations[2].Operation == "HGET" &&
                    mismatch.Operations[2].ErrorCategory == "value_mismatch",
                    "Hash read mismatch was not reported.");
                EventTelemetry[] mismatchEvents = channel.Items.ToArray().Skip(priorEventCount)
                    .OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation" &&
                        item.Context.Operation.ParentId == null).ToArray();
                Check(mismatchEvents.Length == 5 &&
                    mismatchEvents[2].Properties["operation"] == "HGET" &&
                    mismatchEvents[2].Properties["result"] == "error" &&
                    mismatchEvents[2].Properties["errorCategory"] == "value_mismatch",
                    "Hash read mismatch telemetry did not use a fixed error category.");

                var expiryFailureStore = new FakeSimulationStore { ExpireResult = false };
                RedisSimulationCoordinator expiryFailureCoordinator = null;
                Func<CancellationToken, Task> expiryFailureWork = null;
                expiryFailureCoordinator = new RedisSimulationCoordinator(
                    () => expiryFailureStore,
                    work => expiryFailureWork = work,
                    (duration, token) => Task.Delay(duration, token),
                    TimeSpan.Zero);
                RedisSimulationSnapshot expiryFailureRun = expiryFailureCoordinator.Start(
                    RedisSimulationRun.HashPatternName, 5);
                await expiryFailureWork(CancellationToken.None);
                RedisSimulationSnapshot expiryFailure = expiryFailureCoordinator.Get(expiryFailureRun.Id);
                Check(expiryFailure.Status == "failed" && expiryFailure.FailureCount == 3 &&
                    expiryFailure.Operations[1].Operation == "EXPIRE" &&
                    expiryFailure.Operations[1].ErrorCategory == "redis_expiry_rejected" &&
                    expiryFailureStore.Operations.SequenceEqual(new[] { "HSET", "EXPIRE", "EXPIRE", "EXPIRE", "DEL" }) &&
                    expiryFailureStore.ExpiryValues.Last() == TimeSpan.FromMinutes(5),
                    "Hash simulation did not retry expiry or key cleanup after expiry rejection.");
                EventTelemetry[] expiryEvents = channel.Items.OfType<EventTelemetry>()
                    .Where(item => item.Name == "RedisSimulationOperation")
                    .ToArray();
                Check(expiryEvents.Any(item => item.Properties["pattern"] == RedisSimulationRun.HashPatternName &&
                    item.Properties["operation"] == "EXPIRE" &&
                    item.Properties.ContainsKey("errorCategory") &&
                    item.Properties["errorCategory"] == "redis_expiry_rejected"),
                    "Hash expiry failure telemetry was not categorized safely.");
                string allPrivateTelemetry = JsonConvert.SerializeObject(expiryEvents);
                Check(!allPrivateTelemetry.Contains(mismatchStore.Key) &&
                    !allPrivateTelemetry.Contains(mismatchStore.Field) &&
                    !allPrivateTelemetry.Contains(mismatchStore.Value) &&
                    !allPrivateTelemetry.Contains(mismatchStore.ReadValue) &&
                    !allPrivateTelemetry.Contains(expiryFailureStore.Key) &&
                    !allPrivateTelemetry.Contains(expiryFailureStore.Field) &&
                    !allPrivateTelemetry.Contains(expiryFailureStore.Value) &&
                    !allPrivateTelemetry.Contains(Secret),
                    "Hash simulation telemetry leaked private data after failure.");
            }
            finally
            {
                ApiTelemetry.Shutdown();
            }
        }

        private static void VerifySimulationTelemetryRoutes()
        {
            string id = Guid.NewGuid().ToString();
            Check(ApiTelemetryHandler.Operation("/api/redis/server-info", "/") == "server-info",
                "Redis server information route was not recognized for telemetry.");
            Check(ApiTelemetryHandler.Operation("/api/redis/simulation/start", "/") == "simulation/start",
                "Simulation start route was not recognized for telemetry.");
            Check(ApiTelemetryHandler.Operation("/api/redis/simulation/runs/" + id, "/") == null,
                "Simulation status polling should not produce high-volume API telemetry.");
            Check(ApiTelemetryHandler.Operation("/api/redis/simulation/runs/" + id + "/stop", "/") == "simulation/stop",
                "Simulation stop route was not recognized for telemetry.");
        }

        private static void ExpectArgumentError(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new Exception("Invalid simulation input was accepted.");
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
            Check(!localOptions.AllowAdmin,
                "The local connection configuration must not enable Redis admin commands by default.");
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

        private static void VerifyRedisServerInfoSafety()
        {
            var values = new[]
            {
                new KeyValuePair<string, string>("redis_version", "7.2.4"),
                new KeyValuePair<string, string>("redis_mode", "cluster"),
                new KeyValuePair<string, string>("role", "master"),
                new KeyValuePair<string, string>("uptime_in_seconds", "12345"),
                new KeyValuePair<string, string>("connected_clients", "17"),
                new KeyValuePair<string, string>("requirepass", Secret),
                new KeyValuePair<string, string>("config_file", Secret)
            };
            var info = values.GroupBy(value => "Server").ToArray();
            RedisServerNodeInfo node = RedisServerInfoMapper.CreateNode(
                new DnsEndPoint("redis.example.test", 6380), true, info);
            Check(node.Host == "redis.example.test" && node.Port == 6380 && node.Connected &&
                node.InfoStatus == "available" && node.Version == "7.2.4" &&
                node.Mode == "cluster" && node.Role == "master" &&
                node.UptimeSeconds == 12345 && node.ConnectedClients == 17,
                "Redis server information allowlist did not map valid fields.");

            var snapshot = new RedisServerInfoSnapshot("connected", true, new List<RedisServerNodeInfo> { node });
            string response = JsonConvert.SerializeObject(RedisServerInfoController.ToResponse(snapshot));
            Check(response.Contains("redis.example.test") && response.Contains("6380") &&
                response.Contains("7.2.4") && response.Contains("cluster") &&
                response.Contains("\"tlsEnabled\":true") &&
                !response.Contains(Secret) && !response.Contains("requirepass") &&
                !response.Contains("config_file") && !response.Contains("password"),
                "Redis server information response exposed an unapproved field or secret.");

            RedisServerEndpoint unsafeEndpoint = RedisServerInfoMapper.MapEndpoint(
                new DnsEndPoint(Secret + "@redis.example.test", 6380));
            Check(unsafeEndpoint.Host == null && unsafeEndpoint.Port == 6380,
                "Unsafe endpoint text was not removed.");
            RedisServerEndpoint ipEndpoint = RedisServerInfoMapper.MapEndpoint(
                new DnsEndPoint("127.0.0.1", 6379));
            Check(ipEndpoint.Host == "127.0.0.1" && ipEndpoint.Port == 6379,
                "Numeric IP endpoint was not normalized safely.");

            RedisServerNodeInfo invalidValues = RedisServerInfoMapper.CreateNode(
                new IPEndPoint(IPAddress.Loopback, 6379), true,
                new[]
                {
                    new KeyValuePair<string, string>("redis_version", Secret),
                    new KeyValuePair<string, string>("redis_mode", Secret),
                    new KeyValuePair<string, string>("role", Secret),
                    new KeyValuePair<string, string>("uptime_in_seconds", Secret),
                    new KeyValuePair<string, string>("connected_clients", Secret)
                }.GroupBy(value => "Server"));
            string invalidResponse = JsonConvert.SerializeObject(RedisServerInfoController.ToResponse(
                new RedisServerInfoSnapshot("connected", false,
                    new List<RedisServerNodeInfo> { invalidValues })));
            Check(invalidValues.InfoStatus == "unavailable" &&
                !invalidResponse.Contains(Secret),
                "Invalid Redis INFO values were returned.");

            RedisServerNodeInfo disconnected = RedisServerInfoMapper.CreateNode(
                new DnsEndPoint("redis.example.test", 6380), false, info);
            Check(disconnected.InfoStatus == "not_connected" && disconnected.Version == null &&
                disconnected.ConnectedClients == null,
                "Disconnected servers exposed INFO values.");

            RedisServerNodeInfo unavailableInfo = RedisServerInfoMapper.CreateNode(
                new DnsEndPoint("redis.example.test", 6380), true, null);
            Check(unavailableInfo.Connected && unavailableInfo.InfoStatus == "unavailable" &&
                unavailableInfo.Host == "redis.example.test" && unavailableInfo.Port == 6380 &&
                unavailableInfo.Version == null,
                "INFO-unavailable state did not preserve safe connection details.");

            var unavailable = RedisServerInfoController.CreateUnavailableResponse();
            string unavailableBody = unavailable.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable &&
                unavailableBody.Contains("\"connectionStatus\":\"unavailable\"") &&
                !unavailableBody.Contains(Secret) &&
                !unavailableBody.Contains("password") &&
                !unavailableBody.Contains("ConfigurationOptions"),
                "Redis server information failure response was not explicit and secret-safe.");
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

        private sealed class FakeSimulationStore : IRedisSimulationStore
        {
            internal readonly List<string> Operations = new List<string>();
            internal readonly List<TimeSpan> ExpiryValues = new List<TimeSpan>();
            internal string Key;
            internal string Field;
            internal string Value;
            internal bool SetResult = true;
            internal string ReadValue;
            internal bool ExpireResult = true;
            internal TimeSpan StringExpiry;
            internal Action HashSetCompleted;

            public Task<bool> SetAsync(string key, string value, TimeSpan expiry)
            {
                Operations.Add("SET");
                Key = key;
                Value = value;
                StringExpiry = expiry;
                Check(key.StartsWith("redisperfdemo:simulation:", StringComparison.Ordinal) &&
                    value.StartsWith("simulation-", StringComparison.Ordinal) && expiry > TimeSpan.Zero,
                    "Simulation did not use an isolated expiring key and value.");
                return Task.FromResult(SetResult);
            }

            public Task<string> GetAsync(string key)
            {
                Operations.Add("GET");
                Check(key == Key, "Simulation GET used a different key.");
                return Task.FromResult(ReadValue ?? Value);
            }

            public Task HashSetAsync(string key, string field, string value)
            {
                Operations.Add("HSET");
                Key = key;
                Field = field;
                Value = value;
                Check(key.StartsWith("redisperfdemo:simulation:", StringComparison.Ordinal) &&
                    field.StartsWith("field-", StringComparison.Ordinal) &&
                    value.StartsWith("simulation-", StringComparison.Ordinal),
                    "Hash simulation did not use isolated key, field and value.");
                if (HashSetCompleted != null)
                    HashSetCompleted();
                return Task.CompletedTask;
            }

            public Task<string> HashGetAsync(string key, string field)
            {
                Operations.Add("HGET");
                Check(key == Key && field == Field, "Simulation HGET did not use its isolated key and field.");
                return Task.FromResult(ReadValue ?? Value);
            }

            public Task<bool> ExpireAsync(string key, TimeSpan expiry)
            {
                Operations.Add("EXPIRE");
                Check(key == Key, "Hash TTL was applied to a different key.");
                ExpiryValues.Add(expiry);
                return Task.FromResult(ExpireResult);
            }

            public Task<bool> DeleteAsync(string key)
            {
                Operations.Add("DEL");
                if (Key == null)
                    Key = key;
                Check(key == Key, "Simulation cleanup used a different key.");
                return Task.FromResult(true);
            }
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
