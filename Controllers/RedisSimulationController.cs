using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Web.Http;
using RedisPerfdemo.Simulation;

namespace RedisPerfdemo.Controllers
{
    [RoutePrefix("api/redis/simulation")]
    public sealed class RedisSimulationController : ApiController
    {
        [HttpPost, Route("start")]
        public IHttpActionResult Start(RedisSimulationStartRequest request)
        {
            if (!ModelState.IsValid || request == null)
                return BadRequest("A valid simulation request is required.");

            try
            {
                return Ok(ToResponse(RedisSimulationManager.Start(request.Pattern, request.DurationSeconds)));
            }
            catch (SimulationAlreadyRunningException)
            {
                return Conflict();
            }
            catch (SimulationRateLimitException)
            {
                return Content((HttpStatusCode)429, new { error = "Wait before starting another simulation." });
            }
            catch (ArgumentException)
            {
                return BadRequest("Select string-read-write or hash-read-write; durationSeconds must be between 5 and 3600.");
            }
            catch (Exception ex)
            {
                Trace.TraceError("Redis simulation could not be started. ExceptionType={0}", ex.GetType().FullName);
                return Content(HttpStatusCode.ServiceUnavailable,
                    new { error = "Redis simulation could not be started. Check application configuration." });
            }
        }

        [HttpGet, Route("runs/{id:guid}")]
        public IHttpActionResult Get(Guid id)
        {
            RedisSimulationSnapshot snapshot = RedisSimulationManager.Get(id);
            return snapshot == null ? (IHttpActionResult)NotFound() : Ok(ToResponse(snapshot));
        }

        [HttpPost, Route("runs/{id:guid}/stop")]
        public IHttpActionResult Stop(Guid id)
        {
            RedisSimulationSnapshot snapshot = RedisSimulationManager.Stop(id);
            return snapshot == null ? (IHttpActionResult)NotFound() : Ok(ToResponse(snapshot));
        }

        private static object ToResponse(RedisSimulationSnapshot snapshot)
        {
            return new
            {
                id = snapshot.Id,
                pattern = snapshot.Pattern,
                status = snapshot.Status,
                durationSeconds = snapshot.DurationSeconds,
                elapsedSeconds = snapshot.ElapsedSeconds,
                totalOperations = snapshot.TotalOperations,
                successCount = snapshot.SuccessCount,
                failureCount = snapshot.FailureCount,
                startedAtUtc = snapshot.StartedAtUtc,
                completedAtUtc = snapshot.CompletedAtUtc,
                operations = snapshot.Operations.Select(operation => new
                {
                    sequence = operation.Sequence,
                    operation = operation.Operation,
                    result = operation.Result,
                    responseTimeMs = operation.ResponseTimeMs,
                    errorCategory = operation.ErrorCategory,
                    completedAtUtc = operation.CompletedAtUtc
                })
            };
        }
    }

    public sealed class RedisSimulationStartRequest
    {
        public string Pattern { get; set; }
        public int DurationSeconds { get; set; }
    }
}
