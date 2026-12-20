using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Pages.Apps;

/// <summary>Dialog to create or edit a managed application (<see cref="AppDocument"/>).</summary>
public partial class AppEditorDialog
{
    private static readonly Regex IdPattern = new(@"^[a-z][a-z0-9_]{0,58}$", RegexOptions.CultureInvariant);

    private bool _isEdit;
    private string _id = string.Empty;
    private string _name = string.Empty;
    private string _executable = string.Empty;
    private string _processName = string.Empty;
    private string _argsText = string.Empty;
    private string _workingDirectory = string.Empty;
    private string _icon = AppNames.DefaultIcon;
    private string _description = string.Empty;
    private string _runAs = RunAsValues.User;
    private string _stopMode = AppStopModes.GracefulThenKill;
    private int _stopTimeoutSeconds = AppNames.DefaultStopTimeoutSeconds;
    private bool _enabled = true;
    // A new app gets no dedicated Home Assistant switch (T725): with many apps one switch each clutters Home Assistant, and
    // the central app launcher and the start/stop/toggle actions already cover every enabled app. An existing app keeps its value.
    private bool _exposeToHa;
    private bool _saving;
    private bool _loadingProcesses;
    private IReadOnlyList<string> _runningProcesses = [];
    private string? _validationMessage;
    private ApiException? _saveError;

    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    /// <summary>The app being edited, or null when creating a new one.</summary>
    [Parameter]
    public AppDocument? Existing { get; set; }

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private SessionState Session { get; set; } = null!;

    private string EffectiveProcessName => AppNames.EffectiveProcessName(_executable, _processName);

    private string ProcessNameHint
    {
        get
        {
            string derived = EffectiveProcessName;
            return derived.Length == 0
                ? L["Apps.Field.ProcessName.None"]
                : L.Format("Apps.Field.ProcessName.Effective", derived);
        }
    }

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        LoadExisting();
        await LoadProcessesAsync();
    }

    private async Task LoadProcessesAsync()
    {
        _loadingProcesses = true;
        try
        {
            RunningProcessList list = await Api.GetRunningProcessesAsync();
            _runningProcesses = list.Processes;
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException)
        {
            // The picker is a convenience; manual entry keeps working.
            _runningProcesses = [];
        }
        finally
        {
            _loadingProcesses = false;
        }
    }

    private Task<IEnumerable<string>> SearchProcessesAsync(string? text, CancellationToken cancellationToken)
    {
        string query = AppNames.NormalizeProcessName(text);
        IEnumerable<string> matches = query.Length == 0
            ? _runningProcesses
            : _runningProcesses.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(matches.Take(100));
    }

    // Live typing: keep the raw text (normalized on save) so the cursor is never moved while typing.
    private void OnProcessTextChanged(string? text) => _processName = text ?? string.Empty;

    // A picked entry (or a cleared field) arrives as the value. With CoerceValue the typed text is echoed back as the value too;
    // that echo equals the current text and is ignored, so "Worker.exe" stays as typed until it is saved.
    private void OnProcessNameChanged(string? name)
    {
        if (string.Equals(name ?? string.Empty, _processName, StringComparison.Ordinal))
        {
            return;
        }

        _processName = AppNames.NormalizeProcessName(name);
    }

    private void LoadExisting()
    {
        if (Existing is null)
        {
            return;
        }

        _isEdit = true;
        _id = Existing.Id;
        _name = Existing.Name;
        _executable = Existing.Executable;
        _processName = Existing.ProcessName ?? string.Empty;
        _argsText = Existing.Args is { Count: > 0 } ? string.Join(Environment.NewLine, Existing.Args) : string.Empty;
        _workingDirectory = Existing.WorkingDirectory ?? string.Empty;
        _icon = Existing.Icon ?? AppNames.DefaultIcon;
        _description = Existing.Description ?? string.Empty;
        _runAs = Existing.RunAs;
        _stopMode = Existing.StopMode;
        _stopTimeoutSeconds = Existing.StopTimeoutSeconds;
        _enabled = Existing.Enabled;
        _exposeToHa = Existing.ExposeToHa;
    }

    private void Cancel() => MudDialog.Cancel();

    private async Task SaveAsync()
    {
        _validationMessage = null;
        _saveError = null;

        string id = _id.Trim();
        string name = _name.Trim();
        string executable = AppNames.NormalizeExecutablePath(_executable);
        string processName = AppNames.NormalizeProcessName(_processName);

        if (!IdPattern.IsMatch(id))
        {
            _validationMessage = L["Apps.Error.InvalidId"];
            return;
        }

        if (name.Length == 0)
        {
            _validationMessage = L["Apps.Error.NameRequired"];
            return;
        }

        if (executable.Length == 0)
        {
            _validationMessage = L["Apps.Error.ExecutableRequired"];
            return;
        }

        string[] args = [.. _argsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var document = new AppDocument(
            DocumentSchema.CurrentVersion,
            id,
            name,
            _enabled,
            _exposeToHa,
            executable,
            Args: args.Length == 0 ? null : args,
            WorkingDirectory: string.IsNullOrWhiteSpace(_workingDirectory) ? null : _workingDirectory.Trim(),
            ProcessName: processName.Length == 0 ? null : processName,
            RunAs: _runAs,
            StopMode: _stopMode,
            StopTimeoutSeconds: Math.Clamp(_stopTimeoutSeconds, AppNames.MinStopTimeoutSeconds, AppNames.MaxStopTimeoutSeconds),
            Description: string.IsNullOrWhiteSpace(_description) ? null : _description.Trim(),
            Icon: string.IsNullOrWhiteSpace(_icon) ? null : _icon.Trim(),
            Revision: Existing?.Revision);

        _saving = true;
        try
        {
            AppDocument saved = await Api.PutAppAsync(document);
            MudDialog.Close(DialogResult.Ok(saved));
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
            MudDialog.Cancel();
        }
        catch (ApiException exception)
        {
            _saveError = exception;
        }
        finally
        {
            _saving = false;
        }
    }
}
