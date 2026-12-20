using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Web;
using Microsoft.ApplicationInsights.DataContracts;
using StackExchange.Redis.Profiling;

namespace RedisPerfdemo.Telemetry
{
    internal static class RedisRequestProfiler
    {
        private const string ContextItemKey = "RedisPerfdemo.RedisRequestProfiler";
        internal const int MaxCommandsPerRequest = 64;
        private static readonly AsyncLocal<RequestProfile> CurrentProfile = new AsyncLocal<RequestProfile>();

        internal static void Begin(HttpContext context)
        {
            if (context == null || !ApiTelemetry.IsEnabled)
                return;

            string operation = ApiTelemetryHandler.Operation(
                context.Request.Path, context.Request.ApplicationPath);
            if (!ApiTelemetryHandler.IsRedisOperation(operation))
                return;

            var profile = new RequestProfile(
                operation, ApiTelemetryHandler.NormalizeMethod(context.Request.HttpMethod));
            context.Items[ContextItemKey] = profile;
            CurrentProfile.Value = profile;
        }

        internal static ProfilingSession GetCurrentSession()
        {
            RequestProfile profile = CurrentProfile.Value;
            if (profile != null)
                return profile.TryGetSession();

            return GetCurrentSession(HttpContext.Current);
        }

        internal static ProfilingSession GetCurrentSession(HttpContext context)
        {
            if (context == null)
                return null;

            var profile = context.Items[ContextItemKey] as RequestProfile;
            return profile == null ? null : profile.TryGetSession();
        }

        internal static RequestTelemetry GetCurrentRequestTelemetry()
        {
            RequestProfile profile = CurrentProfile.Value;
            if (profile != null)
                return profile.RequestTelemetry;

            return GetCurrentRequestTelemetry(HttpContext.Current);
        }

        private static RequestTelemetry GetCurrentRequestTelemetry(HttpContext context)
        {
            if (context == null)
                return null;

            var profile = context.Items[ContextItemKey] as RequestProfile;
            return profile == null ? null : profile.RequestTelemetry;
        }

        internal static void Finish(HttpContext context)
        {
            if (context == null)
                return;

            var profile = context.Items[ContextItemKey] as RequestProfile;
            if (profile == null)
                return;

            IList<StackExchange.Redis.Profiling.IProfiledCommand> commands;
            if (!profile.TryFinish(out commands))
                return;

            try
            {
                ApiTelemetry.RecordDependencies(commands, profile.RequestTelemetry);
                ApiTelemetry.RecordRequest(
                    profile.RequestTelemetry, context.Response.StatusCode, profile.Duration);
            }
            catch (Exception)
            {
                System.Diagnostics.Trace.TraceError("Redis request profiling could not be completed.");
            }
            finally
            {
                if (ReferenceEquals(CurrentProfile.Value, profile))
                    CurrentProfile.Value = null;
            }
        }

        internal sealed class RequestProfile
        {
            private readonly object sync = new object();
            private readonly ProfilingSession session = new ProfilingSession();
            private readonly Stopwatch stopwatch = Stopwatch.StartNew();
            private int callbackCount;
            private bool closed;

            internal RequestProfile(string operation, string method)
            {
                RequestTelemetry = ApiTelemetry.CreateRequestTelemetry(operation, method);
            }

            internal RequestTelemetry RequestTelemetry { get; private set; }

            internal TimeSpan Duration
            {
                get { return stopwatch.Elapsed; }
            }

            internal ProfilingSession TryGetSession()
            {
                lock (sync)
                {
                    if (closed || callbackCount >= MaxCommandsPerRequest)
                        return null;

                    callbackCount++;
                    return session;
                }
            }

            internal IList<StackExchange.Redis.Profiling.IProfiledCommand> Finish()
            {
                IList<StackExchange.Redis.Profiling.IProfiledCommand> commands;
                TryFinish(out commands);
                return commands;
            }

            internal bool TryFinish(out IList<StackExchange.Redis.Profiling.IProfiledCommand> commands)
            {
                lock (sync)
                {
                    if (closed)
                    {
                        commands = new List<StackExchange.Redis.Profiling.IProfiledCommand>();
                        return false;
                    }

                    closed = true;
                    stopwatch.Stop();
                }

                commands = session.FinishProfiling().Take(MaxCommandsPerRequest).ToList();
                return true;
            }
        }
    }
}
