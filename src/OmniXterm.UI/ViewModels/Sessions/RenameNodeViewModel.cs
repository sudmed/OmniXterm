using CommunityToolkit.Mvvm.ComponentModel;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed partial class RenameNodeViewModel : ObservableObject
{
    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public RenameNodeViewModel(string itemKind, string currentName)
    {
        DialogTitle = $"Rename {itemKind}";
        PromptLabel = $"{itemKind} name *";
        _name = currentName;
    }

    public string DialogTitle { get; }

    public string PromptLabel { get; }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public bool TryValidate(out string validatedName)
    {
        validatedName = Name.Trim();
        if (string.IsNullOrEmpty(validatedName))
        {
            ValidationError = "Name is required.";
            return false;
        }

        ValidationError = string.Empty;
        return true;
    }

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));
}
