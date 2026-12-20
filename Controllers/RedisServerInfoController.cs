using System;
using System.Configuration;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Web.Http;
using RedisPerfdemo;
using StackExchange.Redis;

namespace RedisPerfdemo.Controllers
{
    [RoutePrefix("api/redis/server-info")]
    public sealed class RedisServerInfoController : ApiController
    {
        [HttpGet, Route("")]
        public async System.Threading.Tasks.Task<IHttpActionResult> Get()
        {
            RedisServerInfoSnapshot snapshot;
            try
            {
                snapshot = await RedisConnectionProvider.GetServerInfoAsync();
            }
            catch (ConfigurationErrorsException)
            {
                return Unavailable();
            }
            catch (RedisException)
            {
                return Unavailable();
            }
            catch (ArgumentException)
            {
                return Unavailable();
            }
            catch (TimeoutException)
            {
                return Unavailable();
            }
            catch (SocketException)
            {
                return Unavailable();
            }
            catch (ObjectDisposedException)
            {
                return Unavailable();
            }
            catch (InvalidOperationException)
            {
                return Unavailable();
            }

            if (snapshot.ConnectionStatus == "unavailable")
                return Unavailable();

            return Ok(ToResponse(snapshot));
        }

        internal static object ToResponse(RedisServerInfoSnapshot snapshot)
        {
            return new
            {
                connectionStatus = snapshot.ConnectionStatus,
                tlsEnabled = snapshot.TlsEnabled,
                servers = snapshot.Servers.Select(server => new
                {
                    host = server.Host,
                    port = server.Port,
                    connected = server.Connected,
                    infoStatus = server.InfoStatus,
                    version = server.Version,
                    mode = server.Mode,
                    role = server.Role,
                    uptimeSeconds = server.UptimeSeconds,
                    connectedClients = server.ConnectedClients
                })
            };
        }

        private IHttpActionResult Unavailable()
        {
            return ResponseMessage(CreateUnavailableResponse());
        }

        internal static HttpResponseMessage CreateUnavailableResponse()
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent(
                    "{\"connectionStatus\":\"unavailable\",\"error\":\"Redis connection information is unavailable.\"}",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
