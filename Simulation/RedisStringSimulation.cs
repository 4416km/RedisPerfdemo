using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Hosting;
using Microsoft.ApplicationInsights.DataContracts;
using RedisPerfdemo.Telemetry;
using StackExchange.Redis;

namespace RedisPerfdemo.Simulation
{
    internal interface IRedisSimulationStore
    {
        Task<bool> SetAsync(string key, string value, TimeSpan expiry);
        Task<string> GetAsync(string key);
        Task HashSetAsync(string key, string field, string value);
        Task<string> HashGetAsync(string key, string field);
        Task<bool> ExpireAsync(string key, TimeSpan expiry);
        Task<bool> DeleteAsync(string key);
    }

    internal sealed class RedisSimulationStore : IRedisSimulationStore
    {
        private readonly IDatabase database;

        internal RedisSimulationStore(IDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public async Task<bool> SetAsync(string key, string value, TimeSpan expiry)
        {
            return await database.StringSetAsync(key, value, expiry).ConfigureAwait(false);
        }

        public async Task<string> GetAsync(string key)
        {
            RedisValue value = await database.StringGetAsync(key).ConfigureAwait(false);
            return value.IsNull ? null : value.ToString();
        }

        public async Task HashSetAsync(string key, string field, string value)
        {
            await database.HashSetAsync(key, field, value).ConfigureAwait(false);
        }

        public async Task<string> HashGetAsync(string key, string field)
        {
            RedisValue value = await database.HashGetAsync(key, field).ConfigureAwait(false);
            return value.IsNull ? null : value.ToString();
        }

        public async Task<bool> ExpireAsync(string key, TimeSpan expiry)
        {
            return await database.KeyExpireAsync(key, expiry).ConfigureAwait(false);
        }

        public async Task<bool> DeleteAsync(string key)
        {
            return await database.KeyDeleteAsync(key).ConfigureAwait(false);
        }
    }

    internal sealed class RedisSimulationCoordinator
    {
        internal const int MinimumDurationSeconds = 5;
        internal const int MaximumDurationSeconds = 3600;
        internal const int MaximumOperationHistory = 128;
        private static readonly TimeSpan CycleDelay = TimeSpan.FromSeconds(1);
        internal static readonly TimeSpan CleanupKeyExpiry = TimeSpan.FromMinutes(5);

        private readonly object sync = new object();
        private readonly Func<IRedisSimulationStore> storeFactory;
        private readonly Action<Func<CancellationToken, Task>> queueBackgroundWork;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private readonly TimeSpan startCooldown;
        private RedisSimulationRun currentRun;
        private DateTimeOffset lastStartedAtUtc;
        private bool hasStarted;

        internal RedisSimulationCoordinator(
            Func<IRedisSimulationStore> storeFactory,
            Action<Func<CancellationToken, Task>> queueBackgroundWork,
            Func<TimeSpan, CancellationToken, Task> delay,
            TimeSpan startCooldown)
        {
            this.storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
            this.queueBackgroundWork = queueBackgroundWork ?? throw new ArgumentNullException(nameof(queueBackgroundWork));
            this.delay = delay ?? throw new ArgumentNullException(nameof(delay));
            if (startCooldown < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(startCooldown));
            this.startCooldown = startCooldown;
        }

        internal RedisSimulationSnapshot Start(
            string pattern, int durationSeconds, RequestTelemetry parentRequest = null)
        {
            if (!RedisSimulationRun.IsSupportedPattern(pattern))
                throw new ArgumentException("The selected simulation pattern is not supported.", nameof(pattern));
            if (durationSeconds < MinimumDurationSeconds || durationSeconds > MaximumDurationSeconds)
                throw new ArgumentOutOfRangeException(nameof(durationSeconds),
                    "Duration must be between " + MinimumDurationSeconds + " and " + MaximumDurationSeconds + " seconds.");

            lock (sync)
            {
                if (currentRun != null && currentRun.IsActive)
                    throw new SimulationAlreadyRunningException();

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (hasStarted && now - lastStartedAtUtc < startCooldown)
                    throw new SimulationRateLimitException();

                var run = new RedisSimulationRun(pattern, durationSeconds, parentRequest);
                RedisSimulationRun previousRun = currentRun;
                DateTimeOffset previousStart = lastStartedAtUtc;
                bool previousHasStarted = hasStarted;
                currentRun = run;
                lastStartedAtUtc = now;
                hasStarted = true;
                try
                {
                    queueBackgroundWork(hostingToken => ExecuteAsync(run, hostingToken));
                }
                catch
                {
                    currentRun = previousRun;
                    lastStartedAtUtc = previousStart;
                    hasStarted = previousHasStarted;
                    throw;
                }

                return run.GetSnapshot();
            }
        }

        internal RedisSimulationSnapshot Get(Guid id)
        {
            lock (sync)
            {
                return currentRun != null && currentRun.Id == id ? currentRun.GetSnapshot() : null;
            }
        }

        internal RedisSimulationSnapshot Stop(Guid id)
        {
            RedisSimulationRun run;
            lock (sync)
            {
                run = currentRun != null && currentRun.Id == id ? currentRun : null;
            }

            if (run == null)
                return null;

            run.RequestStop();
            return run.GetSnapshot();
        }

        internal void StopAll()
        {
            RedisSimulationRun run;
            lock (sync)
            {
                run = currentRun;
            }

            if (run != null)
                run.RequestStop();
        }

        private async Task ExecuteAsync(RedisSimulationRun run, CancellationToken hostingToken)
        {
            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                hostingToken, run.CancellationToken))
            {
                CancellationToken token = cancellation.Token;
                IRedisSimulationStore store = null;
                bool failed = false;
                bool stopped = false;
                bool writeAttempted = false;
                bool hashExpirySet = false;
                try
                {
                    try
                    {
                        store = storeFactory();
                    }
                    catch (Exception)
                    {
                        Record(run, run.Pattern == RedisSimulationRun.StringPatternName ? "SET" : "HSET",
                            false, 0, "redis_error");
                        throw;
                    }

                    int cycleCount = 0;
                    while (!token.IsCancellationRequested &&
                        run.Elapsed < TimeSpan.FromSeconds(run.DurationSeconds) &&
                        cycleCount < run.MaximumCycles)
                    {
                        cycleCount++;
                        if (run.Pattern == RedisSimulationRun.StringPatternName)
                        {
                            await ExecuteOperation(run, "SET",
                                () =>
                                {
                                    writeAttempted = true;
                                    return store.SetAsync(run.RedisKey, run.Value, run.KeyExpiry);
                                },
                                stored => stored, "redis_write_rejected", token).ConfigureAwait(false);

                            if (token.IsCancellationRequested)
                                break;

                            await ExecuteOperation(run, "GET",
                                () => store.GetAsync(run.RedisKey),
                                value => string.Equals(value, run.Value, StringComparison.Ordinal),
                                "value_mismatch", token).ConfigureAwait(false);
                        }
                        else
                        {
                            await ExecuteOperation(run, "HSET",
                                () =>
                                {
                                    writeAttempted = true;
                                    return store.HashSetAsync(run.RedisKey, run.Field, run.Value);
                                },
                                "redis_error", token).ConfigureAwait(false);

                            if (!hashExpirySet)
                            {
                                bool expirySet = await ExecuteOperation(run, "EXPIRE",
                                    () => store.ExpireAsync(run.RedisKey, run.KeyExpiry),
                                    expired => expired, "redis_expiry_rejected", CancellationToken.None).ConfigureAwait(false);
                                if (!expirySet)
                                    throw new InvalidOperationException("Simulation key expiry could not be set.");
                                hashExpirySet = true;
                            }

                            if (token.IsCancellationRequested)
                                break;

                            await ExecuteOperation(run, "HGET",
                                () => store.HashGetAsync(run.RedisKey, run.Field),
                                value => string.Equals(value, run.Value, StringComparison.Ordinal),
                                "value_mismatch", token).ConfigureAwait(false);
                        }

                        if (token.IsCancellationRequested ||
                            run.Elapsed >= TimeSpan.FromSeconds(run.DurationSeconds))
                            break;

                        await delay(CycleDelay, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    stopped = true;
                }
                catch (Exception)
                {
                    failed = true;
                }
                finally
                {
                    if (store != null && run.Pattern == RedisSimulationRun.HashPatternName &&
                        writeAttempted && !hashExpirySet)
                    {
                        try
                        {
                            bool expirySet = await ExecuteOperation(run, "EXPIRE",
                                () => store.ExpireAsync(run.RedisKey, run.KeyExpiry),
                                expired => expired, "redis_expiry_rejected", CancellationToken.None).ConfigureAwait(false);
                            if (!expirySet)
                                failed = true;
                        }
                        catch (Exception)
                        {
                            failed = true;
                        }
                    }

                    if (store != null && writeAttempted)
                    {
                        try
                        {
                            await ExecuteOperation(run, "EXPIRE",
                                () => store.ExpireAsync(run.RedisKey, CleanupKeyExpiry),
                                expired => expired, "redis_cleanup_expiry_rejected", CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            failed = true;
                        }
                    }

                    if (store != null)
                    {
                        try
                        {
                            await ExecuteOperation(run, "DEL",
                                () => store.DeleteAsync(run.RedisKey),
                                deleted => true, "redis_error", CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            failed = true;
                        }
                    }

                    run.Complete(failed, stopped || token.IsCancellationRequested);
                }
            }
        }

        private static Task<bool> ExecuteOperation(
            RedisSimulationRun run,
            string operation,
            Func<Task> execute,
            string failureCategory,
            CancellationToken cancellationToken)
        {
            return ExecuteOperation(run, operation, async () =>
            {
                await execute().ConfigureAwait(false);
                return true;
            }, succeeded => succeeded, failureCategory, cancellationToken);
        }

        private static async Task<bool> ExecuteOperation<T>(
            RedisSimulationRun run,
            string operation,
            Func<Task<T>> execute,
            Func<T, bool> isSuccess,
            string failureCategory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopwatch = Stopwatch.StartNew();
            try
            {
                T result = await execute().ConfigureAwait(false);
                bool succeeded = isSuccess(result);
                stopwatch.Stop();
                Record(run, operation, succeeded, stopwatch.Elapsed.TotalMilliseconds,
                    succeeded ? null : failureCategory);
                return succeeded;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                stopwatch.Stop();
                Record(run, operation, false, stopwatch.Elapsed.TotalMilliseconds, "redis_error");
                throw;
            }
        }

        private static void Record(
            RedisSimulationRun run, string operation, bool succeeded, double elapsedMilliseconds, string errorCategory)
        {
            run.RecordOperation(operation, succeeded, elapsedMilliseconds, errorCategory);
            ApiTelemetry.RecordSimulationOperation(
                run.Pattern, operation, succeeded, elapsedMilliseconds, errorCategory, run.ParentRequest);
        }
    }

    internal sealed class RedisSimulationRun
    {
        internal const string StringPatternName = "string-read-write";
        internal const string HashPatternName = "hash-read-write";
        private const string KeyPrefix = "redisperfdemo:simulation:";
        private readonly object sync = new object();
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly List<RedisSimulationOperation> operations = new List<RedisSimulationOperation>();
        private int sequence;
        private int successCount;
        private int failureCount;
        private string status = "running";
        private DateTimeOffset? completedAtUtc;

        internal RedisSimulationRun(string pattern, int durationSeconds, RequestTelemetry parentRequest)
        {
            Id = Guid.NewGuid();
            Pattern = pattern;
            DurationSeconds = durationSeconds;
            MaximumCycles = durationSeconds;
            KeyExpiry = TimeSpan.FromSeconds(durationSeconds) + RedisSimulationCoordinator.CleanupKeyExpiry;
            ParentRequest = parentRequest;
            RedisKey = KeyPrefix + Guid.NewGuid().ToString("N");
            Field = "field-" + Guid.NewGuid().ToString("N");
            Value = "simulation-" + Guid.NewGuid().ToString("N");
            StartedAtUtc = DateTimeOffset.UtcNow;
        }

        internal Guid Id { get; private set; }
        internal string Pattern { get; private set; }
        internal int DurationSeconds { get; private set; }
        internal int MaximumCycles { get; private set; }
        internal TimeSpan KeyExpiry { get; private set; }
        internal RequestTelemetry ParentRequest { get; private set; }
        internal string RedisKey { get; private set; }
        internal string Field { get; private set; }
        internal string Value { get; private set; }
        internal CancellationToken CancellationToken { get { return cancellation.Token; } }
        internal TimeSpan Elapsed { get { return stopwatch.Elapsed; } }
        internal DateTimeOffset StartedAtUtc { get; private set; }

        internal static bool IsSupportedPattern(string pattern)
        {
            return string.Equals(pattern, StringPatternName, StringComparison.Ordinal) ||
                string.Equals(pattern, HashPatternName, StringComparison.Ordinal);
        }

        internal bool IsActive
        {
            get
            {
                lock (sync)
                    return status == "running" || status == "stopping";
            }
        }

        internal RedisSimulationSnapshot GetSnapshot()
        {
            lock (sync)
            {
                return new RedisSimulationSnapshot
                {
                    Id = Id,
                    Pattern = Pattern,
                    Status = status,
                    DurationSeconds = DurationSeconds,
                    ElapsedSeconds = stopwatch.Elapsed.TotalSeconds,
                    TotalOperations = sequence,
                    SuccessCount = successCount,
                    FailureCount = failureCount,
                    StartedAtUtc = StartedAtUtc,
                    CompletedAtUtc = completedAtUtc,
                    Operations = operations.ToArray()
                };
            }
        }

        internal void RecordOperation(
            string operation, bool succeeded, double responseTimeMs, string errorCategory)
        {
            lock (sync)
            {
                sequence++;
                if (succeeded)
                    successCount++;
                else
                    failureCount++;

                operations.Add(new RedisSimulationOperation
                {
                    Sequence = sequence,
                    Operation = operation,
                    Result = succeeded ? "success" : "error",
                    ResponseTimeMs = Math.Max(0, responseTimeMs),
                    ErrorCategory = errorCategory,
                    CompletedAtUtc = DateTimeOffset.UtcNow
                });

                if (operations.Count > RedisSimulationCoordinator.MaximumOperationHistory)
                    operations.RemoveAt(0);
            }
        }

        internal bool RequestStop()
        {
            lock (sync)
            {
                if (status != "running")
                    return false;

                status = "stopping";
                cancellation.Cancel();
                return true;
            }
        }

        internal void Complete(bool failed, bool stopped)
        {
            lock (sync)
            {
                if (status == "completed" || status == "stopped" || status == "failed")
                    return;

                status = failed ? "failed" : stopped ? "stopped" : "completed";
                completedAtUtc = DateTimeOffset.UtcNow;
                stopwatch.Stop();
                cancellation.Dispose();
            }
        }
    }

    public sealed class RedisSimulationSnapshot
    {
        public Guid Id { get; set; }
        public string Pattern { get; set; }
        public string Status { get; set; }
        public int DurationSeconds { get; set; }
        public double ElapsedSeconds { get; set; }
        public int TotalOperations { get; set; }
        public int SuccessCount { get; set; }
        public int FailureCount { get; set; }
        public DateTimeOffset StartedAtUtc { get; set; }
        public DateTimeOffset? CompletedAtUtc { get; set; }
        public IList<RedisSimulationOperation> Operations { get; set; }
    }

    public sealed class RedisSimulationOperation
    {
        public int Sequence { get; set; }
        public string Operation { get; set; }
        public string Result { get; set; }
        public double ResponseTimeMs { get; set; }
        public string ErrorCategory { get; set; }
        public DateTimeOffset CompletedAtUtc { get; set; }
    }

    internal sealed class SimulationAlreadyRunningException : InvalidOperationException
    {
        internal SimulationAlreadyRunningException() : base("A simulation is already running.") { }
    }

    internal sealed class SimulationRateLimitException : InvalidOperationException
    {
        internal SimulationRateLimitException() : base("Wait before starting another simulation.") { }
    }

    internal static class RedisSimulationManager
    {
        private static readonly object SyncRoot = new object();
        private static RedisSimulationCoordinator coordinator;

        internal static void Initialize()
        {
            lock (SyncRoot)
            {
                if (coordinator == null)
                {
                    coordinator = new RedisSimulationCoordinator(
                        () => new RedisSimulationStore(RedisConnectionProvider.GetDatabase()),
                        work => HostingEnvironment.QueueBackgroundWorkItem(work),
                        (duration, token) => Task.Delay(duration, token),
                        TimeSpan.FromSeconds(5));
                }
            }
        }

        internal static RedisSimulationSnapshot Start(string pattern, int durationSeconds)
        {
            return GetCoordinator().Start(
                pattern, durationSeconds, RedisRequestProfiler.GetCurrentRequestTelemetry());
        }

        internal static RedisSimulationSnapshot Get(Guid id)
        {
            return GetCoordinator().Get(id);
        }

        internal static RedisSimulationSnapshot Stop(Guid id)
        {
            return GetCoordinator().Stop(id);
        }

        internal static void Shutdown()
        {
            RedisSimulationCoordinator value;
            lock (SyncRoot)
            {
                value = coordinator;
                coordinator = null;
            }

            if (value != null)
                value.StopAll();
        }

        private static RedisSimulationCoordinator GetCoordinator()
        {
            lock (SyncRoot)
            {
                if (coordinator == null)
                    throw new InvalidOperationException("Redis simulation is not available.");
                return coordinator;
            }
        }
    }
}
