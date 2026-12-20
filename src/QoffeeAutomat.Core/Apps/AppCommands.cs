using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.Apps;

/// <summary>
/// Builds the generated command for a managed application (PLAN.md S06, D-052, T721): <c>app_&lt;id&gt;</c> with one
/// required boolean variable <c>Running</c> and the state metric <c>app.&lt;id&gt;.running</c>. It is not stored as a
/// command document: <see cref="Commands.CommandRegistry"/> derives it from the app document, the manifest announces it
/// like a stored command, and <see cref="Commands.CommandEngine"/> delegates its runs to <see cref="AppEngine"/>.
/// Every enabled app is announced (T725) so Home Assistant can offer it in the central app launcher, the running-apps
/// sensor and the <c>start_app</c>, <c>stop_app</c> and <c>toggle_app</c> actions. Only an app with
/// <see cref="AppDocument.ExposeToHa"/> gets the dedicated <c>switch</c> control; every other app has control
/// <c>none</c>, which still names the state metric but creates no entity of its own.
/// </summary>
public static class AppCommands
{
    /// <summary>Minimum timeout in seconds for the generated command.</summary>
    public const int MinCommandTimeoutSeconds = 30;

    /// <summary>Extra buffer added to <see cref="AppDocument.StopTimeoutSeconds"/> so graceful stop always completes inside the command timeout.</summary>
    public const int StopTimeoutBufferSeconds = 15;

    /// <summary>Builds the generated command document for a managed application.</summary>
    /// <param name="app">The application document.</param>
    /// <returns>The generated command document; enabled exactly when the app is, and always announced to Home Assistant.</returns>
    public static CommandDocument Generate(AppDocument app)
    {
        ArgumentNullException.ThrowIfNull(app);

        string stateMetric = AppNames.MetricId(app.Id);
        HaControl control = app.ExposeToHa
            ? new HaControl(HaControlTypes.Switch, AppNames.Variable, stateMetric)
            : new HaControl(HaControlTypes.None, StateMetric: stateMetric);

        int timeout = Math.Max(MinCommandTimeoutSeconds, Math.Clamp(app.StopTimeoutSeconds, AppNames.MinStopTimeoutSeconds, AppNames.MaxStopTimeoutSeconds) + StopTimeoutBufferSeconds);
        return new CommandDocument(
            DocumentSchema.CommandVersion,
            AppNames.CommandId(app.Id),
            app.Name,
            app.Enabled,
            app.Enabled,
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
            HaControl: control,
            TimeoutSeconds: timeout,
            Concurrency: ConcurrencyModes.Exclusive,
            CooldownSeconds: 0,
            CaptureOutput: false,
            Revision: app.Revision,
            UpdatedAt: app.UpdatedAt,
            Origin: app.Origin);
    }
}
