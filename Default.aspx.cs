using System;
using System.Diagnostics;
using System.Globalization;
using RedisPerfdemo.RedisAccessPatterns;
using StackExchange.Redis;

namespace RedisPerfdemo
{
    public partial class Default : System.Web.UI.Page
    {
        protected void PingButton_Click(object sender, EventArgs e)
        {
            RunOperation(() =>
            {
                TimeSpan elapsed = RedisConnectionProvider.Ping();
                return "PING completed in " + elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture) + " ms.";
            });
        }

        protected void StringSetButton_Click(object sender, EventArgs e)
        {
            RunOperation(() =>
            {
                string key = RequiredValue(StringKey.Text, "Key");
                TimeSpan? expiry = ParseExpiry(StringExpiry.Text);
                bool stored = new RedisStringPattern(RedisConnectionProvider.GetDatabase())
                    .Set(key, StringValue.Text, expiry);
                return stored ? "String value stored." : "String value was not stored.";
            });
        }

        protected void StringGetButton_Click(object sender, EventArgs e)
        {
            RunOperation(() =>
            {
                string key = RequiredValue(StringKey.Text, "Key");
                RedisValue value = new RedisStringPattern(RedisConnectionProvider.GetDatabase()).Get(key);
                return value.IsNull ? "(missing)" : value.ToString();
            });
        }

        protected void HashSetButton_Click(object sender, EventArgs e)
        {
            RunOperation(() =>
            {
                string key = RequiredValue(HashKey.Text, "Key");
                string field = RequiredValue(HashField.Text, "Field");
                new RedisHashPattern(RedisConnectionProvider.GetDatabase()).Set(key, field, HashValue.Text);
                return "Hash field stored.";
            });
        }

        protected void HashGetButton_Click(object sender, EventArgs e)
        {
            RunOperation(() =>
            {
                string key = RequiredValue(HashKey.Text, "Key");
                string field = RequiredValue(HashField.Text, "Field");
                RedisValue value = new RedisHashPattern(RedisConnectionProvider.GetDatabase()).Get(key, field);
                return value.IsNull ? "(missing)" : value.ToString();
            });
        }

        private void RunOperation(Func<string> operation)
        {
            try
            {
                ResultLiteral.Text = operation();
            }
            catch (Exception ex)
            {
                Trace.Warn("RedisPerfdemo", "Redis operation failed. ExceptionType=" + ex.GetType().FullName);
                ResultLiteral.Text = "Redis operation failed. Check the server connection and application configuration.";
            }
        }

        private static string RequiredValue(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(name + " is required.");
            }

            return value.Trim();
        }

        private static TimeSpan? ParseExpiry(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            int seconds;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds <= 0)
            {
                throw new ArgumentException("Expiry must be a positive number of seconds.");
            }

            return TimeSpan.FromSeconds(seconds);
        }
    }
}
