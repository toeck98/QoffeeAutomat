using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using QoffeeAutomat.Agent.Api;
using QoffeeAutomat.Agent.Api.OpenApi;
using QoffeeAutomat.Agent.Hub.Tunnel;
using QoffeeAutomat.Contracts.Api;

namespace QoffeeAutomat.Agent.Security.Auth;

/// <summary>
/// The authentication endpoints of the management API (PLAN.md S08): <c>/auth/setup</c>, <c>/auth/login</c>,
/// <c>/auth/logout</c>, <c>/auth/me</c> and <c>/auth/password</c>. Setup and login are the only routes that
/// need no session; the rest require one.
/// </summary>
public static class AuthEndpoints
{
    /// <summary>The largest request body that is read.</summary>
    public const int MaxBodyBytes = 8 * 1024;

    /// <summary>Maps the endpoints below <c>/api/v1/auth</c>.</summary>
    /// <param name="api">The <c>/api/v1</c> group.</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        const string tag = "Auth";
        RouteGroupBuilder auth = api.MapGroup("/auth");
        auth.MapGet("/setup", GetSetupAsync).AllowAnonymous()
            .Describe(tag, "getSetupState", "Tells whether first-run setup is available (only until a password exists).")
            .Returns<SetupState>()
            .Fails(StatusCodes.Status404NotFound);
        auth.MapPost("/setup", SetupAsync).AllowAnonymous()
            .Describe(tag, "setUp", "Sets the password with the setup token and signs in. The first password needs no token from a signed-in session on this PC.")
            .Takes<SetupRequest>()
            .Returns<AuthMeResponse>()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests);
        auth.MapPost("/login", LoginAsync).AllowAnonymous()
            .Describe(tag, "logIn", "Signs in with the password; the session is a cookie.")
            .Takes<LoginRequest>()
            .Returns<AuthMeResponse>()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status429TooManyRequests);
        auth.MapGet("/one-time", OneTimeLogIn).AllowAnonymous()
            .Describe(tag, "oneTimeLogIn", "Signs in with the single-use token of the tray icon (loopback only, valid 30 seconds) and redirects to the UI.")
            .Query("token", "string", "The single-use login token.")
            .ReturnsNothing(StatusCodes.Status302Found)
            .Fails(StatusCodes.Status401Unauthorized);
        auth.MapPost("/logout", Logout)
            .Describe(tag, "logOut", "Ends the session.")
            .ReturnsNothing();
        auth.MapGet("/me", MeAsync)
            .Describe(tag, "getMe", "Tells who is signed in and whether a password exists.")
            .Returns<AuthMeResponse>();
        auth.MapPost("/password", ChangePasswordAsync)
            .Describe(tag, "changePassword", "Changes the password.")
            .Takes<ChangePasswordRequest>()
            .ReturnsNothing()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests);
    }

    private static async Task<IResult> GetSetupAsync(AccountService accounts, CancellationToken cancellationToken)
    {
        if (!await accounts.IsSetupAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return SetupUnavailable();
        }

        return ApiResults.Json(new SetupState(true), ApiJsonContext.Default.SetupState);
    }

    private static async Task<IResult> SetupAsync(
        HttpContext context,
        AccountService accounts,
        SessionStore sessions,
        ILogger<AccountService> logger,
        CancellationToken cancellationToken)
    {
        // "Unavailable once a password exists" is checked before anything else is looked at.
        if (!await accounts.IsSetupAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return SetupUnavailable();
        }

        (SetupRequest? request, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiJsonContext.Default.SetupRequest, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return failure!;
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            return SetupIncomplete();
        }

        AccountResult result = await accounts.SetupAsync(
            Caller(context),
            request.SetupToken,
            request.Password,
            HasLocalSession(context, sessions),
            cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            SecurityLog.PasswordSet(logger);
        }

        return Signed(context, result, logger);
    }

    private static async Task<IResult> LoginAsync(
        HttpContext context,
        AccountService accounts,
        ILogger<AccountService> logger,
        CancellationToken cancellationToken)
    {
        (LoginRequest? request, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiJsonContext.Default.LoginRequest, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return failure!;
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            return ApiResults.Problem(StatusCodes.Status400BadRequest, "invalid_request", "Password is required.");
        }

        AccountResult result = await accounts.LoginAsync(Caller(context), request.Password, cancellationToken).ConfigureAwait(false);
        return Signed(context, result, logger);
    }

    /// <summary>
    /// The browser that the tray icon opens arrives here once (T711). A valid token starts a session exactly like a password
    /// does and the browser is sent on to the UI, so the token leaves the address bar at once. Nothing is revealed about why a
    /// token failed except in the log.
    /// </summary>
    private static IResult OneTimeLogIn(
        HttpContext context,
        OneTimeLoginService oneTime,
        SessionStore sessions,
        ILogger<OneTimeLoginService> logger)
    {
        // The token is in the address: neither cached nor passed on as a referrer.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";

        string? token = context.Request.Query["token"];
        OneTimeLoginOutcome outcome = oneTime.Redeem(token, context.Connection.RemoteIpAddress);
        if (outcome != OneTimeLoginOutcome.Accepted)
        {
            SecurityLog.OneTimeLoginRefused(logger, outcome);
            return ApiResults.Problem(StatusCodes.Status401Unauthorized, "invalid_login_token", "The login link is not valid any more. Open the UI again.");
        }

        SessionCookie.Write(context, sessions.Create());
        SecurityLog.OneTimeLoginUsed(logger);
        return Results.Redirect("/");
    }

    private static IResult Logout(HttpContext context, SessionStore sessions)
    {
        sessions.Revoke(SessionCookie.Read(context.Request));
        SessionCookie.Delete(context);
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(AccountService accounts, CancellationToken cancellationToken)
    {
        bool passwordSet = await accounts.HasPasswordAsync(cancellationToken).ConfigureAwait(false);
        return ApiResults.Json(new AuthMeResponse(true, AuthNames.AccountName, passwordSet), ApiJsonContext.Default.AuthMeResponse);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext context,
        AccountService accounts,
        ILogger<AccountService> logger,
        CancellationToken cancellationToken)
    {
        (ChangePasswordRequest? request, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiJsonContext.Default.ChangePasswordRequest, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return failure!;
        }

        if (string.IsNullOrEmpty(request.CurrentPassword) || string.IsNullOrEmpty(request.NewPassword))
        {
            return ApiResults.Problem(StatusCodes.Status400BadRequest, "invalid_request", "Both currentPassword and newPassword are required.");
        }

        AccountResult result = await accounts.ChangePasswordAsync(
            Caller(context),
            SessionCookie.Read(context.Request),
            request.CurrentPassword,
            request.NewPassword,
            cancellationToken).ConfigureAwait(false);

        switch (result.Outcome)
        {
            case AccountOutcome.Done:
                SecurityLog.PasswordSet(logger);
                return Results.NoContent();
            case AccountOutcome.WeakPassword:
                return ApiResults.Problem(StatusCodes.Status400BadRequest, "weak_password", result.Message ?? "The new password is not acceptable.");
            case AccountOutcome.LockedOut:
                return LockedOut(context, result, logger);
            default:
                // 403, not 401: the session is fine, the current password is wrong.
                return ApiResults.Problem(StatusCodes.Status403Forbidden, "invalid_credentials", "The current password is wrong.");
        }
    }

    /// <summary>Turns the result of a setup or a sign-in into the response: a session cookie on success.</summary>
    private static IResult Signed(HttpContext context, AccountResult result, ILogger logger)
    {
        switch (result.Outcome)
        {
            case AccountOutcome.Done:
                SessionCookie.Write(context, result.SessionId!);
                context.Response.Headers.CacheControl = "no-store";

                // A setup and a sign-in both end with a password that exists.
                return ApiResults.Json(new AuthMeResponse(true, AuthNames.AccountName, PasswordSet: true), ApiJsonContext.Default.AuthMeResponse);
            case AccountOutcome.SetupUnavailable:
                return SetupUnavailable();
            case AccountOutcome.SetupTokenRequired:
                return SetupIncomplete();
            case AccountOutcome.InvalidSetupToken:
                return ApiResults.Problem(StatusCodes.Status401Unauthorized, "invalid_setup_token", "The setup token is wrong.");
            case AccountOutcome.WeakPassword:
                return ApiResults.Problem(StatusCodes.Status400BadRequest, "weak_password", result.Message ?? "The password is not acceptable.");
            case AccountOutcome.LockedOut:
                return LockedOut(context, result, logger);
            default:
                return ApiResults.Problem(StatusCodes.Status401Unauthorized, "invalid_credentials", "The password is wrong.");
        }
    }

    private static IResult LockedOut(HttpContext context, AccountResult result, ILogger logger)
    {
        int seconds = (int)Math.Ceiling((result.RetryAfter ?? TimeSpan.Zero).TotalSeconds);
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        SecurityLog.LoginLockedOut(logger, seconds);
        return ApiResults.Problem(StatusCodes.Status429TooManyRequests, "locked_out", "Too many failed attempts. Try again later.");
    }

    private static IResult SetupUnavailable()
    {
        return ApiResults.Problem(StatusCodes.Status404NotFound, "setup_unavailable", "First-run setup is not available: a password is already set.");
    }

    private static IResult SetupIncomplete()
    {
        return ApiResults.Problem(StatusCodes.Status400BadRequest, "invalid_request", "Both setupToken and password are required.");
    }

    /// <summary>
    /// Tells whether the request may set the first password without the setup token (D-057): it carries a valid session cookie and
    /// comes from a loopback address. An authenticated principal is not enough, because a request of the hub tunnel has one of the
    /// same scheme; the tunnel is refused explicitly. An unknown remote address never counts as loopback.
    /// </summary>
    private static bool HasLocalSession(HttpContext context, SessionStore sessions)
    {
        return TunnelIdentity.Of(context) is null
            && context.Connection.RemoteIpAddress is { } remote
            && IPAddress.IsLoopback(remote)
            && sessions.TryValidate(SessionCookie.Read(context.Request));
    }

    /// <summary>The key of the attempt limit: the remote address. Forwarding headers are not trusted.</summary>
    private static string Caller(HttpContext context)
    {
        return context.Connection.RemoteIpAddress?.ToString() ?? "local";
    }
}
