using System.Net;
using System.Text.Json.Nodes;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Platform.Simulated;

namespace QoffeeAutomat.Agent.Tests.Api;

/// <summary>The managed application endpoints (<c>/api/v1/apps</c>, D-052, T721).</summary>
[Trait("Category", "Api")]
public sealed class AppApiTests
{
    private const string AppId = "spotify";

    private static string AppJson(string id = AppId, string name = "Spotify", bool enabled = true, bool exposeToHa = true) => $$"""
        {
          "schemaVersion": 1,
          "id": "{{id}}",
          "name": "{{name}}",
          "enabled": {{(enabled ? "true" : "false")}},
          "exposeToHa": {{(exposeToHa ? "true" : "false")}},
          "executable": "C:\\Apps\\Spotify\\Spotify.exe",
          "args": ["--minimized"],
          "runAs": "user",
          "stopMode": "graceful_then_kill",
          "stopTimeoutSeconds": 5
        }
        """;

    [Fact]
    public async Task Crud_and_control_lifecycle_updates_live_state_and_manifest()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        ManifestService manifest = host.Service<ManifestService>();

        // Anonymous request rejected.
        using HttpResponseMessage anonymous = await host.SendAsync(HttpMethod.Get, "/api/v1/apps", anonymous: true);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        // Initially empty.
        using HttpResponseMessage emptyList = await host.GetAsync("/api/v1/apps");
        JsonNode emptyNode = await ApiAssert.JsonAsync(emptyList);
        Assert.Empty(emptyNode["apps"]!.AsArray());

        // Create via PUT.
        using HttpResponseMessage created = await host.PutAsync("/api/v1/apps/" + AppId, AppJson());
        JsonNode createdDoc = await ApiAssert.JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal("1", ApiAssert.ETag(created));
        Assert.Equal(AppId, createdDoc["id"]!.GetValue<string>());

        // Manifest includes generated switch command and running metric (AppEngine updates MetricEngine asynchronously via ConfigStore).
        await WaitUntilAsync(() =>
            manifest.Current.Commands.Any(c => c.Id == "app_spotify" && c.Control?.Type == "switch")
            && manifest.Current.Metrics.Any(m => m.Id == "app.spotify.running" && m.Kind == "binary_sensor"));
        Assert.Contains(manifest.Current.Commands, c => c.Id == "app_spotify" && c.Control?.Type == "switch");
        Assert.Contains(manifest.Current.Metrics, m => m.Id == "app.spotify.running" && m.Kind == "binary_sensor");

        // List shows stopped state.
        using HttpResponseMessage list = await host.GetAsync("/api/v1/apps");
        JsonNode listNode = await ApiAssert.JsonAsync(list);
        JsonNode item = Assert.Single(listNode["apps"]!.AsArray())!;
        Assert.False(item["state"]!["running"]!.GetValue<bool>());
        Assert.Equal("Spotify", item["state"]!["effectiveProcessName"]!.GetValue<string>());

        // Start via POST /control.
        using HttpResponseMessage startResp = await host.PostAsync("/api/v1/apps/" + AppId + "/control", "{\"running\":true}");
        JsonNode started = await ApiAssert.JsonAsync(startResp, HttpStatusCode.Accepted);
        string startRunId = started["runId"]!.GetValue<string>();
        await WaitForRunFinishedAsync(host, startRunId);

        using HttpResponseMessage runningItemResp = await host.GetAsync("/api/v1/apps/" + AppId);
        JsonNode runningItem = await ApiAssert.JsonAsync(runningItemResp);
        Assert.True(runningItem["state"]!["running"]!.GetValue<bool>());
        Assert.Equal("1", ApiAssert.ETag(runningItemResp));

        // Stop via POST /control.
        using HttpResponseMessage stopResp = await host.PostAsync("/api/v1/apps/" + AppId + "/control", "{\"running\":false}");
        JsonNode stopped = await ApiAssert.JsonAsync(stopResp, HttpStatusCode.Accepted);
        await WaitForRunFinishedAsync(host, stopped["runId"]!.GetValue<string>());

        using HttpResponseMessage stoppedItemResp = await host.GetAsync("/api/v1/apps/" + AppId);
        JsonNode stoppedItem = await ApiAssert.JsonAsync(stoppedItemResp);
        Assert.False(stoppedItem["state"]!["running"]!.GetValue<bool>());

        // Update via PUT.
        using HttpResponseMessage updated = await host.PutAsync("/api/v1/apps/" + AppId, AppJson(name: "Spotify Desktop"));
        JsonNode updatedDoc = await ApiAssert.JsonAsync(updated);
        Assert.Equal("2", ApiAssert.ETag(updated));
        Assert.Equal("Spotify Desktop", updatedDoc["name"]!.GetValue<string>());

        // Stale If-Match rejected with 412.
        using HttpResponseMessage stale = await host.PutAsync("/api/v1/apps/" + AppId, AppJson(name: "Old"), ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        // Delete.
        using HttpResponseMessage deleted = await host.DeleteAsync("/api/v1/apps/" + AppId);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await WaitUntilAsync(() => !manifest.Current.Commands.Any(c => c.Id == "app_spotify"));
        Assert.DoesNotContain(manifest.Current.Commands, c => c.Id == "app_spotify");

        using HttpResponseMessage missing = await host.GetAsync("/api/v1/apps/" + AppId);
        await ApiAssert.ProblemAsync(missing, HttpStatusCode.NotFound, "unknown_app");
    }

    [Fact]
    public async Task Control_rejects_unknown_or_disabled_app()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();

        using HttpResponseMessage unknown = await host.PostAsync("/api/v1/apps/missing/control", "{\"running\":true}");
        await ApiAssert.ProblemAsync(unknown, HttpStatusCode.NotFound, "unknown_app");

        using HttpResponseMessage created = await host.PutAsync("/api/v1/apps/disabled", AppJson("disabled", "Disabled", enabled: false));
        await ApiAssert.JsonAsync(created, HttpStatusCode.Created);

        using HttpResponseMessage refused = await host.PostAsync("/api/v1/apps/disabled/control", "{\"running\":true}");
        await ApiAssert.ProblemAsync(refused, HttpStatusCode.Conflict, "command_disabled");
    }

    [Fact]
    public async Task Running_processes_are_listed_sorted_distinct_without_exe_and_require_authentication()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        SimulatedPlatform platform = host.Service<SimulatedPlatform>();
        platform.Processes.MarkStarted("zeta");
        platform.Processes.MarkStarted(@"C:\Apps\Alpha.exe");
        platform.Processes.MarkStarted("beta.exe");
        platform.Processes.MarkStarted("BETA");

        using HttpResponseMessage anonymous = await host.SendAsync(HttpMethod.Get, "/api/v1/apps/processes", anonymous: true);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using HttpResponseMessage response = await host.GetAsync("/api/v1/apps/processes");
        JsonNode node = await ApiAssert.JsonAsync(response);
        string[] names = [.. node["processes"]!.AsArray().Select(item => item!.GetValue<string>())];
        Assert.Equal(["Alpha", "beta", "zeta"], names);
    }

    [Fact]
    public async Task Saving_normalizes_quoted_executable_and_exe_process_name()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync();
        string json = AppJson("quoted", "Quoted")
            .Replace("\"C:\\\\Apps\\\\Spotify\\\\Spotify.exe\"", "\"\\\"C:\\\\Program Files\\\\Spotify\\\\Spotify.exe\\\"\"", StringComparison.Ordinal)
            .Replace("\"runAs\"", "\"processName\": \"\\\"Spotify.EXE\\\"\", \"runAs\"", StringComparison.Ordinal);

        using HttpResponseMessage created = await host.PutAsync("/api/v1/apps/quoted", json);
        JsonNode doc = await ApiAssert.JsonAsync(created, HttpStatusCode.Created);

        Assert.Equal(@"C:\Program Files\Spotify\Spotify.exe", doc["executable"]!.GetValue<string>());
        Assert.Equal("Spotify", doc["processName"]!.GetValue<string>());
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

    private static async Task WaitForRunFinishedAsync(ApiTestHost host, string runId)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using HttpResponseMessage response = await host.GetAsync("/api/v1/runs/" + runId);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                JsonNode run = await ApiAssert.JsonAsync(response);
                string? state = run["state"]?.GetValue<string>();
                if (state is "finished" or "failed" or "rejected" or "cancelled" or "timeout")
                {
                    Assert.True(run["succeeded"]!.GetValue<bool>(), run["standardError"]?.GetValue<string>());
                    return;
                }
            }

            await Task.Delay(25);
        }

        Assert.Fail($"Run '{runId}' did not complete in time.");
    }
}
