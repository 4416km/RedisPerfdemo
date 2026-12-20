using System;
using StackExchange.Redis;

namespace RedisPerfdemo.RedisAccessPatterns
{
    public sealed class RedisStringPattern
    {
        private readonly IDatabase _database;

        public RedisStringPattern(IDatabase database)
        {
            _database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public bool Set(string key, string value, TimeSpan? expiry)
        {
            return _database.StringSet(key, value, expiry);
        }

        public RedisValue Get(string key)
        {
            return _database.StringGet(key);
        }
    }
}
