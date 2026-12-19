using System.Globalization;
using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Simulated;

/// <summary>
/// Two built-in actions for tests: <c>sim.echo</c> returns its variables as a JSON object on standard
/// output, <c>sim.fail</c> exits with a non-zero code. Neither touches the machine.
/// </summary>
public sealed class SimulatedBuiltinActions : IBuiltinActionProvider
{
    /// <summary>The name of the echo action.</summary>
    public const string EchoName = "sim.echo";

    /// <summary>The name of the failing action.</summary>
    public const string FailName = "sim.fail";

    /// <summary>The default exit code of <see cref="FailName"/>.</summary>
    public const int DefaultFailExitCode = 1;

    private static readonly BuiltinActionDescriptor[] Descriptors =
    [
        new(
            EchoName,
            "Echo variables",
            RunAsValues.System,
            [
                new ParameterDefinition("Message", ParameterTypes.Text),
                new ParameterDefinition("Count", ParameterTypes.WholeNumber),
                new ParameterDefinition("Ratio", ParameterTypes.Real),
                new ParameterDefinition("Enabled", ParameterTypes.Flag),
            ],
            "Returns the variables it was called with as a JSON object."),
        new(
            FailName,
            "Fail",
            RunAsValues.System,
            [
                new ParameterDefinition("ExitCode", ParameterTypes.WholeNumber, Min: 1, Max: 255),
            ],
            "Exits with a non-zero code (1 unless ExitCode is given)."),
        new(
            ProcessStopSpec.ActionName,
            ProcessStopSpec.ActionTitle,
            RunAsValues.User,
            ProcessStopSpec.Parameters,
            ProcessStopSpec.ActionDescription),
    ];

    private readonly SimulatedProcessTracker? _processes;

    /// <summary>Creates the provider.</summary>
    /// <param name="processes">Optional process tracker used by <c>process.stop</c>.</param>
    public SimulatedBuiltinActions(SimulatedProcessTracker? processes = null)
    {
        _processes = processes;
    }

    /// <inheritdoc />
    public IReadOnlyList<BuiltinActionDescriptor> Actions => Descriptors;

    /// <inheritdoc />
    public ValueTask<ExecutionResult> ExecuteAsync(
        string name,
        IReadOnlyDictionary<string, object> variables,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(variables);
        cancellationToken.ThrowIfCancellationRequested();

        ExecutionResult result = name switch
        {
            EchoName => new ExecutionResult(0, Echo(variables), string.Empty),
            FailName => Fail(variables),
            ProcessStopSpec.ActionName => StopProcess(variables),
            _ => new ExecutionResult(127, string.Empty, $"Unknown built-in action '{name}'.", ErrorCodes.BadRequest),
        };

        return ValueTask.FromResult(result);
    }

    private ExecutionResult StopProcess(IReadOnlyDictionary<string, object> variables)
    {
        string? rawName = BuiltinActionVariables.GetString(variables, ProcessStopSpec.ProcessName);
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "ProcessName is required.");
        }

        string stopMode = BuiltinActionVariables.GetString(variables, ProcessStopSpec.StopMode) ?? AppStopModes.GracefulThenKill;
        if (!AppStopModes.All.Contains(stopMode, StringComparer.Ordinal))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "StopMode must be graceful_then_kill, graceful or kill.");
        }

        long timeout = BuiltinActionVariables.GetLong(variables, ProcessStopSpec.TimeoutSeconds) ?? ProcessStopSpec.DefaultTimeoutSeconds;
        if (timeout is < ProcessStopSpec.MinTimeoutSeconds or > ProcessStopSpec.MaxTimeoutSeconds)
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, $"TimeoutSeconds must be between {ProcessStopSpec.MinTimeoutSeconds} and {ProcessStopSpec.MaxTimeoutSeconds}.");
        }

        string normalized = AppNames.EffectiveProcessName(null, rawName);
        int stopped = _processes?.MarkStopped(normalized) ?? 0;
        int graceful = stopped > 0 && stopMode != AppStopModes.Kill ? stopped : 0;
        int killed = stopped > 0 && stopMode == AppStopModes.Kill ? stopped : 0;

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("processName", normalized);
            writer.WriteString("stopMode", stopMode);
            writer.WriteNumber("matched", stopped);
            writer.WriteNumber("stopped", stopped);
            writer.WriteNumber("graceful", graceful);
            writer.WriteNumber("killed", killed);
            writer.WriteNumber("remaining", 0);
            writer.WriteEndObject();
        }

        return new ExecutionResult(0, Encoding.UTF8.GetString(stream.ToArray()), string.Empty);
    }

    private static ExecutionResult Fail(IReadOnlyDictionary<string, object> variables)
    {
        int exitCode = variables.TryGetValue("ExitCode", out object? value) && value is long requested
            ? (int)Math.Clamp(requested, 1, 255)
            : DefaultFailExitCode;
        return new ExecutionResult(exitCode, string.Empty, "sim.fail failed on purpose.");
    }

    private static string Echo(IReadOnlyDictionary<string, object> variables)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (KeyValuePair<string, object> pair in variables.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                switch (pair.Value)
                {
                    case string text:
                        writer.WriteString(pair.Key, text);
                        break;
                    case long whole:
                        writer.WriteNumber(pair.Key, whole);
                        break;
                    case int smallWhole:
                        writer.WriteNumber(pair.Key, smallWhole);
                        break;
                    case double real:
                        writer.WriteNumber(pair.Key, real);
                        break;
                    case bool flag:
                        writer.WriteBoolean(pair.Key, flag);
                        break;
                    default:
                        writer.WriteString(pair.Key, Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
