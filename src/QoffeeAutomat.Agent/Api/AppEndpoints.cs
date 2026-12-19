using System.Text.Json;
using QoffeeAutomat.Agent.Api.OpenApi;
using QoffeeAutomat.Agent.Hub.ConfigSync;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Apps;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Validation;

namespace QoffeeAutomat.Agent.Api;

/// <summary>
/// The managed application endpoints of the management API (PLAN.md S08, D-052, T721): list with live running state,
/// read, create/update (<c>PUT</c>), delete, and start/stop control (<c>POST /apps/{id}/control</c>).
/// </summary>
public static class AppEndpoints
{
    /// <summary>The largest app document body that is read.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    private const string Tag = "Apps";

    /// <summary>Maps the endpoints below <c>/api/v1/apps</c>.</summary>
    /// <param name="api">The <c>/api/v1</c> group.</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/apps", ListApps)
            .Describe(Tag, "listApps", "Lists all managed applications with their live running state.")
            .Returns<AppList>();
        api.MapGet("/apps/processes", ListRunningProcesses)
            .Describe(Tag, "listRunningProcesses", "Lists the names of the currently running processes (without .exe) for the running-process picker.")
            .Returns<RunningProcessList>();
        api.MapGet("/apps/{id}", GetApp)
            .Describe(Tag, "getApp", "Reads a managed application with its live running state; the ETag is its revision.")
            .Returns<AppItem>()
            .Fails(StatusCodes.Status404NotFound);
        api.MapPut("/apps/{id}", UpsertAppAsync)
            .GuardsLocalConfig(LocalConfigArea.App)
            .Describe(Tag, "putApp", "Creates or replaces a managed application.")
            .Takes<AppDocument>()
            .Returns<AppDocument>()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, ApiResults.UnprocessableContent);
        api.MapDelete("/apps/{id}", DeleteAppAsync)
            .GuardsLocalConfig(LocalConfigArea.App)
            .Describe(Tag, "deleteApp", "Deletes a managed application; its earlier revisions are kept.")
            .ReturnsNothing()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound);
        api.MapPost("/apps/{id}/control", ControlAppAsync)
            .Describe(Tag, "controlApp", "Starts or stops a managed application through its generated command.")
            .Takes<AppControlRequest>()
            .Returns<AppControlStarted>(StatusCodes.Status202Accepted)
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static IResult ListApps(AppEngine apps)
    {
        return ApiResults.Json(new AppList(apps.ListItems()), ApiDocumentJsonContext.Default.AppList);
    }

    private static IResult ListRunningProcesses(AppEngine apps)
    {
        return ApiResults.Json(new RunningProcessList(apps.ListRunningProcessNames()), ApiJsonContext.Default.RunningProcessList);
    }

    private static IResult GetApp(string id, AppEngine apps, HttpContext context)
    {
        AppDocument? app = apps.Find(id);
        if (app is null)
        {
            return UnknownApp();
        }

        ApiETag.Set(context.Response, ApiETag.ForRevision(app.Revision));
        return ApiResults.Json(new AppItem(app, apps.GetState(app)), ApiDocumentJsonContext.Default.AppItem);
    }

    private static async Task<IResult> UpsertAppAsync(
        string id,
        HttpContext context,
        IConfigStore config,
        CancellationToken cancellationToken)
    {
        IResult? header = ApiETag.ReadRevision(context.Request, out int? expected);
        if (header is not null)
        {
            return header;
        }

        (AppDocument? app, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiDocumentJsonContext.Default.AppDocument, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (app is null)
        {
            return failure!;
        }

        if (!string.Equals(app.Id, id, StringComparison.Ordinal))
        {
            return ApiResults.ValidationFailed([new ValidationError("/id", "mismatch", "The id of the document must be the id in the URL.")]);
        }

        // Store the clean form: no Copy-as-path quotes around the executable, a bare process name without .exe (T723).
        string? processName = AppNames.NormalizeProcessName(app.ProcessName);
        app = app with
        {
            Executable = AppNames.NormalizeExecutablePath(app.Executable),
            ProcessName = processName.Length == 0 ? null : processName,
        };

        bool existed = config.Local.GetDocument<AppDocument>(id) is not null;
        SaveResult<AppDocument> saved = await config.Local.SaveAsync(app, expected, cancellationToken).ConfigureAwait(false);
        return ApiDocuments.SaveOutcome(
            saved,
            ApiDocumentJsonContext.Default.AppDocument,
            context,
            created: !existed,
            "/api/v1/apps/" + id);
    }

    private static async Task<IResult> DeleteAppAsync(
        string id,
        HttpContext context,
        IConfigStore config,
        CancellationToken cancellationToken)
    {
        IResult? header = ApiETag.ReadRevision(context.Request, out int? expected);
        if (header is not null)
        {
            return header;
        }

        DeleteResult result = await config.Local.DeleteAsync<AppDocument>(id, expected, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            ChangeStatus.Applied => Results.NoContent(),
            ChangeStatus.Conflict => ApiETag.Stale(result.CurrentRevision),
            _ => UnknownApp(),
        };
    }

    private static async Task<IResult> ControlAppAsync(
        string id,
        HttpContext context,
        AppEngine apps,
        CommandEngine commands,
        CancellationToken cancellationToken)
    {
        AppDocument? app = apps.Find(id);
        if (app is null)
        {
            return UnknownApp();
        }

        (AppControlRequest? request, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiJsonContext.Default.AppControlRequest, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return failure!;
        }

        using JsonDocument valueDoc = JsonDocument.Parse(request.Running ? "true" : "false");
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [AppNames.Variable] = valueDoc.RootElement.Clone(),
        };

        RunHandle handle = await commands.StartAsync(
            new RunRequest(AppNames.CommandId(id), variables, RunSources.Ui),
            cancellationToken).ConfigureAwait(false);
        if (!handle.IsAccepted)
        {
            RunResult rejected = await handle.Completion.ConfigureAwait(false);
            int status = rejected.ErrorCode == ErrorCodes.UnknownCommand
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status409Conflict;
            return ApiResults.Problem(
                status,
                rejected.ErrorCode ?? ErrorCodes.Internal,
                rejected.StandardError.Length > 0 ? rejected.StandardError : "The request was rejected.");
        }

        return ApiResults.Json(
            new AppControlStarted(handle.RunId, id, request.Running),
            ApiJsonContext.Default.AppControlStarted,
            StatusCodes.Status202Accepted);
    }

    private static IResult UnknownApp()
    {
        return ApiResults.NotFound("unknown_app", "There is no managed application with this id.");
    }
}
