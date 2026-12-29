using System.Text.Json;
using QoffeeAutomat.Contracts.Api;

namespace QoffeeAutomat.Contracts.Session;

/// <summary>
/// Agent to SessionHost: find G-Helper and read its configuration (T728, D-057). The SessionHost does it with the rights of the user, because
/// the program, its startup task and its configuration belong to the user. It answers with exactly one <c>query_ghelper_response</c>.
/// Additive: protocol version 1 stays.
/// </summary>
/// <param name="RequestId">An id chosen by the agent; the answer carries it.</param>
/// <param name="ExePath">The path of <c>GHelper.exe</c> from the agent settings; absent means find it.</param>
/// <param name="ConfigPath">The path of the configuration file from the agent settings; absent means find it.</param>
public sealed record SessionQueryGHelperRequestMessage(string RequestId, string? ExePath = null, string? ConfigPath = null) : SessionMessage;

/// <summary>SessionHost to agent: the answer to <c>query_ghelper_request</c>.</summary>
/// <param name="RequestId">The id of the request.</param>
/// <param name="Installed">Whether G-Helper was found.</param>
/// <param name="ProcessId">The process of G-Helper in the session; absent while it does not run.</param>
/// <param name="Source">How it was found, one of <see cref="GHelperSources"/>.</param>
/// <param name="ExePath">The path of the program.</param>
/// <param name="ConfigPath">The path of the configuration file.</param>
/// <param name="Config">The members of the configuration file; absent when it cannot be read.</param>
/// <param name="Error">What is wrong; absent when nothing is.</param>
public sealed record SessionQueryGHelperResponseMessage(
    string RequestId,
    bool Installed,
    int? ProcessId = null,
    string? Source = null,
    string? ExePath = null,
    string? ConfigPath = null,
    IReadOnlyDictionary<string, JsonElement>? Config = null,
    string? Error = null) : SessionMessage;

/// <summary>
/// Agent to SessionHost: stop G-Helper, merge members into its configuration file and start it again (T728, D-057). The SessionHost answers
/// with exactly one <c>apply_ghelper_response</c>.
/// </summary>
/// <param name="RequestId">An id chosen by the agent; the answer carries it.</param>
/// <param name="Changes">The members to set; the value null removes a member. Every other member stays as it is.</param>
/// <param name="ExePath">The path of <c>GHelper.exe</c> from the agent settings; absent means find it.</param>
/// <param name="ConfigPath">The path of the configuration file from the agent settings; absent means find it.</param>
public sealed record SessionApplyGHelperRequestMessage(
    string RequestId,
    IReadOnlyDictionary<string, JsonElement> Changes,
    string? ExePath = null,
    string? ConfigPath = null) : SessionMessage;

/// <summary>SessionHost to agent: the answer to <c>apply_ghelper_request</c>.</summary>
/// <param name="RequestId">The id of the request.</param>
/// <param name="Success">Whether the configuration was written and G-Helper runs again.</param>
/// <param name="Message">What happened, or why it failed.</param>
/// <param name="ErrorCode">A QoffeeLink error code when it failed; absent on success.</param>
/// <param name="BlockedProcessIds">
/// The processes of G-Helper that the user may not end because they run elevated. The configuration was not changed then; the agent ends the
/// processes after checking them itself and asks again.
/// </param>
public sealed record SessionApplyGHelperResponseMessage(
    string RequestId,
    bool Success,
    string Message,
    string? ErrorCode = null,
    IReadOnlyList<int>? BlockedProcessIds = null) : SessionMessage;
