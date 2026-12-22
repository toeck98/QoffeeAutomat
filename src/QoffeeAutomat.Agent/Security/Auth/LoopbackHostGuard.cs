using System.Net;
using QoffeeAutomat.Agent.Api;

namespace QoffeeAutomat.Agent.Security.Auth;

/// <summary>
/// Protects the plain-HTTP loopback listener against DNS rebinding (finding F-09 in <c>docs/security/threat-model.md</c>).
/// A web page on another site can make a browser resolve its own host name to <c>127.0.0.1</c> and then talk to the
/// agent as a same-origin page of that site. Such a request reaches the loopback listener from a loopback address, but
/// it still carries the attacker's host name in the <c>Host</c> header. This middleware therefore answers a plain-HTTP
/// request from a loopback address (or without an address, as in the in-process test server, matching
/// <see cref="RemoteAccessGate"/>) with <c>400 invalid_host</c> unless its <c>Host</c> header names <c>localhost</c>,
/// <c>127.0.0.1</c>, <c>::1</c> or <c>[::1]</c>, with any port. It covers every path of the loopback listener: the
/// management API, the web UI, <c>/healthz</c>, the local channels and QoffeeLink. HTTPS requests are left untouched,
/// so LAN and mDNS host names such as <c>gaming-pc.lan:8481</c> keep working there; a rebinding page cannot present
/// the agent's certificate fingerprint and is held off by the session, anti-forgery and remote-access rules instead.
/// </summary>
public sealed class LoopbackHostGuard
{
    private static readonly string[] AllowedHosts = ["localhost", "127.0.0.1", "::1", "[::1]"];

    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next middleware.</param>
    public LoopbackHostGuard(RequestDelegate next)
    {
        _next = next;
    }

    /// <summary>Handles a request.</summary>
    /// <param name="context">The request context.</param>
    /// <returns>A task that completes when the request is handled.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Request.IsHttps
            && IsLocal(context.Connection.RemoteIpAddress)
            && !IsAllowedHost(context.Request.Host))
        {
            return ApiResults.Problem(
                StatusCodes.Status400BadRequest,
                "invalid_host",
                "The Host header is not allowed on the loopback listener.").ExecuteAsync(context);
        }

        return _next(context);
    }

    private static bool IsAllowedHost(HostString host)
    {
        if (!host.HasValue)
        {
            return false;
        }

        string name = host.Host;
        foreach (string allowed in AllowedHosts)
        {
            if (string.Equals(name, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLocal(IPAddress? address) => address is null || IPAddress.IsLoopback(address);
}
