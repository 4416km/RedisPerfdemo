<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Default.aspx.cs" Inherits="RedisPerfdemo.Default" %>
<!DOCTYPE html>
<html lang="en">
<head runat="server">
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1" />
    <title>RedisPerfdemo</title>
    <style>
        body { font-family: Segoe UI, sans-serif; margin: 2rem auto; max-width: 760px; padding: 0 1rem; color: #24292f; }
        section { border: 1px solid #d0d7de; border-radius: 6px; margin: 1rem 0; padding: 1rem; }
        label { display: block; font-weight: 600; margin-top: .75rem; }
        input[type=text] { box-sizing: border-box; max-width: 100%; padding: .45rem; width: 28rem; }
        button, input[type=submit] { cursor: pointer; margin: .75rem .4rem 0 0; padding: .45rem .8rem; }
        .result { background: #f6f8fa; border-radius: 4px; min-height: 1.5rem; overflow-wrap: anywhere; padding: .75rem; white-space: pre-wrap; }
        #simulation-operations { max-height: 20rem; overflow: auto; }
        #simulation-operations li { font-family: Consolas, monospace; margin: .3rem 0; }
        #redis-server-info div { margin: .3rem 0; }
    </style>
</head>
<body>
    <form id="form1" runat="server">
        <h1>RedisPerfdemo</h1>
        <p>ASP.NET (.NET Framework 4.8) sample for common StackExchange.Redis access patterns.</p>

        <section>
            <h2>Connected Redis server</h2>
            <p>Shows connection status and a small set of server details. Credentials are never displayed.</p>
            <button id="redis-server-info-refresh" type="button">Refresh server information</button>
            <div class="result" id="redis-server-info" aria-live="polite">Select refresh to read the current Redis connection.</div>
        </section>

        <section>
            <h2>Redis access simulation</h2>
            <p>Runs a slow String SET/GET or Hash HSET/HGET cycle against a temporary, randomly named key. It is not a load test.</p>
            <p><strong>Warning:</strong> use only with a dedicated test Redis database. This unauthenticated demo can write to Redis; protect it before public use.</p>
            <label for="simulation-pattern">Pattern</label>
            <select id="simulation-pattern">
                <option value="string-read-write">String read/write</option>
                <option value="hash-read-write">Hash read/write</option>
            </select>
            <label for="simulation-duration">Duration</label>
            <select id="simulation-duration">
                <option value="5">5 seconds</option>
                <option value="10">10 seconds</option>
                <option value="30">30 seconds</option>
                <option value="60">1 minute</option>
                <option value="120">2 minutes</option>
                <option value="300">5 minutes</option>
                <option value="600">10 minutes</option>
                <option value="1800">30 minutes</option>
                <option value="3600">60 minutes</option>
            </select>
            <div>
                <button id="simulation-start" type="button">Start</button>
                <button id="simulation-stop" type="button" disabled="disabled">Stop</button>
            </div>
            <div class="result" id="simulation-state" aria-live="polite">Idle</div>
            <ol id="simulation-operations" aria-live="polite"></ol>
        </section>

        <section>
            <h2>Connection</h2>
            <asp:Button ID="PingButton" runat="server" Text="PING" OnClick="PingButton_Click" />
        </section>

        <section>
            <h2>String</h2>
            <label for="<%= StringKey.ClientID %>">Key</label>
            <asp:TextBox ID="StringKey" runat="server" Text="redis-perf-demo:sample" />
            <label for="<%= StringValue.ClientID %>">Value</label>
            <asp:TextBox ID="StringValue" runat="server" Text="Hello Redis" />
            <label for="<%= StringExpiry.ClientID %>">Expiry in seconds (optional)</label>
            <asp:TextBox ID="StringExpiry" runat="server" />
            <asp:Button ID="StringSetButton" runat="server" Text="SET" OnClick="StringSetButton_Click" />
            <asp:Button ID="StringGetButton" runat="server" Text="GET" OnClick="StringGetButton_Click" />
        </section>

        <section>
            <h2>Hash</h2>
            <label for="<%= HashKey.ClientID %>">Key</label>
            <asp:TextBox ID="HashKey" runat="server" Text="redis-perf-demo:profile" />
            <label for="<%= HashField.ClientID %>">Field</label>
            <asp:TextBox ID="HashField" runat="server" Text="name" />
            <label for="<%= HashValue.ClientID %>">Value</label>
            <asp:TextBox ID="HashValue" runat="server" Text="Redis user" />
            <asp:Button ID="HashSetButton" runat="server" Text="HSET" OnClick="HashSetButton_Click" />
            <asp:Button ID="HashGetButton" runat="server" Text="HGET" OnClick="HashGetButton_Click" />
        </section>

        <section aria-live="polite">
            <h2>Result</h2>
            <div class="result"><asp:Literal ID="ResultLiteral" runat="server" Mode="Encode" /></div>
        </section>
    </form>
    <script>
        (function () {
            "use strict";
            var startButton = document.getElementById("simulation-start");
            var stopButton = document.getElementById("simulation-stop");
            var patternSelect = document.getElementById("simulation-pattern");
            var durationSelect = document.getElementById("simulation-duration");
            var state = document.getElementById("simulation-state");
            var operations = document.getElementById("simulation-operations");
            var serverInfoRefresh = document.getElementById("redis-server-info-refresh");
            var serverInfo = document.getElementById("redis-server-info");
            var runId = null;
            var lastSequence = 0;
            var pollTimer = null;

            function appendServerInfoRow(container, label, value) {
                var row = document.createElement("div");
                var name = document.createElement("strong");
                var detail = document.createElement("span");
                name.textContent = label + ": ";
                detail.textContent = value === null || value === undefined ? "Not available" : String(value);
                row.appendChild(name);
                row.appendChild(detail);
                container.appendChild(row);
            }

            function renderServerInfo(snapshot) {
                serverInfo.replaceChildren();
                appendServerInfoRow(serverInfo, "Connection", snapshot.connectionStatus);
                appendServerInfoRow(serverInfo, "TLS", snapshot.tlsEnabled === null
                    ? "Not available" : (snapshot.tlsEnabled ? "Enabled" : "Disabled"));

                if (!snapshot.servers || snapshot.servers.length === 0) {
                    var noServers = document.createElement("div");
                    noServers.textContent = "No Redis server endpoint information is available.";
                    serverInfo.appendChild(noServers);
                    return;
                }

                snapshot.servers.forEach(function (server, index) {
                    var heading = document.createElement("h3");
                    heading.textContent = "Server " + (index + 1) + " (" +
                        (server.host || "host unavailable") +
                        (server.port === null || server.port === undefined ? "" : ":" + server.port) + ")";
                    serverInfo.appendChild(heading);
                    appendServerInfoRow(serverInfo, "Server connection", server.connected ? "Connected" : "Disconnected");
                    appendServerInfoRow(serverInfo, "Server details", server.infoStatus);
                    if (server.infoStatus !== "available") {
                        var unavailable = document.createElement("div");
                        unavailable.textContent = "Details may be unavailable because INFO is unsupported or permission-restricted.";
                        serverInfo.appendChild(unavailable);
                        return;
                    }

                    appendServerInfoRow(serverInfo, "Redis version", server.version);
                    appendServerInfoRow(serverInfo, "Mode", server.mode);
                    appendServerInfoRow(serverInfo, "Role", server.role);
                    appendServerInfoRow(serverInfo, "Uptime (seconds)", server.uptimeSeconds);
                    appendServerInfoRow(serverInfo, "Connected clients", server.connectedClients);
                });
            }

            async function refreshServerInfo() {
                serverInfoRefresh.disabled = true;
                serverInfo.textContent = "Reading Redis server information...";
                try {
                    var response = await fetch("/api/redis/server-info", { credentials: "same-origin" });
                    if (!response.ok) {
                        serverInfo.textContent = response.status === 503
                            ? "Redis connection information is unavailable."
                            : "Unable to read Redis server information (HTTP " + response.status + ").";
                        return;
                    }

                    renderServerInfo(await response.json());
                } catch (ignored) {
                    serverInfo.textContent = "Unable to read Redis server information. Check connectivity and application configuration.";
                } finally {
                    serverInfoRefresh.disabled = false;
                }
            }

            function setState(text) {
                state.textContent = text;
            }

            function render(snapshot) {
                setState(snapshot.status + " | " + snapshot.elapsedSeconds.toFixed(1) + "s | " +
                    snapshot.successCount + " succeeded, " + snapshot.failureCount + " failed");
                startButton.disabled = snapshot.status === "running" || snapshot.status === "stopping";
                stopButton.disabled = snapshot.status !== "running";

                snapshot.operations.forEach(function (operation) {
                    if (operation.sequence <= lastSequence) return;
                    lastSequence = operation.sequence;
                    var item = document.createElement("li");
                    item.textContent = "#" + operation.sequence + " " + operation.operation + " " +
                        operation.result + " " + operation.responseTimeMs.toFixed(2) + " ms" +
                        (operation.errorCategory ? " (" + operation.errorCategory + ")" : "");
                    operations.appendChild(item);
                });
                operations.scrollTop = operations.scrollHeight;
            }

            async function readJson(response) {
                var text = await response.text();
                var data = null;
                try {
                    data = text ? JSON.parse(text) : null;
                } catch (ignored) {
                    data = null;
                }
                if (!response.ok)
                    throw new Error((data && data.error) || text || "Request failed (" + response.status + ").");
                return data;
            }

            async function poll() {
                if (!runId) return;
                try {
                    var snapshot = await readJson(await fetch(
                        "/api/redis/simulation/runs/" + encodeURIComponent(runId),
                        { credentials: "same-origin" }));
                    render(snapshot);
                    if (snapshot.status === "running" || snapshot.status === "stopping") {
                        pollTimer = window.setTimeout(poll, 1000);
                    } else {
                        runId = null;
                    }
                } catch (error) {
                    setState("Unable to read simulation status: " + error.message);
                    startButton.disabled = false;
                    stopButton.disabled = true;
                    runId = null;
                }
            }

            serverInfoRefresh.addEventListener("click", refreshServerInfo);

            startButton.addEventListener("click", async function () {
                startButton.disabled = true;
                setState("Starting...");
                operations.replaceChildren();
                lastSequence = 0;
                try {
                    var snapshot = await readJson(await fetch("/api/redis/simulation/start", {
                        method: "POST",
                        credentials: "same-origin",
                        headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({
                            pattern: patternSelect.value,
                            durationSeconds: Number(durationSelect.value)
                        })
                    }));
                    runId = snapshot.id;
                    render(snapshot);
                    poll();
                } catch (error) {
                    setState("Unable to start simulation: " + error.message);
                    startButton.disabled = false;
                    stopButton.disabled = true;
                }
            });

            stopButton.addEventListener("click", async function () {
                if (!runId) return;
                stopButton.disabled = true;
                if (pollTimer) window.clearTimeout(pollTimer);
                try {
                    var snapshot = await readJson(await fetch(
                        "/api/redis/simulation/runs/" + encodeURIComponent(runId) + "/stop",
                        { method: "POST", credentials: "same-origin" }));
                    render(snapshot);
                    if (snapshot.status === "running" || snapshot.status === "stopping")
                        pollTimer = window.setTimeout(poll, 500);
                    else
                        runId = null;
                } catch (error) {
                    setState("Unable to stop simulation: " + error.message);
                    pollTimer = window.setTimeout(poll, 1000);
                }
            });
        }());
    </script>
</body>
</html>
