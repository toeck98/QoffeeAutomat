using System.Text.RegularExpressions;
using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Ui.Components.Pages.CommandEditor;

/// <summary>
/// Finds the parameters that a <c>process</c> action hands to a shell or script interpreter (<c>cmd</c>, <c>powershell</c>, ...)
/// without a <c>pattern</c> or fixed options (threat model finding F-06). Such a program interprets its arguments as commands,
/// which parameter binding (D-012) cannot prevent, so the editor warns; it never blocks saving.
/// </summary>
public static partial class ShellArgumentWarning
{
    private const int TimeoutMilliseconds = 1000;

    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "bash", "sh",
    };

    private static readonly char[] Separators = ['/', '\\'];

    private static readonly char[] Quotes = ['"', '\''];

    /// <summary>The parameters that the arguments of the draft pass unconstrained to an interpreter.</summary>
    /// <param name="draft">The draft of the command.</param>
    /// <returns>The distinct names, in the order of their first use; empty when there is nothing to warn about.</returns>
    public static IReadOnlyList<string> FindUnconstrained(CommandDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        if (draft.ActionType != ActionTypes.Process || !IsInterpreter(draft.ProcessFile))
        {
            return [];
        }

        var result = new List<string>();
        foreach (Match match in Placeholder().Matches(draft.ProcessArgsText ?? string.Empty))
        {
            string name = match.Groups["name"].Value.Trim();
            if (name.Length == 0 || name.StartsWith("qa.", StringComparison.OrdinalIgnoreCase) || result.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            ParameterDraft? parameter = draft.Parameters.Find(row => string.Equals(row.Name, name, StringComparison.Ordinal));
            if (parameter is not null && IsUnconstrained(parameter))
            {
                result.Add(name);
            }
        }

        return result;
    }

    private static bool IsUnconstrained(ParameterDraft parameter)
    {
        return (parameter.Type == ParameterTypes.Text && string.IsNullOrWhiteSpace(parameter.Pattern))
            || (parameter.Type == ParameterTypes.Choice && parameter.Options.Count == 0 && string.IsNullOrWhiteSpace(parameter.OptionsFrom));
    }

    private static bool IsInterpreter(string? file)
    {
        // Both separators, whatever the platform of the editor: a Windows path is also typed on Linux.
        string name = (file ?? string.Empty).Trim().Trim(Quotes).Trim();
        name = name[(name.LastIndexOfAny(Separators) + 1)..].Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return Interpreters.Contains(name);
    }

    // The same pattern as PlaceholderExpander in Core.
    [GeneratedRegex(@"\{\{(?<name>[^{}]*)\}\}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex Placeholder();
}
