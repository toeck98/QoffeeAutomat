using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.Apps;

/// <summary>
/// Builds the generated command for a managed application (PLAN.md S06, D-052, T721): <c>app_&lt;id&gt;</c> with one
/// required boolean variable <c>Running</c>, a Home Assistant <c>switch</c> control and the state metric
/// <c>app.&lt;id&gt;.running</c>. It is not stored as a command document: <see cref="Commands.CommandRegistry"/> derives
/// it from the app document, the manifest announces it like a stored command, and <see cref="Commands.CommandEngine"/>
/// delegates its runs to <see cref="AppEngine"/>.
/// </summary>
public static class AppCommands
{
    /// <summary>Minimum timeout in seconds for the generated command.</summary>
    public const int MinCommandTimeoutSeconds = 30;

    /// <summary>Extra buffer added to <see cref="AppDocument.StopTimeoutSeconds"/> so graceful stop always completes inside the command timeout.</summary>
    public const int StopTimeoutBufferSeconds = 15;

    /// <summary>Builds the generated command document for a managed application.</summary>
    /// <param name="app">The application document.</param>
    /// <returns>The generated command document; enabled and exposed exactly when the app is.</returns>
    public static CommandDocument Generate(AppDocument app)
    {
        ArgumentNullException.ThrowIfNull(app);

        int timeout = Math.Max(MinCommandTimeoutSeconds, Math.Clamp(app.StopTimeoutSeconds, AppNames.MinStopTimeoutSeconds, AppNames.MaxStopTimeoutSeconds) + StopTimeoutBufferSeconds);
        return new CommandDocument(
            DocumentSchema.CommandVersion,
            AppNames.CommandId(app.Id),
            app.Name,
            app.Enabled,
            app.ExposeToHa,
            app.RunAs,
            new BuiltinAction(AppNames.ActionName),
            Description: app.Description,
            Icon: app.Icon ?? AppNames.DefaultIcon,
            Parameters:
            [
                new ParameterDefinition(
                    AppNames.Variable,
                    ParameterTypes.Flag,
                    Required: true,
                    Description: "True starts the application, false stops it."),
            ],
            HaControl: new HaControl(HaControlTypes.Switch, AppNames.Variable, AppNames.MetricId(app.Id)),
            TimeoutSeconds: timeout,
            Concurrency: ConcurrencyModes.Exclusive,
            CooldownSeconds: 0,
            CaptureOutput: false,
            Revision: app.Revision,
            UpdatedAt: app.UpdatedAt,
            Origin: app.Origin);
    }
}
