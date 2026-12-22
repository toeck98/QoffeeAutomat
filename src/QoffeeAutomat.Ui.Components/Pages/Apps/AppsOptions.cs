namespace QoffeeAutomat.Ui.Components.Pages.Apps;

/// <summary>Tuning of the apps page. The defaults are right for users; tests shorten the intervals.</summary>
public sealed class AppsOptions
{
    /// <summary>How often the apps are read while a start or a stop that was accepted by the agent is still running.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How often the apps are read in the background while the page is visible, to follow changes made elsewhere (Home Assistant, the PC).</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the page waits for an accepted start or stop to show in the running state before it gives up and shows the
    /// real state again. An app waits at least its own stop timeout plus five seconds.
    /// </summary>
    public TimeSpan ControlTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
