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

/// <summary>The G-Helper endpoints (<c>/api/v1/ghelper</c>, D-057, T728) on the simulated G-Helper.</summary>
[Trait("Category", "Api")]
public sealed class GHelperApiTests
{
    [Fact]
    public async Task Every_endpoint_requires_a_session()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        foreach ((HttpMethod method, string path) in new (HttpMethod, string)[]
        {
            (HttpMethod.Get, "/api/v1/ghelper/status"),
            (HttpMethod.Get, "/api/v1/ghelper/config"),
            (HttpMethod.Get, "/api/v1/ghelper/profiles"),
            (HttpMethod.Get, "/api/v1/ghelper/profiles/turbo"),
            (HttpMethod.Put, "/api/v1/ghelper/profiles/turbo"),
            (HttpMethod.Delete, "/api/v1/ghelper/profiles/turbo"),
            (HttpMethod.Post, "/api/v1/ghelper/profiles/turbo/apply"),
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
    public async Task Status_and_config_report_the_live_settings()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage response = await host.GetAsync("/api/v1/ghelper/status");
        JsonNode status = await ApiAssert.JsonAsync(response);
        foreach (string member in new[] { "supported", "available", "installed", "running", "configReadable" })
        {
            Assert.True(status[member]!.GetValue<bool>(), member);
        }

        Assert.Equal(SimulatedGHelperProvider.ExePath, status["exePath"]!.GetValue<string>());
        Assert.Null(status["activeProfileId"]);

        using HttpResponseMessage configResponse = await host.GetAsync("/api/v1/ghelper/config");
        JsonNode config = await ApiAssert.JsonAsync(configResponse);
        Assert.Equal(0, config["settings"]!["performanceMode"]!.GetValue<int>());
        Assert.Equal(100, config["settings"]!["chargeLimitPercent"]!.GetValue<int>());
        Assert.NotNull(config["extraConfig"]!["fan_profile_cpu_0"]);
        Assert.Equal("dark", config["config"]!["ui_mode"]!.GetValue<string>());

        host.Service<SimulatedPlatform>().GHelper.SetAvailable(false);
        using HttpResponseMessage unavailable = await host.GetAsync("/api/v1/ghelper/config");
        await ApiAssert.ProblemAsync(unavailable, HttpStatusCode.Conflict, "ghelper_config_unavailable");
    }

    [Fact]
    public async Task Profiles_can_be_created_read_updated_and_deleted()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage empty = await host.GetAsync("/api/v1/ghelper/profiles");
        Assert.Empty((await ApiAssert.JsonAsync(empty))["profiles"]!.AsArray());

        using HttpResponseMessage created = await host.PutAsync("/api/v1/ghelper/profiles/turbo", TurboJson());
        JsonNode createdDoc = await ApiAssert.JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal("1", ApiAssert.ETag(created));
        Assert.Equal("/api/v1/ghelper/profiles/turbo", created.Headers.Location?.ToString());
        Assert.Equal("light", createdDoc["extraConfig"]!["ui_mode"]!.GetValue<string>());

        using HttpResponseMessage updated = await host.PutAsync("/api/v1/ghelper/profiles/turbo", TurboJson(name: "Full power"));
        Assert.Equal("Full power", (await ApiAssert.JsonAsync(updated))["name"]!.GetValue<string>());
        Assert.Equal("2", ApiAssert.ETag(updated));

        using HttpResponseMessage read = await host.GetAsync("/api/v1/ghelper/profiles/turbo");
        Assert.Equal("Full power", (await ApiAssert.JsonAsync(read))["name"]!.GetValue<string>());
        Assert.Equal("2", ApiAssert.ETag(read));

        using HttpResponseMessage stale = await host.PutAsync("/api/v1/ghelper/profiles/turbo", TurboJson(name: "Old"), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using HttpResponseMessage deleted = await host.DeleteAsync("/api/v1/ghelper/profiles/turbo");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using HttpResponseMessage missing = await host.GetAsync("/api/v1/ghelper/profiles/turbo");
        await ApiAssert.ProblemAsync(missing, HttpStatusCode.NotFound, "unknown_ghelper_profile");
        using HttpResponseMessage deletedAgain = await host.DeleteAsync("/api/v1/ghelper/profiles/turbo");
        await ApiAssert.ProblemAsync(deletedAgain, HttpStatusCode.NotFound, "unknown_ghelper_profile");
    }

    [Fact]
    public async Task Invalid_profiles_are_rejected_with_json_pointers()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage mismatch = await host.PutAsync("/api/v1/ghelper/profiles/other", TurboJson());
        Assert.Contains("/id", ApiAssert.ErrorPaths(await ApiAssert.JsonAsync(mismatch, (HttpStatusCode)ApiResults.UnprocessableContent)));

        JsonNode broken = JsonNode.Parse(TurboJson())!;
        broken["settings"]!["chargeLimitPercent"] = 10;
        broken["extraConfig"]!["performance_mode"] = 2;
        using HttpResponseMessage invalid = await host.PutAsync("/api/v1/ghelper/profiles/turbo", broken.ToJsonString());
        string[] paths = ApiAssert.ErrorPaths(await ApiAssert.JsonAsync(invalid, (HttpStatusCode)ApiResults.UnprocessableContent));
        Assert.Contains("/settings/chargeLimitPercent", paths);
        Assert.Contains("/extraConfig/performance_mode", paths);
    }

    [Fact]
    public async Task Apply_restarts_G_Helper_and_failures_are_problems()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        SimulatedGHelperProvider simulated = host.Service<SimulatedPlatform>().GHelper;
        (await host.PutAsync("/api/v1/ghelper/profiles/turbo", TurboJson())).Dispose();
        (await host.PutAsync("/api/v1/ghelper/profiles/off", TurboJson("off", enabled: false))).Dispose();

        using HttpResponseMessage applied = await host.PostAsync("/api/v1/ghelper/profiles/turbo/apply");
        JsonNode result = await ApiAssert.JsonAsync(applied);
        Assert.True(result["applied"]!.GetValue<bool>());
        Assert.Equal("restart", result["mode"]!.GetValue<string>());
        Assert.Equal(1, simulated.RestartCount);

        using HttpResponseMessage list = await host.GetAsync("/api/v1/ghelper/profiles");
        Assert.Equal("turbo", (await ApiAssert.JsonAsync(list))["activeProfileId"]!.GetValue<string>());

        using HttpResponseMessage unknown = await host.PostAsync("/api/v1/ghelper/profiles/missing/apply");
        await ApiAssert.ProblemAsync(unknown, HttpStatusCode.NotFound, "unknown_ghelper_profile");
        using HttpResponseMessage disabled = await host.PostAsync("/api/v1/ghelper/profiles/off/apply");
        await ApiAssert.ProblemAsync(disabled, HttpStatusCode.Conflict, "invalid_vars");

        simulated.FailNextApply("G-Helper did not start again.");
        using HttpResponseMessage failed = await host.PostAsync("/api/v1/ghelper/profiles/turbo/apply");
        await ApiAssert.ProblemAsync(failed, HttpStatusCode.Conflict, "internal");

        simulated.SetAvailable(false);
        using HttpResponseMessage nobody = await host.PostAsync("/api/v1/ghelper/profiles/turbo/apply");
        await ApiAssert.ProblemAsync(nobody, HttpStatusCode.Conflict, "no_session");
    }

    [Fact]
    public async Task Saved_profiles_are_announced_as_a_select_command_with_a_profile_metric()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        ManifestService manifest = host.Service<ManifestService>();
        Assert.DoesNotContain(manifest.Current.Commands, command => command.Id == GHelperNames.CommandId);

        (await host.PutAsync("/api/v1/ghelper/profiles/turbo", TurboJson())).Dispose();
        await WaitUntilAsync(() =>
            manifest.Current.Commands.Any(command => command.Id == GHelperNames.CommandId)
            && manifest.Current.Metrics.Any(metric => metric.Id == GHelperNames.MetricId));

        CommandDescriptor command = Assert.Single(manifest.Current.Commands, c => c.Id == GHelperNames.CommandId);
        Assert.Equal(("select", GHelperNames.MetricId), (command.Control!.Type, command.Control.StateMetric));
        Assert.Equal(["turbo"], Assert.Single(command.Vars!).Options);
        Assert.Contains(manifest.Current.Metrics, metric => metric.Id == GHelperNames.MetricId && metric.ValueType == "enum");

        (await host.DeleteAsync("/api/v1/ghelper/profiles/turbo")).Dispose();
        await WaitUntilAsync(() => !manifest.Current.Commands.Any(c => c.Id == GHelperNames.CommandId));
        Assert.DoesNotContain(manifest.Current.Commands, c => c.Id == GHelperNames.CommandId);
    }

    private static string TurboJson(string id = "turbo", string name = "Turbo", bool enabled = true)
    {
        return JsonSerializer.Serialize(
            new GHelperProfileDocument(
                DocumentSchema.CurrentVersion,
                id,
                name,
                new GHelperProfileSettings(PerformanceMode: 1),
                new Dictionary<string, JsonElement> { ["ui_mode"] = JsonElement.Parse("\"light\"") },
                Enabled: enabled),
            ApiDocumentJsonContext.Default.GHelperProfileDocument);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !condition())
        {
            await Task.Delay(25);
        }
    }
}
