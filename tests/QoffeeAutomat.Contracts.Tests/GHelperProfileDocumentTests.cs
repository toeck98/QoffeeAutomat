using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Session;

namespace QoffeeAutomat.Contracts.Tests;

/// <summary>Contracts tests for G-Helper profiles (<see cref="GHelperProfileDocument"/>, <see cref="GHelperNames"/>, the session messages, D-058, T728).</summary>
public sealed class GHelperProfileDocumentTests
{
    [Fact]
    public void Round_trip_serialization_uses_camel_case_and_omits_nulls()
    {
        var document = new GHelperProfileDocument(
            DocumentSchema.CurrentVersion,
            "turbo",
            "Turbo",
            new GHelperProfileSettings(PerformanceMode: 1, ChargeLimitPercent: 80, PowerLimits: new GHelperPowerLimits(90), KeyboardColor: "#FF8000"),
            Members("""{ "fan_profile_cpu_1": "1E-2D", "auto_apply_1": 1, "old_key": null }"""),
            Icon: "mdi:rocket-launch");

        string json = JsonSerializer.Serialize(document, ConfigJsonContext.Default.GHelperProfileDocument);
        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"applyMode\": \"restart\"", json, StringComparison.Ordinal);
        Assert.Contains("\"fallbackToRestart\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"performanceMode\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"sustainedWatts\": 90", json, StringComparison.Ordinal);
        Assert.Contains("\"fan_profile_cpu_1\": \"1E-2D\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"gpuMode\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"isEmpty\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"revision\"", json, StringComparison.Ordinal);

        GHelperProfileDocument decoded = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.GHelperProfileDocument)!;
        Assert.Equal(document.Settings, decoded.Settings);
        Assert.Equal(["fan_profile_cpu_1", "auto_apply_1", "old_key"], decoded.ExtraConfig!.Keys);

        // Null is a value here: it removes the key from the configuration of G-Helper.
        Assert.Equal(JsonValueKind.Null, decoded.ExtraConfig["old_key"].ValueKind);
    }

    [Fact]
    public void Missing_optional_members_read_as_defaults()
    {
        GHelperProfileDocument document = JsonSerializer.Deserialize(
            """{ "schemaVersion": 1, "id": "quiet", "name": "Quiet", "settings": { "performanceMode": 2 } }""",
            ConfigJsonContext.Default.GHelperProfileDocument)!;

        Assert.True(document is { Enabled: true, ExposeToHa: true, FallbackToRestart: true, ExtraConfig: null });
        Assert.Equal(GHelperApplyModes.Restart, document.ApplyMode);
        Assert.False(document.Settings!.IsEmpty);
        Assert.True(new GHelperProfileSettings().IsEmpty);
    }

    [Fact]
    public void Names_are_stable_on_the_wire()
    {
        Assert.Equal("agent_ghelper_profile", GHelperNames.CommandId);
        Assert.Equal("ghelper.profile", GHelperNames.MetricId);
        Assert.Equal("Profile", GHelperNames.Variable);
        Assert.Equal("ghelper.apply_profile", GHelperNames.ActionName);
        Assert.Equal("custom", GHelperNames.CustomProfileValue);
        Assert.Equal(["restart", "live"], GHelperApplyModes.All);
        Assert.Equal(["eco", "standard", "optimized"], GHelperGpuModes.All);
    }

    [Fact]
    public void Api_results_serialize_in_camel_case_without_derived_members()
    {
        var status = new GHelperStatus(true, true, true, false, true, true, new GHelperLiveCapability(true, false, "No charge limit."), GHelperSources.Task, ActiveProfileId: "turbo");
        string json = JsonSerializer.Serialize(status, ApiJsonContext.Default.GHelperStatus);

        Assert.Contains("\"configReadable\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"live\":{\"performanceMode\":true,\"chargeLimit\":false,\"message\":\"No charge limit.\"}", json, StringComparison.Ordinal);
        Assert.Contains("\"activeProfileId\":\"turbo\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("showInMenu", json, StringComparison.Ordinal);
        Assert.Equal(status, JsonSerializer.Deserialize(json, ApiJsonContext.Default.GHelperStatus));
    }

    [Fact]
    public void Session_messages_round_trip_with_snake_case_names()
    {
        const string exe = @"C:\Tools\GHelper.exe";
        Assert.Contains("\"t\":\"query_ghelper_request\"", Text(new SessionQueryGHelperRequestMessage("r1", exe)), StringComparison.Ordinal);
        Assert.Equal(exe, RoundTrip(new SessionQueryGHelperRequestMessage("r1", exe)).ExePath);

        var response = new SessionQueryGHelperResponseMessage("r1", true, 42, GHelperSources.Process, exe, Config: Members("""{ "charge_limit": 80 }"""));
        string json = Text(response);
        Assert.Contains("\"t\":\"query_ghelper_response\"", json, StringComparison.Ordinal);
        Assert.Contains("\"process_id\":42", json, StringComparison.Ordinal);
        Assert.Equal(80, RoundTrip(response).Config!["charge_limit"].GetInt32());

        // A change to null removes the member, so it must survive the pipe.
        SessionApplyGHelperRequestMessage apply = RoundTrip(new SessionApplyGHelperRequestMessage("r2", Members("""{ "charge_limit": 80, "old": null }""")));
        Assert.Equal(["charge_limit", "old"], apply.Changes.Keys);
        Assert.Equal(JsonValueKind.Null, apply.Changes["old"].ValueKind);

        var blocked = new SessionApplyGHelperResponseMessage("r2", false, "elevated", "elevation_unavailable", [42]);
        Assert.Contains("\"blocked_process_ids\":[42]", Text(blocked), StringComparison.Ordinal);
        Assert.Equal([42], RoundTrip(blocked).BlockedProcessIds);
    }

    private static Dictionary<string, JsonElement> Members(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(member => member.Name, member => member.Value.Clone(), StringComparer.Ordinal);
    }

    private static string Text(SessionMessage message)
    {
        return Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(message, SessionJsonContext.Default.SessionMessage));
    }

    private static T RoundTrip<T>(T message)
        where T : SessionMessage
    {
        return Assert.IsType<T>(JsonSerializer.Deserialize(Text(message), SessionJsonContext.Default.SessionMessage));
    }
}
