using System.Web.Http;
using RedisPerfdemo.Telemetry;

namespace RedisPerfdemo
{
    public static class WebApiConfig
    {
        public static void Register(HttpConfiguration configuration)
        {
            configuration.MessageHandlers.Add(new ApiTelemetryHandler());
            configuration.MapHttpAttributeRoutes();
        }
    }
}
