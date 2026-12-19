using System.Text.Json;
using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Contracts.Tests;

/// <summary>Contracts tests for managed applications (<see cref="AppDocument"/>, <see cref="AppNames"/>, <see cref="ProcessStopSpec"/>, D-052, T721).</summary>
public sealed class AppDocumentTests
{
    [Fact]
    public void Round_trip_serialization_uses_camel_case_and_omits_nulls()
    {
        var app = new AppDocument(
            DocumentSchema.CurrentVersion,
            "spotify",
            "Spotify",
            Enabled: true,
            ExposeToHa: true,
            Executable: @"C:\Users\dev\AppData\Roaming\Spotify\Spotify.exe",
            Args: ["--minimized"],
            WorkingDirectory: @"C:\Users\dev\AppData\Roaming\Spotify",
            RunAs: RunAsValues.User,
            StopMode: AppStopModes.GracefulThenKill,
            StopTimeoutSeconds: 8,
            Description: "Music player",
            Icon: "mdi:spotify");

        string json = JsonSerializer.Serialize(app, ConfigJsonContext.Default.AppDocument);
        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"id\": \"spotify\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stopMode\": \"graceful_then_kill\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stopTimeoutSeconds\": 8", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"processName\"", json, StringComparison.Ordinal);

        AppDocument? decoded = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.AppDocument);
        Assert.NotNull(decoded);
        Assert.Equal(app.Id, decoded.Id);
        Assert.Equal(app.Name, decoded.Name);
        Assert.Equal(app.Executable, decoded.Executable);
        Assert.Equal(app.Args, decoded.Args);
        Assert.Equal(app.WorkingDirectory, decoded.WorkingDirectory);
        Assert.Equal(app.RunAs, decoded.RunAs);
        Assert.Equal(app.StopMode, decoded.StopMode);
        Assert.Equal(app.StopTimeoutSeconds, decoded.StopTimeoutSeconds);
        Assert.Equal("Spotify", decoded.GetEffectiveProcessName());
    }

    [Theory]
    [InlineData(@"C:\Program Files\App\MyApp.exe", null, "MyApp")]
    [InlineData(@"C:\Program Files\App\MyApp.EXE", "", "MyApp")]
    [InlineData("/usr/bin/firefox", null, "firefox")]
    [InlineData("/usr/bin/firefox", "firefox-esr", "firefox-esr")]
    [InlineData(@"C:\Tools\launcher.exe", "Worker.exe", "Worker")]
    [InlineData("", "  ", "")]
    public void Effective_process_name_is_derived_or_overridden_cleanly(string executable, string? overrideName, string expected)
    {
        Assert.Equal(expected, AppNames.EffectiveProcessName(executable, overrideName));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Spotify\\Spotify.exe\"", null, "Spotify")]
    [InlineData("'C:\\Program Files\\Spotify\\Spotify.exe'", null, "Spotify")]
    [InlineData("  \"C:\\Tools\\App.EXE\"  ", null, "App")]
    [InlineData("C:\\Program Files\\Spotify\\Spotify.exe\"", null, "Spotify")]
    [InlineData("\"C:\\Program Files\\App\\Real.exe", null, "Real")]
    [InlineData("\"/opt/my app/run.sh\"", null, "run.sh")]
    [InlineData("C:\\Tools\\launcher.exe", "\"Worker.exe\"", "Worker")]
    [InlineData("C:\\Tools\\launcher.exe", "'worker.EXE'", "worker")]
    [InlineData("C:\\Tools\\launcher.exe", "C:\\Other\\Worker.exe", "Worker")]
    [InlineData("C:\\Tools\\launcher.exe", "folder/worker.exe", "worker")]
    [InlineData("C:\\Tools\\launcher.exe", "  ", "launcher")]
    [InlineData("C:\\Tools\\launcher.exe", "\"\"", "launcher")]
    [InlineData("notepad", "notepad.exe", "notepad")]
    [InlineData(".exe", null, ".exe")]
    public void Effective_process_name_handles_quotes_directories_and_exe(string executable, string? processName, string expected)
    {
        Assert.Equal(expected, AppNames.EffectiveProcessName(executable, processName));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\App.exe\"", "C:\\Program Files\\App\\App.exe")]
    [InlineData("'C:\\Program Files\\App\\App.exe'", "C:\\Program Files\\App\\App.exe")]
    [InlineData("  \"C:\\App\\App.exe\"  ", "C:\\App\\App.exe")]
    [InlineData("C:\\App\\App.exe\"", "C:\\App\\App.exe")]
    [InlineData("C:\\Program Files\\App\\App.exe", "C:\\Program Files\\App\\App.exe")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize_executable_path_strips_surrounding_quotes_but_keeps_inner_spaces(string? raw, string expected)
    {
        Assert.Equal(expected, AppNames.NormalizeExecutablePath(raw));
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("Spotify.EXE", "Spotify")]
    [InlineData("\"Spotify.exe\"", "Spotify")]
    [InlineData("C:\\Apps\\Spotify.exe", "Spotify")]
    [InlineData("'/usr/bin/firefox'", "firefox")]
    [InlineData("firefox", "firefox")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void Normalize_process_name_strips_quotes_directory_and_exe(string? raw, string expected)
    {
        Assert.Equal(expected, AppNames.NormalizeProcessName(raw));
    }

    [Theory]
    [InlineData("foo.exe", "foo")]
    [InlineData("\"foo.EXE\"", "foo")]
    [InlineData("  foo  ", "foo")]
    [InlineData("foo", "foo")]
    public void Strip_exe_extension_also_removes_quotes(string raw, string expected)
    {
        Assert.Equal(expected, AppNames.StripExeExtension(raw));
    }

    [Fact]
    public void Generated_command_and_metric_names_round_trip()
    {
        Assert.Equal("app_spotify", AppNames.CommandId("spotify"));
        Assert.Equal("app.spotify.running", AppNames.MetricId("spotify"));

        Assert.True(AppNames.TryGetAppId("app_spotify", out string appId));
        Assert.Equal("spotify", appId);
        Assert.False(AppNames.TryGetAppId("app_", out _));
        Assert.False(AppNames.TryGetAppId("mode_spotify", out _));

        Assert.True(AppNames.TryGetMetricAppId("app.spotify.running", out string metricAppId));
        Assert.Equal("spotify", metricAppId);
        Assert.False(AppNames.TryGetMetricAppId("app..running", out _));
        Assert.False(AppNames.TryGetMetricAppId("app.spotify.state", out _));
    }

    [Fact]
    public void Process_stop_spec_declares_expected_parameters_and_defaults()
    {
        Assert.Equal("process.stop", ProcessStopSpec.ActionName);
        Assert.Equal(3, ProcessStopSpec.Parameters.Count);

        ParameterDefinition name = ProcessStopSpec.Parameters[0];
        Assert.Equal(ProcessStopSpec.ProcessName, name.Name);
        Assert.True(name.Required);

        ParameterDefinition mode = ProcessStopSpec.Parameters[1];
        Assert.Equal(ProcessStopSpec.StopMode, mode.Name);
        Assert.Equal(ParameterTypes.Choice, mode.Type);
        Assert.Equal(AppStopModes.All, mode.Options);
        Assert.Equal(AppStopModes.GracefulThenKill, mode.Default?.GetString());

        ParameterDefinition timeout = ProcessStopSpec.Parameters[2];
        Assert.Equal(ProcessStopSpec.TimeoutSeconds, timeout.Name);
        Assert.Equal(ParameterTypes.WholeNumber, timeout.Type);
        Assert.Equal(1, timeout.Min);
        Assert.Equal(60, timeout.Max);
        Assert.Equal(5, timeout.Default?.GetInt32());
    }
}
