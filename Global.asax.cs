using System;
using System.Configuration;
using System.Web.Http;
using RedisPerfdemo.Telemetry;

namespace RedisPerfdemo
{
    public class RedisPerfdemoApplication : System.Web.HttpApplication
    {
        protected void Application_BeginRequest(object sender, EventArgs e)
        {
            RedisRequestProfiler.Begin(Context);
        }

        protected void Application_EndRequest(object sender, EventArgs e)
        {
            RedisRequestProfiler.Finish(Context);
        }

        protected void Application_Start()
        {
            string connectionString = Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString))
                connectionString = ConfigurationManager.AppSettings["APPLICATIONINSIGHTS_CONNECTION_STRING"];
            ApiTelemetry.Initialize(connectionString);
            GlobalConfiguration.Configure(WebApiConfig.Register);
        }

        protected void Application_End(object sender, EventArgs e)
        {
            ApiTelemetry.Shutdown();
            RedisConnectionProvider.Dispose();
        }
    }
}
