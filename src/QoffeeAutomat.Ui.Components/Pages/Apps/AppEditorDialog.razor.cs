using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using MudBlazor;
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
    private bool _exposeToHa = true;
    private bool _saving;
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

    private string ProcessNameHint
    {
        get
        {
            string derived = AppNames.EffectiveProcessName(_executable, _processName);
            return derived.Length == 0
                ? L["Apps.Field.ProcessName.Help"]
                : L.Format("Apps.Field.ProcessName.Effective", derived);
        }
    }

    /// <inheritdoc />
    protected override void OnInitialized()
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
        string executable = _executable.Trim();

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
            ProcessName: string.IsNullOrWhiteSpace(_processName) ? null : _processName.Trim(),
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
