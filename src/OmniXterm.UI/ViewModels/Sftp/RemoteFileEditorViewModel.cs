using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class RemoteFileEditorViewModel : ObservableObject, IAsyncDisposable
{
    private readonly RemoteFileEditSyncService _editService;
    private readonly BuiltInRemoteFileDocument _document;
    private string _lastSavedContent;
    private int _disposed;

    [ObservableProperty]
    private string _content;

    [ObservableProperty]
    private bool _createBackupOnSave;

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private string _statusMessage = "Loaded";

    public RemoteFileEditorViewModel(
        RemoteFileEditSyncService editService,
        BuiltInRemoteFileDocument document)
    {
        ArgumentNullException.ThrowIfNull(editService);
        ArgumentNullException.ThrowIfNull(document);

        _editService = editService;
        _document = document;
        _content = document.Content;
        _lastSavedContent = document.Content;
        _createBackupOnSave = document.Handle.CreateBackupOnSave;
    }

    public string EditId => _document.Handle.EditId;

    public string RemotePath => _document.Handle.RemotePath;

    public string LocalTempPath => _document.Handle.LocalPath;

    public string DialogTitle => IsModified
        ? $"Edit: {RemotePathHelper.GetRemoteFileName(RemotePath)} *"
        : $"Edit: {RemotePathHelper.GetRemoteFileName(RemotePath)}";

    public string EncodingBadge =>
        (_document.HasUtf8Bom ? "UTF-8 BOM" : "UTF-8") + (_document.UsesCrLf ? " • CRLF" : " • LF");

    public bool IsModified => !string.Equals(Content, _lastSavedContent, StringComparison.Ordinal);

    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || IsSaving)
        {
            return false;
        }

        IsSaving = true;
        StatusMessage = "Saving atomically...";
        try
        {
            await _editService.SaveBuiltInEditAsync(
                _document.Handle.EditId,
                Content,
                _document.UsesCrLf,
                _document.HasUtf8Bom,
                CreateBackupOnSave,
                ct).ConfigureAwait(true);

            _lastSavedContent = Content;
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(DialogTitle));
            StatusMessage = CreateBackupOnSave
                ? "Saved atomically (.bak backup updated)."
                : "Saved atomically.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _editService.CloseEditSessionAsync(_document.Handle.EditId).ConfigureAwait(false);
    }

    partial void OnContentChanged(string value)
    {
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(DialogTitle));
        if (IsModified && !IsSaving)
        {
            StatusMessage = "Modified (Ctrl+S to save)";
        }
    }
}
