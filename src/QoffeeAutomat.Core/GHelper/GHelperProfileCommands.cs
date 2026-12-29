using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// Builds the generated command of the G-Helper profiles (PLAN.md S06, D-058, T728): <c>agent_ghelper_profile</c> with one required choice
/// variable <c>Profile</c> whose options are the ids of the enabled and exposed profiles, a Home Assistant <c>select</c> control and the state
/// metric <c>ghelper.profile</c>. It runs the built-in action <see cref="GHelperNames.ActionName"/>. Like the command of the display profiles it
/// is not stored, so QoffeeLink v1 needs no wire changes.
/// </summary>
public static class GHelperProfileCommands
{
    /// <summary>The ids of the profiles that Home Assistant can choose: enabled and exposed ones, ordered by id.</summary>
    /// <param name="profiles">All profiles.</param>
    /// <returns>The ids.</returns>
    public static IReadOnlyList<string> Options(IReadOnlyList<GHelperProfileDocument> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        return [.. profiles.Where(profile => profile.Enabled && profile.ExposeToHa).Select(profile => profile.Id).Order(StringComparer.Ordinal)];
    }

    /// <summary>Builds the generated command.</summary>
    /// <param name="profiles">All profiles.</param>
    /// <returns>The command document, or null when no profile is enabled and exposed.</returns>
    public static CommandDocument? Generate(IReadOnlyList<GHelperProfileDocument> profiles)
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
            GHelperNames.CommandId,
            "G-Helper profile",
            Enabled: true,
            ExposeToHa: true,
            RunAsValues.System,
            new BuiltinAction(GHelperNames.ActionName),
            Description: "Switches G-Helper on this laptop to a saved profile.",
            Icon: GHelperNames.DefaultIcon,
            Parameters:
            [
                new ParameterDefinition(
                    GHelperNames.Variable,
                    ParameterTypes.Choice,
                    Required: true,
                    Options: options,
                    Description: "The G-Helper profile to apply."),
            ],
            HaControl: new HaControl(HaControlTypes.Select, GHelperNames.Variable, GHelperNames.MetricId),
            TimeoutSeconds: GHelperNames.CommandTimeoutSeconds,
            Concurrency: ConcurrencyModes.Exclusive,
            CooldownSeconds: 0,
            CaptureOutput: false,
            Revision: revision,
            Origin: DocumentOrigins.Local);
    }
}
