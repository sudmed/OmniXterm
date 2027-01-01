using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed record FolderColorOption(string Label, string Hex, IBrush SwatchBrush);

public sealed partial class FolderEditorViewModel : ObservableObject
{
    public const string DefaultNewFolderName = "New folder";

    private static readonly IBrush DefaultFolderSwatchBrush = new SolidColorBrush(Color.Parse("#D7A94A"));

    private readonly SessionFolder? _existing;
    private readonly HashSet<string> _excludedParentIds;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private FolderChoice? _selectedParent;

    [ObservableProperty]
    private string _colorHex = string.Empty;

    [ObservableProperty]
    private string _defaultUsername = string.Empty;

    [ObservableProperty]
    private string _inheritedTagsText = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public FolderEditorViewModel(
        IReadOnlyList<SessionFolder> existingFolders,
        SessionFolder? existing = null,
        string? defaultParentId = null)
    {
        ArgumentNullException.ThrowIfNull(existingFolders);
        _existing = existing;
        _excludedParentIds = CollectExcludedSubtreeIds(existingFolders, existing?.Id);

        AvailableParents = BuildParentChoices(existingFolders, _excludedParentIds);
        if (existing is not null)
        {
            Name = existing.Name;
            ColorHex = existing.ColorHex ?? string.Empty;
            DefaultUsername = existing.Overrides?.Username ?? string.Empty;
            InheritedTagsText = existing.Overrides?.Tags is { Count: > 0 } tags
                ? string.Join(", ", tags)
                : string.Empty;
            SelectedParent = AvailableParents.FirstOrDefault(p =>
                string.Equals(p.Id, existing.ParentId, StringComparison.Ordinal)) ?? AvailableParents[0];
        }
        else
        {
            Name = DefaultNewFolderName;
            SelectedParent = AvailableParents.FirstOrDefault(p =>
                string.Equals(p.Id, defaultParentId, StringComparison.Ordinal)) ?? AvailableParents[0];
        }
    }

    public static IReadOnlyList<FolderColorOption> PresetColorOptions { get; } =
    [
        new("Default", string.Empty, DefaultFolderSwatchBrush),
        new("Crimson", "#D32F2F", new SolidColorBrush(Color.Parse("#D32F2F"))),
        new("Amber", "#E67E22", new SolidColorBrush(Color.Parse("#E67E22"))),
        new("Gold", "#D7A94A", new SolidColorBrush(Color.Parse("#D7A94A"))),
        new("Emerald", "#2E7D32", new SolidColorBrush(Color.Parse("#2E7D32"))),
        new("Teal", "#00897B", new SolidColorBrush(Color.Parse("#00897B"))),
        new("Cyan", "#00ACC1", new SolidColorBrush(Color.Parse("#00ACC1"))),
        new("Blue", "#1976D2", new SolidColorBrush(Color.Parse("#1976D2"))),
        new("Indigo", "#3F51B5", new SolidColorBrush(Color.Parse("#3F51B5"))),
        new("Violet", "#8E24AA", new SolidColorBrush(Color.Parse("#8E24AA"))),
        new("Rose", "#D81B60", new SolidColorBrush(Color.Parse("#D81B60"))),
        new("Slate", "#607D8B", new SolidColorBrush(Color.Parse("#607D8B"))),
    ];

    public IReadOnlyList<FolderColorOption> PresetColors => PresetColorOptions;

    public bool IsNew => _existing is null;

    public string DialogTitle => "Folder edition";

    public IReadOnlyList<FolderChoice> AvailableParents { get; }

    public IBrush SelectedColorBrush => ResolveSwatchBrush(ColorHex);

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public SessionFolder? Result { get; private set; }

    public void SelectPresetColor(string? hex)
    {
        ColorHex = hex ?? string.Empty;
    }

    public bool TryValidateAndBuild(out SessionFolder? built)
    {
        built = null;
        ValidationError = string.Empty;

        string trimmedName = Name.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            ValidationError = "Folder name is required.";
            return false;
        }

        if (SelectedParent?.Id is { } parentId && _excludedParentIds.Contains(parentId))
        {
            ValidationError = "A folder cannot be moved into itself or one of its subfolders.";
            return false;
        }

        string trimmedColor = ColorHex.Trim();
        if (!string.IsNullOrEmpty(trimmedColor) && !Color.TryParse(trimmedColor, out _))
        {
            ValidationError = "Color must be a valid hex code such as #D32F2F.";
            return false;
        }

        string[] tags = string.IsNullOrWhiteSpace(InheritedTagsText)
            ? Array.Empty<string>()
            : InheritedTagsText
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        SessionOverrides? prev = _existing?.Overrides;
        var overrides = new SessionOverrides(
            Username: string.IsNullOrWhiteSpace(DefaultUsername) ? null : DefaultUsername.Trim(),
            CredentialRef: prev?.CredentialRef,
            Proxy: prev?.Proxy,
            ThemeName: prev?.ThemeName,
            FontFamily: prev?.FontFamily,
            FontSize: prev?.FontSize,
            SftpAutoOpen: prev?.SftpAutoOpen,
            X11Forwarding: prev?.X11Forwarding,
            KeepAliveSeconds: prev?.KeepAliveSeconds,
            Tags: tags.Length > 0 ? tags : null,
            EnvironmentVariables: prev?.EnvironmentVariables);

        bool hasOverrides = overrides != new SessionOverrides();
        built = new SessionFolder(
            Id: _existing?.Id ?? $"f-{Guid.NewGuid():N}"[..10],
            ParentId: SelectedParent?.Id,
            Name: trimmedName,
            ColorHex: string.IsNullOrEmpty(trimmedColor) ? null : trimmedColor,
            Overrides: hasOverrides ? overrides : null);
        Result = built;
        return true;
    }

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));

    partial void OnColorHexChanged(string value) => OnPropertyChanged(nameof(SelectedColorBrush));

    private static IBrush ResolveSwatchBrush(string? colorHex)
    {
        if (!string.IsNullOrWhiteSpace(colorHex) && Color.TryParse(colorHex.Trim(), out Color parsed))
        {
            return new SolidColorBrush(parsed);
        }

        return DefaultFolderSwatchBrush;
    }

    private static HashSet<string> CollectExcludedSubtreeIds(
        IReadOnlyList<SessionFolder> folders,
        string? rootFolderId)
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rootFolderId))
        {
            return excluded;
        }

        var childrenByParent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (SessionFolder folder in folders)
        {
            if (!string.IsNullOrWhiteSpace(folder.ParentId))
            {
                if (!childrenByParent.TryGetValue(folder.ParentId, out List<string>? list))
                {
                    list = [];
                    childrenByParent[folder.ParentId] = list;
                }

                list.Add(folder.Id);
            }
        }

        var stack = new Stack<string>();
        stack.Push(rootFolderId);
        while (stack.Count > 0)
        {
            string current = stack.Pop();
            if (!excluded.Add(current))
            {
                continue;
            }

            if (childrenByParent.TryGetValue(current, out List<string>? children))
            {
                foreach (string childId in children)
                {
                    stack.Push(childId);
                }
            }
        }

        return excluded;
    }

    private static IReadOnlyList<FolderChoice> BuildParentChoices(
        IReadOnlyList<SessionFolder> folders,
        HashSet<string> excludedIds)
    {
        var choices = new List<FolderChoice>(folders.Count + 1) { new(null, "User sessions (Root)") };
        foreach (SessionFolder folder in folders)
        {
            if (folder.IsReadOnly || excludedIds.Contains(folder.Id))
            {
                continue;
            }

            choices.Add(new FolderChoice(folder.Id, folder.Name));
        }

        return choices;
    }
}
