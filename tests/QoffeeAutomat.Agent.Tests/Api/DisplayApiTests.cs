using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using QoffeeAutomat.Agent.Api;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Platform.Simulated;

namespace QoffeeAutomat.Agent.Tests.Api;

/// <summary>The display profile endpoints (<c>/api/v1/displays</c>, D-054, T727) on the simulated three-monitor desktop.</summary>
[Trait("Category", "Api")]
public sealed class DisplayApiTests
{
    [Fact]
    public async Task Every_endpoint_requires_a_session()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        foreach ((HttpMethod method, string path) in new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/api/v1/displays/current"),
            (HttpMethod.Get, "/api/v1/displays/profiles"),
            (HttpMethod.Get, "/api/v1/displays/profiles/desk"),
            (HttpMethod.Put, "/api/v1/displays/profiles/desk"),
            (HttpMethod.Delete, "/api/v1/displays/profiles/desk"),
            (HttpMethod.Post, "/api/v1/displays/profiles/desk/apply"),
            (HttpMethod.Post, "/api/v1/displays/confirm"),
            (HttpMethod.Post, "/api/v1/displays/revert"),
        })
        {
            using HttpResponseMessage response = await host.SendAsync(method, path, anonymous: true);
            if (method == HttpMethod.Get)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            else
            {
                // A write without a session is refused before the endpoint runs, by the session or by the anti-forgery check.
                Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task Current_reports_the_live_topology_of_the_simulated_desktop()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage response = await host.GetAsync("/api/v1/displays/current");
        JsonNode node = await ApiAssert.JsonAsync(response);

        Assert.True(node["supported"]!.GetValue<bool>());
        Assert.False(node["pendingConfirmation"]!.GetValue<bool>());
        Assert.Null(node["activeProfileId"]);
        Assert.Null(node["revertInSeconds"]);

        JsonArray monitors = node["monitors"]!.AsArray();
        Assert.Equal(3, monitors.Count);
        JsonNode primary = monitors.Single(monitor => monitor!["devicePath"]!.GetValue<string>() == SimulatedDisplayConfigProvider.PrimaryPath)!;
        Assert.True(primary["enabled"]!.GetValue<bool>());
        Assert.True(primary["primary"]!.GetValue<bool>());
        Assert.Equal(2560, primary["width"]!.GetValue<int>());
        Assert.Equal(1440, primary["height"]!.GetValue<int>());
        Assert.Equal(144, primary["refreshRateHz"]!.GetValue<double>());
        Assert.True(primary["hdrEnabled"]!.GetValue<bool>());
        Assert.True(primary["hdrSupported"]!.GetValue<bool>());
        Assert.Contains(150, primary["supportedDpiScales"]!.AsArray().Select(scale => scale!.GetValue<int>()));

        JsonNode tv = monitors.Single(monitor => monitor!["devicePath"]!.GetValue<string>() == SimulatedDisplayConfigProvider.TvPath)!;
        Assert.False(tv["enabled"]!.GetValue<bool>());
        Assert.Equal(3840, tv["width"]!.GetValue<int>());
    }

    [Fact]
    public async Task Profiles_can_be_created_read_updated_and_deleted()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage empty = await host.GetAsync("/api/v1/displays/profiles");
        JsonNode emptyList = await ApiAssert.JsonAsync(empty);
        Assert.Empty(emptyList["profiles"]!.AsArray());

        using HttpResponseMessage created = await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson());
        JsonNode createdDoc = await ApiAssert.JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal("1", ApiAssert.ETag(created));
        Assert.Equal("/api/v1/displays/profiles/desk", created.Headers.Location?.ToString());
        Assert.Equal("desk", createdDoc["id"]!.GetValue<string>());
        Assert.Equal(3, createdDoc["monitors"]!.AsArray().Count);

        // The profile matches the live topology of the simulated desktop.
        using HttpResponseMessage list = await host.GetAsync("/api/v1/displays/profiles");
        JsonNode listNode = await ApiAssert.JsonAsync(list);
        Assert.Equal("desk", listNode["activeProfileId"]!.GetValue<string>());
        Assert.Single(listNode["profiles"]!.AsArray());

        using HttpResponseMessage read = await host.GetAsync("/api/v1/displays/profiles/desk");
        JsonNode readDoc = await ApiAssert.JsonAsync(read);
        Assert.Equal("1", ApiAssert.ETag(read));
        Assert.Equal("Desk", readDoc["name"]!.GetValue<string>());

        using HttpResponseMessage updated = await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson(name: "Desk setup"));
        JsonNode updatedDoc = await ApiAssert.JsonAsync(updated);
        Assert.Equal("2", ApiAssert.ETag(updated));
        Assert.Equal("Desk setup", updatedDoc["name"]!.GetValue<string>());

        using HttpResponseMessage stale = await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson(name: "Old"), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using HttpResponseMessage deleted = await host.DeleteAsync("/api/v1/displays/profiles/desk");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using HttpResponseMessage missing = await host.GetAsync("/api/v1/displays/profiles/desk");
        await ApiAssert.ProblemAsync(missing, HttpStatusCode.NotFound, "unknown_display_profile");
        using HttpResponseMessage deletedAgain = await host.DeleteAsync("/api/v1/displays/profiles/desk");
        await ApiAssert.ProblemAsync(deletedAgain, HttpStatusCode.NotFound, "unknown_display_profile");
    }

    [Fact]
    public async Task Invalid_profiles_are_rejected_with_json_pointers()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        // The id of the body must be the id of the URL.
        using HttpResponseMessage mismatch = await host.PutAsync("/api/v1/displays/profiles/other", DeskJson());
        JsonNode mismatchProblem = await ApiAssert.JsonAsync(mismatch, (HttpStatusCode)ApiResults.UnprocessableContent);
        Assert.Contains("/id", ApiAssert.ErrorPaths(mismatchProblem));

        // No monitor is enabled and a rotation is invalid.
        JsonNode broken = JsonNode.Parse(DeskJson())!;
        foreach (JsonNode? monitor in broken["monitors"]!.AsArray())
        {
            monitor!["enabled"] = false;
            monitor["primary"] = false;
        }

        broken["monitors"]![0]!["rotation"] = 45;
        using HttpResponseMessage invalid = await host.PutAsync("/api/v1/displays/profiles/desk", broken.ToJsonString());
        JsonNode invalidProblem = await ApiAssert.JsonAsync(invalid, (HttpStatusCode)ApiResults.UnprocessableContent);
        string[] paths = ApiAssert.ErrorPaths(invalidProblem);
        Assert.Contains("/monitors", paths);
        Assert.Contains("/monitors/0/rotation", paths);
    }

    [Fact]
    public async Task Apply_with_confirmation_can_be_confirmed_or_reverted()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        SimulatedDisplayConfigProvider simulated = host.Service<SimulatedPlatform>().Displays;
        (await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson())).Dispose();
        (await host.PutAsync("/api/v1/displays/profiles/tv", TvJson())).Dispose();

        // Applied with a safety net: the change waits for confirmation.
        using HttpResponseMessage applied = await host.PostAsync("/api/v1/displays/profiles/tv/apply", "{\"confirmSeconds\":30}");
        JsonNode appliedNode = await ApiAssert.JsonAsync(applied);
        Assert.True(appliedNode["applied"]!.GetValue<bool>());
        Assert.True(appliedNode["pendingConfirmation"]!.GetValue<bool>());
        Assert.InRange(appliedNode["revertInSeconds"]!.GetValue<int>(), 1, 30);
        Assert.Equal(1, simulated.ApplyCount);

        using HttpResponseMessage current = await host.GetAsync("/api/v1/displays/current");
        JsonNode currentNode = await ApiAssert.JsonAsync(current);
        Assert.Equal("tv", currentNode["activeProfileId"]!.GetValue<string>());
        Assert.True(currentNode["pendingConfirmation"]!.GetValue<bool>());

        using HttpResponseMessage reverted = await host.PostAsync("/api/v1/displays/revert");
        JsonNode revertedNode = await ApiAssert.JsonAsync(reverted);
        Assert.True(revertedNode["applied"]!.GetValue<bool>());
        Assert.False(revertedNode["pendingConfirmation"]!.GetValue<bool>());

        using HttpResponseMessage afterRevert = await host.GetAsync("/api/v1/displays/current");
        JsonNode afterRevertNode = await ApiAssert.JsonAsync(afterRevert);
        Assert.Equal("desk", afterRevertNode["activeProfileId"]!.GetValue<string>());
        Assert.False(afterRevertNode["pendingConfirmation"]!.GetValue<bool>());

        // Applied again and confirmed: it stays.
        (await host.PostAsync("/api/v1/displays/profiles/tv/apply", "{\"confirmSeconds\":30}")).Dispose();
        using HttpResponseMessage confirmed = await host.PostAsync("/api/v1/displays/confirm");
        JsonNode confirmedNode = await ApiAssert.JsonAsync(confirmed);
        Assert.True(confirmedNode["applied"]!.GetValue<bool>());
        Assert.False(confirmedNode["pendingConfirmation"]!.GetValue<bool>());

        using HttpResponseMessage afterConfirm = await host.GetAsync("/api/v1/displays/current");
        JsonNode afterConfirmNode = await ApiAssert.JsonAsync(afterConfirm);
        Assert.Equal("tv", afterConfirmNode["activeProfileId"]!.GetValue<string>());

        // Nothing is pending any more.
        using HttpResponseMessage confirmAgain = await host.PostAsync("/api/v1/displays/confirm");
        await ApiAssert.ProblemAsync(confirmAgain, HttpStatusCode.Conflict, "nothing_pending");
        using HttpResponseMessage revertAgain = await host.PostAsync("/api/v1/displays/revert");
        await ApiAssert.ProblemAsync(revertAgain, HttpStatusCode.Conflict, "nothing_pending");
    }

    [Fact]
    public async Task Apply_without_a_body_applies_for_good_and_bad_requests_are_refused()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        (await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson())).Dispose();
        (await host.PutAsync("/api/v1/displays/profiles/tv", TvJson())).Dispose();
        (await host.PutAsync("/api/v1/displays/profiles/off", DeskJson("off", enabled: false))).Dispose();

        using HttpResponseMessage applied = await host.PostAsync("/api/v1/displays/profiles/tv/apply");
        JsonNode appliedNode = await ApiAssert.JsonAsync(applied);
        Assert.True(appliedNode["applied"]!.GetValue<bool>());
        Assert.False(appliedNode["pendingConfirmation"]!.GetValue<bool>());

        using HttpResponseMessage unknown = await host.PostAsync("/api/v1/displays/profiles/missing/apply");
        await ApiAssert.ProblemAsync(unknown, HttpStatusCode.NotFound, "unknown_display_profile");

        using HttpResponseMessage disabled = await host.PostAsync("/api/v1/displays/profiles/off/apply");
        await ApiAssert.ProblemAsync(disabled, HttpStatusCode.Conflict, "invalid_vars");

        using HttpResponseMessage tooShort = await host.PostAsync("/api/v1/displays/profiles/desk/apply", "{\"confirmSeconds\":2}");
        JsonNode tooShortProblem = await ApiAssert.JsonAsync(tooShort, (HttpStatusCode)ApiResults.UnprocessableContent);
        Assert.Contains("/confirmSeconds", ApiAssert.ErrorPaths(tooShortProblem));

        host.Service<SimulatedPlatform>().Displays.FailNextApply("The driver said no.");
        using HttpResponseMessage failed = await host.PostAsync("/api/v1/displays/profiles/desk/apply", "{\"confirmSeconds\":15}");
        await ApiAssert.ProblemAsync(failed, HttpStatusCode.Conflict, "internal");

        using HttpResponseMessage current = await host.GetAsync("/api/v1/displays/current");
        JsonNode currentNode = await ApiAssert.JsonAsync(current);
        Assert.False(currentNode["pendingConfirmation"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Saved_profiles_are_announced_as_a_select_command_with_a_profile_metric()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        ManifestService manifest = host.Service<ManifestService>();
        Assert.DoesNotContain(manifest.Current.Commands, command => command.Id == DisplayNames.CommandId);

        (await host.PutAsync("/api/v1/displays/profiles/desk", DeskJson())).Dispose();
        (await host.PutAsync("/api/v1/displays/profiles/tv", TvJson())).Dispose();

        await WaitUntilAsync(() =>
            manifest.Current.Commands.Any(command => command.Id == DisplayNames.CommandId && command.Control?.Type == "select")
            && manifest.Current.Metrics.Any(metric => metric.Id == DisplayNames.MetricId));

        CommandDescriptor command = Assert.Single(manifest.Current.Commands, c => c.Id == DisplayNames.CommandId);
        Assert.Equal(DisplayNames.MetricId, command.Control?.StateMetric);
        Assert.Equal(["desk", "tv"], Assert.Single(command.Vars!).Options);
        Assert.Contains(manifest.Current.Metrics, metric => metric.Id == DisplayNames.MetricId && metric.ValueType == "enum");

        (await host.DeleteAsync("/api/v1/displays/profiles/desk")).Dispose();
        (await host.DeleteAsync("/api/v1/displays/profiles/tv")).Dispose();
        await WaitUntilAsync(() => !manifest.Current.Commands.Any(c => c.Id == DisplayNames.CommandId));
        Assert.DoesNotContain(manifest.Current.Commands, c => c.Id == DisplayNames.CommandId);
    }

    private static string DeskJson(string id = "desk", string name = "Desk", bool enabled = true)
    {
        List<DisplayMonitorLive> desktop = SimulatedDisplayConfigProvider.DefaultDesktop();
        return Serialize(new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            name,
            [desktop[0].ToConfig(), desktop[1].ToConfig(), desktop[2].ToConfig()],
            Enabled: enabled));
    }

    private static string TvJson()
    {
        List<DisplayMonitorLive> desktop = SimulatedDisplayConfigProvider.DefaultDesktop();
        return Serialize(new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            "tv",
            "TV",
            [
                desktop[0].ToConfig() with { Enabled = false, Primary = false },
                desktop[1].ToConfig() with { Enabled = false, Primary = false },
                desktop[2].ToConfig() with { Enabled = true, Primary = true, X = 0, Y = 0 },
            ]));
    }

    private static string Serialize(DisplayProfileDocument document)
    {
        return JsonSerializer.Serialize(document, ApiDocumentJsonContext.Default.DisplayProfileDocument);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }
    }
}
