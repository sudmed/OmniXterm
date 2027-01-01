using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed record ImportWarningItemViewModel(string Source, int? LineNumber, string Message)
{
    public string DisplayLine => LineNumber.HasValue
        ? $"[{Source}:{LineNumber.Value}] {Message}"
        : $"[{Source}] {Message}";
}

public sealed partial class ImportSessionsViewModel : ObservableObject
{
    public const string AutoDetectFormat = "Auto-detect by extension";
    public const string OpenSshConfigFormat = "OpenSSH Config (~/.ssh/config)";

    private readonly ISessionImportService _importService;
    private readonly IOpenSshConfigParser _openSshParser;

    [ObservableProperty]
    private string _selectedFormat = AutoDetectFormat;

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _summaryText = "Select a session export file to preview and import.";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasPreviewResult;

    [ObservableProperty]
    private bool _isBusy;

    public ImportSessionsViewModel(
        ISessionImportService importService,
        IOpenSshConfigParser openSshParser)
    {
        ArgumentNullException.ThrowIfNull(importService);
        ArgumentNullException.ThrowIfNull(openSshParser);

        _importService = importService;
        _openSshParser = openSshParser;

        var formats = new List<string> { AutoDetectFormat };
        foreach (ISessionImporter importer in _importService.Importers)
        {
            formats.Add(importer.FormatName);
        }

        formats.Add(OpenSshConfigFormat);
        AvailableFormats = formats;
    }

    public IReadOnlyList<string> AvailableFormats { get; }

    public ObservableCollection<ImportWarningItemViewModel> Warnings { get; } = [];

    public ImportResult? LastImportResult { get; private set; }

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public async Task<bool> PreviewFileAsync(CancellationToken ct = default)
    {
        ErrorMessage = string.Empty;
        Warnings.Clear();
        LastImportResult = null;
        HasPreviewResult = false;

        string trimmedPath = FilePath.Trim();
        if (string.IsNullOrEmpty(trimmedPath))
        {
            ErrorMessage = "Select a file to import.";
            return false;
        }

        IsBusy = true;
        try
        {
            ImportResult result = await ImportFromPathCoreAsync(trimmedPath, ct).ConfigureAwait(true);
            ApplyImportResult(result);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Import failed: {ex.Message}";
            SummaryText = "Import preview failed.";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> PreviewStreamAsync(
        Stream stream,
        string sourceName,
        string? formatOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        ErrorMessage = string.Empty;
        Warnings.Clear();
        LastImportResult = null;
        HasPreviewResult = false;

        IsBusy = true;
        try
        {
            string? explicitFormat = !string.IsNullOrWhiteSpace(formatOverride)
                ? formatOverride
                : string.Equals(SelectedFormat, AutoDetectFormat, StringComparison.Ordinal)
                    ? null
                    : SelectedFormat;

            ImportResult result = await _importService.ImportAsync(stream, sourceName, explicitFormat, ct)
                .ConfigureAwait(true);
            ApplyImportResult(result);
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Import failed: {ex.Message}";
            SummaryText = "Import preview failed.";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    private async Task<ImportResult> ImportFromPathCoreAsync(string fullPath, CancellationToken ct)
    {
        if (string.Equals(SelectedFormat, OpenSshConfigFormat, StringComparison.Ordinal))
        {
            OpenSshConfigSnapshot ssh = await _openSshParser.ParseAsync(fullPath, ct).ConfigureAwait(true);
            SessionFolder writableFolder = ssh.VirtualFolder with
            {
                Id = $"ssh-imp-{Guid.NewGuid():N}"[..12],
                Name = $"Imported OpenSSH ({Path.GetFileName(fullPath)})",
                IsReadOnly = false,
            };
            SessionDefinition[] writableSessions = ssh.Sessions
                .Select(s => s with { FolderId = writableFolder.Id, IsReadOnly = false })
                .ToArray();

            return new ImportResult(
                OpenSshConfigFormat,
                Path.GetFileName(fullPath),
                [writableFolder],
                writableSessions,
                ssh.Warnings);
        }

        string? formatArg = string.Equals(SelectedFormat, AutoDetectFormat, StringComparison.Ordinal)
            ? null
            : SelectedFormat;
        return await _importService.ImportFileAsync(fullPath, formatArg, ct).ConfigureAwait(true);
    }

    private void ApplyImportResult(ImportResult result)
    {
        LastImportResult = result;
        foreach (ImportWarning warning in result.Warnings)
        {
            Warnings.Add(new ImportWarningItemViewModel(warning.Source, warning.LineNumber, warning.Message));
        }

        HasPreviewResult = true;
        OnPropertyChanged(nameof(HasWarnings));
        SummaryText =
            $"Format: {result.FormatName} — {result.Folders.Count} folder(s), {result.Sessions.Count} session(s), {result.Warnings.Count} warning(s).";
    }
}
