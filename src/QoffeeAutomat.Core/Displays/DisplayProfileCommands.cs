using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.Displays;

/// <summary>
/// Builds the generated command of the display profiles (PLAN.md S06, D-054, T727): <c>agent_display_profile</c> with one required choice
/// variable <c>Profile</c> whose options are the ids of the enabled and exposed profiles, a Home Assistant <c>select</c> control and the
/// state metric <c>display.profile</c>. It runs the built-in action <see cref="DisplayNames.ActionName"/>, so the command needs no special
/// handling in the command engine. It is not a stored document: <see cref="Commands.CommandRegistry"/> derives it from the profiles and the
/// manifest announces it like a stored command, so QoffeeLink v1 needs no wire changes.
/// </summary>
public static class DisplayProfileCommands
{
    /// <summary>The ids of the profiles that Home Assistant can choose: enabled and exposed ones, ordered by id.</summary>
    /// <param name="profiles">All profiles.</param>
    /// <returns>The ids.</returns>
    public static IReadOnlyList<string> Options(IReadOnlyList<DisplayProfileDocument> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        return [.. profiles.Where(profile => profile.Enabled && profile.ExposeToHa).Select(profile => profile.Id).Order(StringComparer.Ordinal)];
    }

    /// <summary>Builds the generated command.</summary>
    /// <param name="profiles">All profiles.</param>
    /// <returns>The command document, or null when no profile is enabled and exposed.</returns>
    public static CommandDocument? Generate(IReadOnlyList<DisplayProfileDocument> profiles)
    {
        IReadOnlyList<string> options = Options(profiles);
        if (options.Count == 0)
        {
            return null;
        }

        // The revision of the command follows the highest revision of its profiles, so a changed profile changes the command document.
        int? revision = profiles.Max(profile => profile.Revision);
        return new CommandDocument(
            DocumentSchema.CommandVersion,
            DisplayNames.CommandId,
            "Display profile",
            Enabled: true,
            ExposeToHa: true,
            RunAsValues.System,
            new BuiltinAction(DisplayNames.ActionName),
            Description: "Switches the monitors of this PC to a saved display profile.",
            Icon: DisplayNames.DefaultIcon,
            Parameters:
            [
                new ParameterDefinition(
                    DisplayNames.Variable,
                    ParameterTypes.Choice,
                    Required: true,
                    Options: options,
                    Description: "The display profile to apply."),
            ],
            HaControl: new HaControl(HaControlTypes.Select, DisplayNames.Variable, DisplayNames.MetricId),
            TimeoutSeconds: DisplayNames.CommandTimeoutSeconds,
            Concurrency: ConcurrencyModes.Exclusive,
            CooldownSeconds: 0,
            CaptureOutput: false,
            Revision: revision,
            Origin: DocumentOrigins.Local);
    }
}
