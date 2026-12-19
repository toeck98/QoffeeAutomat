using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Session;

namespace QoffeeAutomat.Contracts.Tests;

/// <summary>Contracts tests for display profiles (<see cref="DisplayProfileDocument"/>, <see cref="DisplayNames"/>, the session messages, D-054, T727).</summary>
public sealed class DisplayProfileDocumentTests
{
    private static DisplayMonitorConfig Monitor(string path = @"\\?\DISPLAY#GSM5B09#4&1234&0&UID4352#{guid}", bool primary = true) => new(
        path,
        "LG ULTRAGEAR",
        TargetId: 4352,
        EdidManufacturerId: 0x1E6D,
        EdidProductCodeId: 0x5B09,
        Enabled: true,
        Primary: primary,
        X: 0,
        Y: 0,
        Width: 2560,
        Height: 1440,
        RefreshRateHz: 143.998);

    [Fact]
    public void Round_trip_serialization_uses_camel_case_and_omits_nulls()
    {
        var document = new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            "desk",
            "Desk",
            [Monitor() with { DpiScalePercent = 125, HdrEnabled = true }],
            Description: "Two monitors on the desk",
            Icon: "mdi:monitor-multiple");

        string json = JsonSerializer.Serialize(document, ConfigJsonContext.Default.DisplayProfileDocument);
        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"exposeToHa\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"devicePath\"", json, StringComparison.Ordinal);
        Assert.Contains("\"refreshRateHz\": 143.998", json, StringComparison.Ordinal);
        Assert.Contains("\"dpiScalePercent\": 125", json, StringComparison.Ordinal);
        Assert.Contains("\"hdrEnabled\": true", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"cloneGroup\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"revision\"", json, StringComparison.Ordinal);

        DisplayProfileDocument? decoded = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.DisplayProfileDocument);
        Assert.NotNull(decoded);
        Assert.Equal(document.Id, decoded.Id);
        Assert.True(decoded.Enabled);
        Assert.True(decoded.ExposeToHa);
        DisplayMonitorConfig monitor = Assert.Single(decoded.Monitors);
        Assert.Equal(document.Monitors[0], monitor);
    }

    [Fact]
    public void Missing_optional_members_read_as_defaults()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "id": "tv",
              "name": "TV",
              "monitors": [
                { "devicePath": "a", "friendlyName": "TV", "targetId": 1, "edidManufacturerId": 1, "edidProductCodeId": 2,
                  "enabled": true, "primary": true, "x": 0, "y": 0, "width": 3840, "height": 2160, "refreshRateHz": 60 }
              ]
            }
            """;

        DisplayProfileDocument? document = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.DisplayProfileDocument);
        Assert.NotNull(document);
        Assert.True(document.Enabled);
        Assert.True(document.ExposeToHa);
        Assert.Equal(0, document.Monitors[0].Rotation);
        Assert.Null(document.Monitors[0].DpiScalePercent);
        Assert.Null(document.Monitors[0].HdrEnabled);
    }

    [Fact]
    public void Names_are_stable_on_the_wire()
    {
        Assert.Equal("agent_display_profile", DisplayNames.CommandId);
        Assert.Equal("display.profile", DisplayNames.MetricId);
        Assert.Equal("Profile", DisplayNames.Variable);
        Assert.Equal("display.apply_profile", DisplayNames.ActionName);
        Assert.Equal("mdi:monitor-multiple", DisplayNames.DefaultIcon);
        Assert.Equal("custom", DisplayNames.CustomProfileValue);
        Assert.Equal([0, 90, 180, 270], DisplayNames.ValidRotations);
    }

    [Fact]
    public void Live_monitor_converts_to_and_from_the_stored_part()
    {
        DisplayMonitorConfig config = Monitor() with { Rotation = 90, DpiScalePercent = 150, HdrEnabled = false, CloneGroup = 2 };
        DisplayMonitorLive live = DisplayMonitorLive.FromConfig(config) with { SupportedDpiScales = [100, 125, 150], HdrSupported = true };

        Assert.Equal(config, live.ToConfig());

        string json = JsonSerializer.Serialize(live, ApiJsonContext.Default.DisplayMonitorLive);
        Assert.Contains("\"supportedDpiScales\":[100,125,150]", json, StringComparison.Ordinal);
        Assert.Contains("\"hdrSupported\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Api_results_serialize_in_camel_case()
    {
        var snapshot = new DisplayTopologySnapshot([DisplayMonitorLive.FromConfig(Monitor())], "desk", PendingConfirmation: true, RevertInSeconds: 12, Supported: true);
        string json = JsonSerializer.Serialize(snapshot, ApiJsonContext.Default.DisplayTopologySnapshot);
        Assert.Contains("\"activeProfileId\":\"desk\"", json, StringComparison.Ordinal);
        Assert.Contains("\"pendingConfirmation\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"revertInSeconds\":12", json, StringComparison.Ordinal);

        DisplayApplyRequest? request = JsonSerializer.Deserialize("{\"confirmSeconds\":15}", ApiJsonContext.Default.DisplayApplyRequest);
        Assert.Equal(15, request?.ConfirmSeconds);

        string result = JsonSerializer.Serialize(new DisplayApplyResult(true, "ok", false, null), ApiJsonContext.Default.DisplayApplyResult);
        Assert.Contains("\"applied\":true", result, StringComparison.Ordinal);
        Assert.DoesNotContain("revertInSeconds", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Session_messages_round_trip_with_snake_case_names()
    {
        SessionMessage query = RoundTrip(new SessionQueryDisplaysRequestMessage("r1"));
        Assert.Equal("r1", Assert.IsType<SessionQueryDisplaysRequestMessage>(query).RequestId);

        var response = new SessionQueryDisplaysResponseMessage("r1", true, [DisplayMonitorLive.FromConfig(Monitor())]);
        string json = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes<SessionMessage>(response, SessionJsonContext.Default.SessionMessage));
        Assert.Contains("\"t\":\"query_displays_response\"", json, StringComparison.Ordinal);
        Assert.Contains("\"request_id\":\"r1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"refresh_rate_hz\"", json, StringComparison.Ordinal);
        SessionQueryDisplaysResponseMessage decoded = Assert.IsType<SessionQueryDisplaysResponseMessage>(RoundTrip(response));
        Assert.Equal(response.Monitors[0], decoded.Monitors[0]);

        var apply = new SessionApplyDisplayConfigRequestMessage("r2", [Monitor()], ValidateOnly: true);
        SessionApplyDisplayConfigRequestMessage decodedApply = Assert.IsType<SessionApplyDisplayConfigRequestMessage>(RoundTrip(apply));
        Assert.True(decodedApply.ValidateOnly);
        Assert.Equal(apply.Monitors[0], decodedApply.Monitors[0]);

        SessionApplyDisplayConfigResponseMessage failure = Assert.IsType<SessionApplyDisplayConfigResponseMessage>(
            RoundTrip(new SessionApplyDisplayConfigResponseMessage("r2", false, "refused", "invalid_vars")));
        Assert.False(failure.Success);
        Assert.Equal("invalid_vars", failure.ErrorCode);
    }

    private static SessionMessage RoundTrip(SessionMessage message)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message, SessionJsonContext.Default.SessionMessage);
        return JsonSerializer.Deserialize(bytes, SessionJsonContext.Default.SessionMessage)!;
    }
}
