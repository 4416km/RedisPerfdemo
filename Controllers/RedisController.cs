using System;
using System.Diagnostics;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using StackExchange.Redis;

namespace RedisPerfdemo.Controllers
{
    [RoutePrefix("api/redis")]
    public class RedisController : ApiController
    {
        private const int MaxValueLength = 65536;
        private const int MaxExpirySeconds = 31536000;
        private const int MaxRangeLength = 1000;

        [HttpGet, Route("ping")]
        public Task<IHttpActionResult> Ping()
        {
            return Execute(async db => Ok(new { milliseconds = (await db.PingAsync()).TotalMilliseconds }));
        }

        [HttpGet, Route("keys/exists")]
        public Task<IHttpActionResult> KeyExists(string key = null)
        {
            return Execute(async db => Ok(new { exists = await db.KeyExistsAsync(Required(key, "key", 1024)) }));
        }

        [HttpDelete, Route("keys")]
        public Task<IHttpActionResult> DeleteKey(string key = null)
        {
            return Execute(async db => Ok(new { deleted = await db.KeyDeleteAsync(Required(key, "key", 1024)) }));
        }

        [HttpPut, Route("keys/expiry")]
        public Task<IHttpActionResult> ExpireKey(ExpiryRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                TimeSpan expiry = Expiry(request.Seconds);
                return Ok(new { updated = await db.KeyExpireAsync(key, expiry) });
            });
        }

        [HttpGet, Route("keys/ttl")]
        public Task<IHttpActionResult> KeyTtl(string key = null)
        {
            return Execute(async db =>
            {
                long milliseconds = (long)await db.ExecuteAsync("PTTL", Required(key, "key", 1024));
                return Ok(new { milliseconds });
            });
        }

        [HttpGet, Route("strings")]
        public Task<IHttpActionResult> GetString(string key = null)
        {
            return Execute(async db => ValueResult(await db.StringGetAsync(Required(key, "key", 1024))));
        }

        [HttpPut, Route("strings")]
        public Task<IHttpActionResult> SetString(StringRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                string value = Value(request.Value, "value");
                TimeSpan? expiry = request.ExpirySeconds.HasValue ? Expiry(request.ExpirySeconds.Value) : (TimeSpan?)null;
                return Ok(new { stored = await db.StringSetAsync(key, value, expiry) });
            });
        }

        [HttpPost, Route("strings/increment")]
        public Task<IHttpActionResult> IncrementString(IncrementRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                if (!request.Amount.HasValue) throw new ArgumentException("amount is required.");
                return Ok(new { value = await db.StringIncrementAsync(key, request.Amount.Value) });
            });
        }

        [HttpGet, Route("hashes")]
        public Task<IHttpActionResult> GetHash(string key = null, string field = null)
        {
            return Execute(async db => ValueResult(await db.HashGetAsync(
                Required(key, "key", 1024), Required(field, "field", 1024))));
        }

        [HttpPut, Route("hashes")]
        public Task<IHttpActionResult> SetHash(HashRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                bool added = await db.HashSetAsync(Required(request.Key, "key", 1024),
                    Required(request.Field, "field", 1024), Value(request.Value, "value"));
                return Ok(new { added });
            });
        }

        [HttpDelete, Route("hashes")]
        public Task<IHttpActionResult> DeleteHashField(string key = null, string field = null)
        {
            return Execute(async db => Ok(new { deleted = await db.HashDeleteAsync(
                Required(key, "key", 1024), Required(field, "field", 1024)) }));
        }

        [HttpPost, Route("lists/push")]
        public Task<IHttpActionResult> PushList(ListPushRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                string value = Value(request.Value, "value");
                bool left = Side(request.Side);
                long length = left ? await db.ListLeftPushAsync(key, value) : await db.ListRightPushAsync(key, value);
                return Ok(new { length });
            });
        }

        [HttpPost, Route("lists/pop")]
        public Task<IHttpActionResult> PopList(ListPopRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                bool left = Side(request.Side);
                return ValueResult(left ? await db.ListLeftPopAsync(key) : await db.ListRightPopAsync(key));
            });
        }

        [HttpGet, Route("lists")]
        public Task<IHttpActionResult> GetList(string key = null, long start = 0, long stop = 99)
        {
            return Execute(async db =>
            {
                string validKey = Required(key, "key", 1024);
                Range(start, stop);
                RedisValue[] values = await db.ListRangeAsync(validKey, start, stop);
                return Ok(new { values = Array.ConvertAll(values, value => value.ToString()) });
            });
        }

        [HttpPut, Route("sets")]
        public Task<IHttpActionResult> AddSetMember(MemberRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                return Ok(new { added = await db.SetAddAsync(Required(request.Key, "key", 1024), Value(request.Member, "member")) });
            });
        }

        [HttpDelete, Route("sets")]
        public Task<IHttpActionResult> RemoveSetMember(string key = null, string member = null)
        {
            return Execute(async db => Ok(new { removed = await db.SetRemoveAsync(
                Required(key, "key", 1024), Value(member, "member")) }));
        }

        [HttpGet, Route("sets/contains")]
        public Task<IHttpActionResult> SetContains(string key = null, string member = null)
        {
            return Execute(async db => Ok(new { contains = await db.SetContainsAsync(
                Required(key, "key", 1024), Value(member, "member")) }));
        }

        [HttpGet, Route("sets/sample")]
        public Task<IHttpActionResult> SampleSet(string key = null, int count = 10)
        {
            return Execute(async db =>
            {
                string validKey = Required(key, "key", 1024);
                if (count < 1 || count > MaxRangeLength)
                    throw new ArgumentException("count must be between 1 and " + MaxRangeLength + ".");
                RedisValue[] members = await db.SetRandomMembersAsync(validKey, count);
                return Ok(new { members = Array.ConvertAll(members, member => member.ToString()) });
            });
        }

        [HttpPut, Route("sorted-sets")]
        public Task<IHttpActionResult> AddSortedSetMember(ScoredMemberRequest request)
        {
            return Execute(async db =>
            {
                Body(request);
                string key = Required(request.Key, "key", 1024);
                string member = Value(request.Member, "member");
                if (!request.Score.HasValue || double.IsNaN(request.Score.Value) || double.IsInfinity(request.Score.Value))
                    throw new ArgumentException("score must be a finite number.");
                return Ok(new { added = await db.SortedSetAddAsync(key, member, request.Score.Value) });
            });
        }

        [HttpDelete, Route("sorted-sets")]
        public Task<IHttpActionResult> RemoveSortedSetMember(string key = null, string member = null)
        {
            return Execute(async db => Ok(new { removed = await db.SortedSetRemoveAsync(
                Required(key, "key", 1024), Value(member, "member")) }));
        }

        [HttpGet, Route("sorted-sets/score")]
        public Task<IHttpActionResult> GetSortedSetScore(string key = null, string member = null)
        {
            return Execute(async db =>
            {
                double? score = await db.SortedSetScoreAsync(Required(key, "key", 1024), Value(member, "member"));
                return score.HasValue ? (IHttpActionResult)Ok(new { score = score.Value }) : NotFound();
            });
        }

        [HttpGet, Route("sorted-sets")]
        public Task<IHttpActionResult> GetSortedSet(string key = null, long start = 0, long stop = 99)
        {
            return Execute(async db =>
            {
                string validKey = Required(key, "key", 1024);
                Range(start, stop);
                SortedSetEntry[] entries = await db.SortedSetRangeByRankWithScoresAsync(validKey, start, stop);
                return Ok(new { entries = Array.ConvertAll(entries, entry => new { member = entry.Element.ToString(), score = entry.Score }) });
            });
        }

        private async Task<IHttpActionResult> Execute(Func<IDatabase, Task<IHttpActionResult>> operation)
        {
            if (!ModelState.IsValid)
                return BadRequest("Invalid request body or parameters.");
            try
            {
                return await operation(RedisConnectionProvider.GetDatabase());
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (RedisServerException ex)
            {
                Trace.TraceWarning("Redis server rejected an operation. ExceptionType={0}", ex.GetType().FullName);
                return Content(HttpStatusCode.Conflict, new { error = "Redis rejected the operation. Check the key type and server configuration." });
            }
            catch (Exception ex)
            {
                Trace.TraceError("Redis operation failed. ExceptionType={0}", ex.GetType().FullName);
                return Content(HttpStatusCode.ServiceUnavailable, new { error = "Redis operation failed. Check application logs and connectivity." });
            }
        }

        private IHttpActionResult ValueResult(RedisValue value)
        {
            return value.IsNull ? (IHttpActionResult)NotFound() : Ok(new { value = value.ToString() });
        }

        private static void Body(object body)
        {
            if (body == null) throw new ArgumentException("A JSON request body is required.");
        }

        private static string Required(string value, string name, int maximum)
        {
            if (string.IsNullOrEmpty(value) || value.Length > maximum)
                throw new ArgumentException(name + " must contain between 1 and " + maximum + " characters.");
            return value;
        }

        private static string Value(string value, string name)
        {
            if (value == null || value.Length > MaxValueLength)
                throw new ArgumentException(name + " is required and must not exceed " + MaxValueLength + " characters.");
            return value;
        }

        private static TimeSpan Expiry(int seconds)
        {
            if (seconds < 1 || seconds > MaxExpirySeconds)
                throw new ArgumentException("expiry must be between 1 and " + MaxExpirySeconds + " seconds.");
            return TimeSpan.FromSeconds(seconds);
        }

        private static bool Side(string side)
        {
            if (string.Equals(side, "left", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(side, "right", StringComparison.OrdinalIgnoreCase)) return false;
            throw new ArgumentException("side must be left or right.");
        }

        private static void Range(long start, long stop)
        {
            if (start < 0 || stop < start || stop - start >= MaxRangeLength)
                throw new ArgumentException("range must be non-negative and contain at most " + MaxRangeLength + " items.");
        }
    }

    public sealed class ExpiryRequest { public string Key { get; set; } public int Seconds { get; set; } }
    public sealed class IncrementRequest { public string Key { get; set; } public long? Amount { get; set; } }
    public sealed class StringRequest { public string Key { get; set; } public string Value { get; set; } public int? ExpirySeconds { get; set; } }
    public sealed class HashRequest { public string Key { get; set; } public string Field { get; set; } public string Value { get; set; } }
    public sealed class ListPushRequest { public string Key { get; set; } public string Value { get; set; } public string Side { get; set; } }
    public sealed class ListPopRequest { public string Key { get; set; } public string Side { get; set; } }
    public sealed class MemberRequest { public string Key { get; set; } public string Member { get; set; } }
    public sealed class ScoredMemberRequest { public string Key { get; set; } public string Member { get; set; } public double? Score { get; set; } }
}
