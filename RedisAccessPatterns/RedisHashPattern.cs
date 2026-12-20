using System;
using StackExchange.Redis;

namespace RedisPerfdemo.RedisAccessPatterns
{
    public sealed class RedisHashPattern
    {
        private readonly IDatabase _database;

        public RedisHashPattern(IDatabase database)
        {
            _database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public void Set(string key, string field, string value)
        {
            _database.HashSet(key, field, value);
        }

        public RedisValue Get(string key, string field)
        {
            return _database.HashGet(key, field);
        }
    }
}
