using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Agent.Hosting;
using QoffeeAutomat.Agent.Hub.Tunnel;
using QoffeeAutomat.Agent.Security.Auth;
using QoffeeAutomat.Contracts.Hub;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Agent.Tests.Auth;

/// <summary>
/// The first password without the setup token (T728, D-057, PLAN.md S09 items 1 and 12): only while no password exists, only
/// with a valid session cookie, only from loopback and never through the hub tunnel. Everybody else still needs the token.
/// </summary>
[Trait("Category", "Auth")]
public sealed class LocalSessionSetupTests : IDisposable
{
    private const string SetupPath = "/api/v1/auth/setup";
    private const string MePath = "/api/v1/auth/me";
    private const string Loopback = "127.0.0.1";
    private const string TunnelHeader = "X-Test-Tunnel";
    private const string WithoutToken = "{\"password\":\"" + TestAgent.StrongPassword + "\"}";

    private readonly TempDataDirectory _data = new();

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData(WithoutToken, "127.0.0.1")]
    [InlineData(WithoutToken, "::1")]
    [InlineData("{\"setupToken\":null,\"password\":\"" + TestAgent.StrongPassword + "\"}", "127.0.0.1")]
    [InlineData("{\"setupToken\":\"\",\"password\":\"" + TestAgent.StrongPassword + "\"}", "127.0.0.1")]
    public async Task A_local_session_sets_the_first_password_without_the_token(string body, string address)
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        string trayCookie = await OpenFromTrayAsync(agent, client);
        Assert.False(await PasswordSetAsync(client, trayCookie));

        using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, trayCookie, json: body, remoteIp: address);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(answer.RootElement.GetProperty("passwordSet").GetBoolean());
        Assert.False(File.Exists(agent.SetupTokenPath));

        // A new session replaces the one of the tray, and the password works.
        string cookie = TestAgent.CookieFrom(response);
        Assert.True(await PasswordSetAsync(client, cookie));
        using HttpResponseMessage old = await TestAgent.SendAsync(client, HttpMethod.Get, MePath, trayCookie, remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        await TestAgent.LoginAsync(client);
    }

    [Fact]
    public async Task An_anonymous_caller_needs_the_token()
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();

        using HttpResponseMessage anonymous = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, json: WithoutToken, remoteIp: Loopback);
        using HttpResponseMessage invented = await TestAgent.SendAsync(
            client, HttpMethod.Post, SetupPath, SessionCookie.Name + "=invented", json: WithoutToken, remoteIp: Loopback);

        await AssertTokenRequiredAsync(agent, anonymous);
        await AssertTokenRequiredAsync(agent, invented);
    }

    [Fact]
    public async Task A_session_that_has_ended_needs_the_token()
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        string cookie = await OpenFromTrayAsync(agent, client);
        using HttpResponseMessage logout = await TestAgent.SendAsync(client, HttpMethod.Post, "/api/v1/auth/logout", cookie, remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: WithoutToken, remoteIp: Loopback);

        await AssertTokenRequiredAsync(agent, response);
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("2001:db8::1")]
    [InlineData(null)]
    public async Task A_session_that_is_not_used_from_loopback_needs_the_token(string? address)
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        string cookie = await OpenFromTrayAsync(agent, client);

        // With remote UI on, the request passes the gate, so the refusal is the one of the setup itself. An unknown address is not loopback.
        using HttpResponseMessage saved = await TestAgent.SendAsync(
            client, HttpMethod.Put, "/api/v1/settings", cookie, json: "{\"schemaVersion\":1,\"name\":\"PC\",\"remoteUi\":true}", remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: WithoutToken, remoteIp: address);

        await AssertTokenRequiredAsync(agent, response);
    }

    [Fact]
    public async Task After_reset_password_a_local_session_still_needs_the_token()
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        await agent.SetUpAsync(client);
        int exit = await ResetPasswordCommand.RunAsync(
            new AgentOptions(AgentVerb.ResetPassword, DataDir: _data.Path), TextWriter.Null, TextWriter.Null, () => true);
        Assert.Equal(0, exit);
        const string body = "{\"password\":\"a brand new password, long enough\"}";

        // Neither a session of the old password nor one of the tray icon may replace the password that still exists.
        foreach (string cookie in new[] { await TestAgent.LoginAsync(client), await OpenFromTrayAsync(agent, client) })
        {
            Assert.True(await PasswordSetAsync(client, cookie));
            using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: body, remoteIp: Loopback);
            await AssertTokenRequiredAsync(agent, response);
        }

        await TestAgent.LoginAsync(client);
    }

    [Fact]
    public async Task A_request_of_the_hub_tunnel_cannot_set_the_first_password()
    {
        await using var agent = new TestAgent(_data.Path);
        await agent.StartAsync();
        using JsonDocument body = JsonDocument.Parse(WithoutToken);

        // The access rules of the tunnel close /auth before this point; the setup must not depend on them.
        TunnelResult result = await agent.Services.GetRequiredService<TunnelDispatcher>().SendAsync(
            new TunnelCall("POST", SetupPath, null, body.RootElement, new TunnelIdentity("alice", TunnelRoles.Admin)), CancellationToken.None);

        Assert.Equal(StatusCodes.Status400BadRequest, result.Status);
        Assert.Equal("invalid_request", result.Body!.Value.GetProperty("code").GetString());
        Assert.True(File.Exists(agent.SetupTokenPath));
    }

    [Fact]
    public async Task The_hub_tunnel_is_refused_even_with_a_valid_cookie_and_a_loopback_address()
    {
        await using var agent = new TestAgent(_data.Path, services => services.AddSingleton<IStartupFilter>(new TunnelStartupFilter()));
        using HttpClient client = agent.CreateApiClient();
        string cookie = await OpenFromTrayAsync(agent, client);

        using var request = new HttpRequestMessage(HttpMethod.Post, SetupPath) { Content = new StringContent(WithoutToken, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(CsrfHeaderFilter.HeaderName, CsrfHeaderFilter.HeaderValue);
        request.Headers.Add(TestAgent.RemoteIpHeader, Loopback);
        request.Headers.Add(TunnelHeader, "1");
        using HttpResponseMessage response = await client.SendAsync(request);

        await AssertTokenRequiredAsync(agent, response);
    }

    [Fact]
    public async Task A_local_session_passes_the_other_checks_of_the_setup()
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        string cookie = await OpenFromTrayAsync(agent, client);

        using HttpResponseMessage noHeader = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, csrf: false, json: WithoutToken, remoteIp: Loopback);
        using HttpResponseMessage weak = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: "{\"password\":\"short\"}", remoteIp: Loopback);

        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("weak_password", await weak.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // A token that is given is checked, session or not, and wrong ones count towards the lockout, which holds without a token as well.
        const string wrongToken = "{\"setupToken\":\"wrong\",\"password\":\"" + TestAgent.StrongPassword + "\"}";
        for (int attempt = 1; attempt < 5; attempt++)
        {
            using HttpResponseMessage wrong = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: wrongToken, remoteIp: Loopback);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using HttpResponseMessage fifth = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: wrongToken, remoteIp: Loopback);
        using HttpResponseMessage locked = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: WithoutToken, remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.True(File.Exists(agent.SetupTokenPath));
    }

    [Fact]
    public async Task Of_parallel_requests_without_a_token_only_one_sets_the_password()
    {
        await using var agent = new TestAgent(_data.Path);
        using HttpClient client = agent.CreateApiClient();
        string cookie = await OpenFromTrayAsync(agent, client);

        HttpStatusCode[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Post, SetupPath, cookie, json: WithoutToken, remoteIp: Loopback);
            return response.StatusCode;
        }));

        Assert.Single(results, status => status == HttpStatusCode.OK);
    }

    /// <summary>What the tray entry Open UI does for an administrator: a one-time login from loopback (T711).</summary>
    private static async Task<string> OpenFromTrayAsync(TestAgent agent, HttpClient client)
    {
        string token = agent.Services.GetRequiredService<ILoginTokenIssuer>().Issue();
        using HttpResponseMessage response = await TestAgent.SendAsync(
            client, HttpMethod.Get, "/api/v1/auth/one-time?token=" + Uri.EscapeDataString(token), csrf: false, remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return TestAgent.CookieFrom(response);
    }

    private static async Task<bool> PasswordSetAsync(HttpClient client, string cookie)
    {
        using HttpResponseMessage response = await TestAgent.SendAsync(client, HttpMethod.Get, MePath, cookie, remoteIp: Loopback);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument me = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return me.RootElement.GetProperty("passwordSet").GetBoolean();
    }

    /// <summary>The answer to a missing token is the one it always was, no session starts and the setup stays open.</summary>
    private static async Task AssertTokenRequiredAsync(TestAgent agent, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_request", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.True(File.Exists(agent.SetupTokenPath));
    }

    /// <summary>Marks requests with <see cref="TunnelHeader"/> as requests of the hub tunnel, which the product does in process only.</summary>
    private sealed class TunnelStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (HttpContext context, Func<Task> proceed) =>
                {
                    if (context.Request.Headers.ContainsKey(TunnelHeader))
                    {
                        context.Items[TunnelIdentity.ItemKey] = new TunnelIdentity("alice", TunnelRoles.Admin);
                    }

                    await proceed();
                });
                next(app);
            };
        }
    }
}
