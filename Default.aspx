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
    </style>
</head>
<body>
    <form id="form1" runat="server">
        <h1>RedisPerfdemo</h1>
        <p>ASP.NET (.NET Framework 4.8) sample for common StackExchange.Redis access patterns.</p>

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
</body>
</html>
