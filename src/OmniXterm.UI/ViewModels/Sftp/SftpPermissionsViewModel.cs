using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed record SftpPermissionsResult(
    uint UnixPermissions,
    int? UserId,
    int? GroupId,
    bool Recursive);

public sealed partial class SftpPermissionsViewModel : ObservableObject
{
    private bool _syncingOctal;

    [ObservableProperty]
    private bool _ownerRead;

    [ObservableProperty]
    private bool _ownerWrite;

    [ObservableProperty]
    private bool _ownerExecute;

    [ObservableProperty]
    private bool _groupRead;

    [ObservableProperty]
    private bool _groupWrite;

    [ObservableProperty]
    private bool _groupExecute;

    [ObservableProperty]
    private bool _otherRead;

    [ObservableProperty]
    private bool _otherWrite;

    [ObservableProperty]
    private bool _otherExecute;

    [ObservableProperty]
    private bool _setUid;

    [ObservableProperty]
    private bool _setGid;

    [ObservableProperty]
    private bool _stickyBit;

    [ObservableProperty]
    private string _octalText = "0644";

    [ObservableProperty]
    private string _userIdText = string.Empty;

    [ObservableProperty]
    private string _groupIdText = string.Empty;

    [ObservableProperty]
    private bool _applyRecursively;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public SftpPermissionsViewModel(SftpFileItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(target);
        TargetName = target.Name;
        TargetPath = target.FullPath;
        IsDirectory = target.IsDirectory;
        IsSymlink = target.IsSymlink;
        ApplyModeToCheckboxes(target.UnixPermissions & 0x0FFF);
        if (int.TryParse(target.Owner, out int uid))
        {
            UserIdText = uid.ToString();
        }

        if (int.TryParse(target.Group, out int gid))
        {
            GroupIdText = gid.ToString();
        }
    }

    public string TargetName { get; }

    public string TargetPath { get; }

    public bool IsDirectory { get; }

    public bool IsSymlink { get; }

    public string DialogTitle => $"Permissions — {TargetName}";

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public string SymbolicPreview =>
        UnixPermissionsFormatter.Format(ComputeUnixMode(), IsDirectory, IsSymlink);

    public uint ComputeUnixMode()
    {
        uint mode = 0;
        if (OwnerRead) mode |= 0x0100;
        if (OwnerWrite) mode |= 0x0080;
        if (OwnerExecute) mode |= 0x0040;
        if (GroupRead) mode |= 0x0020;
        if (GroupWrite) mode |= 0x0010;
        if (GroupExecute) mode |= 0x0008;
        if (OtherRead) mode |= 0x0004;
        if (OtherWrite) mode |= 0x0002;
        if (OtherExecute) mode |= 0x0001;
        if (SetUid) mode |= 0x0800;
        if (SetGid) mode |= 0x0400;
        if (StickyBit) mode |= 0x0200;
        return mode;
    }

    public bool TryBuildResult(out SftpPermissionsResult? result)
    {
        result = null;
        ValidationError = string.Empty;

        if (!TryParseOctal(OctalText, out uint octalMode))
        {
            ValidationError = "Octal permissions must be 3 or 4 octal digits (e.g. 0755 or 644).";
            OnPropertyChanged(nameof(HasValidationError));
            return false;
        }

        int? uid = null;
        if (!string.IsNullOrWhiteSpace(UserIdText))
        {
            if (!int.TryParse(UserIdText.Trim(), out int parsedUid) || parsedUid < 0)
            {
                ValidationError = "UID must be a non-negative integer.";
                OnPropertyChanged(nameof(HasValidationError));
                return false;
            }

            uid = parsedUid;
        }

        int? gid = null;
        if (!string.IsNullOrWhiteSpace(GroupIdText))
        {
            if (!int.TryParse(GroupIdText.Trim(), out int parsedGid) || parsedGid < 0)
            {
                ValidationError = "GID must be a non-negative integer.";
                OnPropertyChanged(nameof(HasValidationError));
                return false;
            }

            gid = parsedGid;
        }

        OnPropertyChanged(nameof(HasValidationError));
        result = new SftpPermissionsResult(octalMode, uid, gid, IsDirectory && ApplyRecursively);
        return true;
    }

    partial void OnOwnerReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOwnerWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOwnerExecuteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnGroupExecuteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherReadChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherWriteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnOtherExecuteChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnSetUidChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnSetGidChanged(bool value) => SyncOctalFromCheckboxes();
    partial void OnStickyBitChanged(bool value) => SyncOctalFromCheckboxes();

    partial void OnOctalTextChanged(string value)
    {
        if (_syncingOctal)
        {
            return;
        }

        if (TryParseOctal(value, out uint mode))
        {
            ValidationError = string.Empty;
            OnPropertyChanged(nameof(HasValidationError));
            ApplyModeToCheckboxes(mode);
        }
    }

    private void SyncOctalFromCheckboxes()
    {
        if (_syncingOctal)
        {
            return;
        }

        _syncingOctal = true;
        try
        {
            uint mode = ComputeUnixMode();
            OctalText = Convert.ToString(mode, 8).PadLeft(4, '0');
            OnPropertyChanged(nameof(SymbolicPreview));
        }
        finally
        {
            _syncingOctal = false;
        }
    }

    private void ApplyModeToCheckboxes(uint mode)
    {
        _syncingOctal = true;
        try
        {
            OwnerRead = (mode & 0x0100) != 0;
            OwnerWrite = (mode & 0x0080) != 0;
            OwnerExecute = (mode & 0x0040) != 0;
            GroupRead = (mode & 0x0020) != 0;
            GroupWrite = (mode & 0x0010) != 0;
            GroupExecute = (mode & 0x0008) != 0;
            OtherRead = (mode & 0x0004) != 0;
            OtherWrite = (mode & 0x0002) != 0;
            OtherExecute = (mode & 0x0001) != 0;
            SetUid = (mode & 0x0800) != 0;
            SetGid = (mode & 0x0400) != 0;
            StickyBit = (mode & 0x0200) != 0;
            OctalText = Convert.ToString(mode & 0x0FFF, 8).PadLeft(4, '0');
            OnPropertyChanged(nameof(SymbolicPreview));
        }
        finally
        {
            _syncingOctal = false;
        }
    }

    private static bool TryParseOctal(string? text, out uint mode)
    {
        mode = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.Length is < 3 or > 4)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (c is < '0' or > '7')
            {
                return false;
            }
        }

        mode = Convert.ToUInt32(trimmed, 8);
        return mode <= 0x0FFF;
    }
}
