using QoffeeAutomat.Agent.Api.OpenApi;
using QoffeeAutomat.Agent.Hub.ConfigSync;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Displays;
using QoffeeAutomat.Core.Validation;

namespace QoffeeAutomat.Agent.Api;

/// <summary>
/// The display profile endpoints of the management API (PLAN.md S08, D-054, T727): the live topology, CRUD for profiles, applying a profile
/// with an optional timed confirmation, and confirming or reverting a change that waits for confirmation.
/// </summary>
public static class DisplayEndpoints
{
    /// <summary>The largest display profile document body that is read.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    private const string Tag = "Displays";

    /// <summary>Maps the endpoints below <c>/api/v1/displays</c>.</summary>
    /// <param name="api">The <c>/api/v1</c> group.</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/displays/current", GetCurrentAsync)
            .Describe(Tag, "getCurrentDisplays", "Reads the live monitor topology with the matching profile and the state of a pending confirmation.")
            .Returns<DisplayTopologySnapshot>();
        api.MapGet("/displays/profiles", ListProfilesAsync)
            .Describe(Tag, "listDisplayProfiles", "Lists all display profiles with the one that matches the live topology.")
            .Returns<DisplayProfileList>();
        api.MapGet("/displays/profiles/{id}", GetProfile)
            .Describe(Tag, "getDisplayProfile", "Reads a display profile; the ETag is its revision.")
            .Returns<DisplayProfileDocument>()
            .Fails(StatusCodes.Status404NotFound);
        api.MapPut("/displays/profiles/{id}", SaveProfileAsync)
            .GuardsLocalConfig(LocalConfigArea.Display)
            .Describe(Tag, "saveDisplayProfile", "Creates or replaces a display profile.")
            .Takes<DisplayProfileDocument>()
            .Returns<DisplayProfileDocument>()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, ApiResults.UnprocessableContent);
        api.MapDelete("/displays/profiles/{id}", DeleteProfileAsync)
            .GuardsLocalConfig(LocalConfigArea.Display)
            .Describe(Tag, "deleteDisplayProfile", "Deletes a display profile; its earlier revisions are kept.")
            .ReturnsNothing()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound);
        api.MapPost("/displays/profiles/{id}/apply", ApplyProfileAsync)
            .Describe(Tag, "applyDisplayProfile", "Applies a display profile; with confirmSeconds the change is reverted unless it is confirmed in time.")
            .Takes<DisplayApplyRequest>(optional: true)
            .Returns<DisplayApplyResult>()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, ApiResults.UnprocessableContent);
        api.MapPost("/displays/confirm", ConfirmAsync)
            .Describe(Tag, "confirmDisplayChange", "Keeps the display change that waits for confirmation.")
            .Returns<DisplayApplyResult>()
            .Fails(StatusCodes.Status409Conflict);
        api.MapPost("/displays/revert", RevertAsync)
            .Describe(Tag, "revertDisplayChange", "Restores the display configuration of before the change that waits for confirmation.")
            .Returns<DisplayApplyResult>()
            .Fails(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> GetCurrentAsync(DisplayProfileEngine displays, CancellationToken cancellationToken)
    {
        DisplayTopologySnapshot snapshot = await displays.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        return ApiResults.Json(snapshot, ApiJsonContext.Default.DisplayTopologySnapshot);
    }

    private static async Task<IResult> ListProfilesAsync(DisplayProfileEngine displays, CancellationToken cancellationToken)
    {
        DisplayTopologySnapshot snapshot = await displays.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        var list = new DisplayProfileList(
            displays.Profiles,
            snapshot.ActiveProfileId,
            snapshot.PendingConfirmation,
            snapshot.RevertInSeconds);
        return ApiResults.Json(list, ApiDocumentJsonContext.Default.DisplayProfileList);
    }

    private static IResult GetProfile(string id, DisplayProfileEngine displays, HttpContext context)
    {
        DisplayProfileDocument? profile = displays.Find(id);
        if (profile is null)
        {
            return UnknownProfile();
        }

        ApiETag.Set(context.Response, ApiETag.ForRevision(profile.Revision));
        return ApiResults.Json(profile, ApiDocumentJsonContext.Default.DisplayProfileDocument);
    }

    private static async Task<IResult> SaveProfileAsync(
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

        (DisplayProfileDocument? profile, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiDocumentJsonContext.Default.DisplayProfileDocument, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return failure!;
        }

        if (!string.Equals(profile.Id, id, StringComparison.Ordinal))
        {
            return ApiResults.ValidationFailed([new ValidationError("/id", "mismatch", "The id of the document must be the id in the URL.")]);
        }

        bool existed = config.Local.GetDocument<DisplayProfileDocument>(id) is not null;
        SaveResult<DisplayProfileDocument> saved = await config.Local.SaveAsync(profile, expected, cancellationToken).ConfigureAwait(false);
        return ApiDocuments.SaveOutcome(
            saved,
            ApiDocumentJsonContext.Default.DisplayProfileDocument,
            context,
            created: !existed,
            "/api/v1/displays/profiles/" + id);
    }

    private static async Task<IResult> DeleteProfileAsync(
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

        DeleteResult result = await config.Local.DeleteAsync<DisplayProfileDocument>(id, expected, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            ChangeStatus.Applied => Results.NoContent(),
            ChangeStatus.Conflict => ApiETag.Stale(result.CurrentRevision),
            _ => UnknownProfile(),
        };
    }

    private static async Task<IResult> ApplyProfileAsync(
        string id,
        HttpContext context,
        DisplayProfileEngine displays,
        CancellationToken cancellationToken)
    {
        if (displays.Find(id) is null)
        {
            return UnknownProfile();
        }

        (DisplayApplyRequest? request, IResult? failure) = await ApiResults.ReadOptionalBodyAsync(
            context.Request, ApiJsonContext.Default.DisplayApplyRequest, 4 * 1024, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        int? confirmSeconds = request?.ConfirmSeconds;
        if (confirmSeconds is { } seconds
            && seconds != 0
            && (seconds < DisplayNames.MinConfirmSeconds || seconds > DisplayNames.MaxConfirmSeconds))
        {
            return ApiResults.ValidationFailed(
                [new ValidationError("/confirmSeconds", ValidationCodes.Range, $"confirmSeconds must be 0 or between {DisplayNames.MinConfirmSeconds} and {DisplayNames.MaxConfirmSeconds}.")]);
        }

        DisplayApplyResult result = await displays.ApplyProfileAsync(id, confirmSeconds, cancellationToken).ConfigureAwait(false);
        return Outcome(result);
    }

    private static async Task<IResult> ConfirmAsync(DisplayProfileEngine displays, CancellationToken cancellationToken)
    {
        return Outcome(await displays.ConfirmPendingAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> RevertAsync(DisplayProfileEngine displays, CancellationToken cancellationToken)
    {
        return Outcome(await displays.RevertPendingAsync(cancellationToken).ConfigureAwait(false));
    }

    private static IResult Outcome(DisplayApplyResult result)
    {
        return result.Applied
            ? ApiResults.Json(result, ApiJsonContext.Default.DisplayApplyResult)
            : ApiResults.Problem(StatusCodes.Status409Conflict, result.ErrorCode ?? "nothing_pending", result.Message);
    }

    private static IResult UnknownProfile()
    {
        return ApiResults.NotFound("unknown_display_profile", "There is no display profile with this id.");
    }
}
