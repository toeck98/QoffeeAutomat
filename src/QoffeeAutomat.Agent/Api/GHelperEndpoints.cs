using QoffeeAutomat.Agent.Api.OpenApi;
using QoffeeAutomat.Agent.Hub.ConfigSync;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.Validation;

namespace QoffeeAutomat.Agent.Api;

/// <summary>
/// The G-Helper endpoints of the management API (PLAN.md S08, D-057, T728): what was detected, the live settings for taking them over, CRUD for
/// profiles and applying a profile.
/// </summary>
public static class GHelperEndpoints
{
    /// <summary>The largest G-Helper profile document body that is read.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    private const string Tag = "G-Helper";

    /// <summary>Maps the endpoints below <c>/api/v1/ghelper</c>.</summary>
    /// <param name="api">The <c>/api/v1</c> group.</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/ghelper/status", GetStatusAsync)
            .Describe(Tag, "getGHelperStatus", "Tells whether G-Helper was found on this PC, whether it runs and which profile is active.")
            .Returns<GHelperStatus>();
        api.MapGet("/ghelper/config", GetConfigAsync)
            .Describe(Tag, "getGHelperConfig", "Reads the live settings of G-Helper so that a profile can take them over.")
            .Returns<GHelperConfigSnapshot>()
            .Fails(StatusCodes.Status409Conflict);
        api.MapGet("/ghelper/profiles", ListProfilesAsync)
            .Describe(Tag, "listGHelperProfiles", "Lists all G-Helper profiles with the active one.")
            .Returns<GHelperProfileList>();
        api.MapGet("/ghelper/profiles/{id}", GetProfile)
            .Describe(Tag, "getGHelperProfile", "Reads a G-Helper profile; the ETag is its revision.")
            .Returns<GHelperProfileDocument>()
            .Fails(StatusCodes.Status404NotFound);
        api.MapPut("/ghelper/profiles/{id}", SaveProfileAsync)
            .GuardsLocalConfig(LocalConfigArea.GHelper)
            .Describe(Tag, "saveGHelperProfile", "Creates or replaces a G-Helper profile.")
            .Takes<GHelperProfileDocument>()
            .Returns<GHelperProfileDocument>()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, ApiResults.UnprocessableContent);
        api.MapDelete("/ghelper/profiles/{id}", DeleteProfileAsync)
            .GuardsLocalConfig(LocalConfigArea.GHelper)
            .Describe(Tag, "deleteGHelperProfile", "Deletes a G-Helper profile; its earlier revisions are kept.")
            .ReturnsNothing()
            .HonoursIfMatch()
            .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound);
        api.MapPost("/ghelper/profiles/{id}/apply", ApplyProfileAsync)
            .Describe(Tag, "applyGHelperProfile", "Applies a G-Helper profile, by restarting G-Helper or live, as the profile asks for.")
            .Returns<GHelperApplyResult>()
            .Fails(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> GetStatusAsync(GHelperProfileEngine ghelper, CancellationToken cancellationToken)
    {
        return ApiResults.Json(await ghelper.GetStatusAsync(cancellationToken).ConfigureAwait(false), ApiJsonContext.Default.GHelperStatus);
    }

    private static async Task<IResult> GetConfigAsync(GHelperProfileEngine ghelper, CancellationToken cancellationToken)
    {
        (GHelperConfigSnapshot? config, string? problem) = await ghelper.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        return config is null
            ? ApiResults.Problem(StatusCodes.Status409Conflict, "ghelper_config_unavailable", problem ?? "The configuration of G-Helper cannot be read.")
            : ApiResults.Json(config, ApiDocumentJsonContext.Default.GHelperConfigSnapshot);
    }

    private static async Task<IResult> ListProfilesAsync(GHelperProfileEngine ghelper, CancellationToken cancellationToken)
    {
        GHelperStatus status = await ghelper.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return ApiResults.Json(new GHelperProfileList(ghelper.Profiles, status.ActiveProfileId), ApiDocumentJsonContext.Default.GHelperProfileList);
    }

    private static IResult GetProfile(string id, GHelperProfileEngine ghelper, HttpContext context)
    {
        GHelperProfileDocument? profile = ghelper.Find(id);
        if (profile is null)
        {
            return UnknownProfile();
        }

        ApiETag.Set(context.Response, ApiETag.ForRevision(profile.Revision));
        return ApiResults.Json(profile, ApiDocumentJsonContext.Default.GHelperProfileDocument);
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

        (GHelperProfileDocument? profile, IResult? failure) = await ApiResults.ReadBodyAsync(
            context.Request, ApiDocumentJsonContext.Default.GHelperProfileDocument, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return failure!;
        }

        if (!string.Equals(profile.Id, id, StringComparison.Ordinal))
        {
            return ApiResults.ValidationFailed([new ValidationError("/id", "mismatch", "The id of the document must be the id in the URL.")]);
        }

        bool existed = config.Local.GetDocument<GHelperProfileDocument>(id) is not null;
        SaveResult<GHelperProfileDocument> saved = await config.Local.SaveAsync(profile, expected, cancellationToken).ConfigureAwait(false);
        return ApiDocuments.SaveOutcome(
            saved,
            ApiDocumentJsonContext.Default.GHelperProfileDocument,
            context,
            created: !existed,
            "/api/v1/ghelper/profiles/" + id);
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

        DeleteResult result = await config.Local.DeleteAsync<GHelperProfileDocument>(id, expected, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            ChangeStatus.Applied => Results.NoContent(),
            ChangeStatus.Conflict => ApiETag.Stale(result.CurrentRevision),
            _ => UnknownProfile(),
        };
    }

    private static async Task<IResult> ApplyProfileAsync(string id, GHelperProfileEngine ghelper, CancellationToken cancellationToken)
    {
        if (ghelper.Find(id) is null)
        {
            return UnknownProfile();
        }

        GHelperApplyResult result = await ghelper.ApplyProfileAsync(id, cancellationToken).ConfigureAwait(false);
        return result.Applied
            ? ApiResults.Json(result, ApiJsonContext.Default.GHelperApplyResult)
            : ApiResults.Problem(StatusCodes.Status409Conflict, result.ErrorCode ?? "ghelper_apply_failed", result.Message);
    }

    private static IResult UnknownProfile()
    {
        return ApiResults.NotFound("unknown_ghelper_profile", "There is no G-Helper profile with this id.");
    }
}
