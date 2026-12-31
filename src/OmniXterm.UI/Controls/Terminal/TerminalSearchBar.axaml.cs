using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalSearchBar : UserControl
{
    public TerminalSearchBar()
    {
        InitializeComponent();

        AutomationProperties.SetAutomationId(this, "TerminalSearchBar");
        AutomationProperties.SetAutomationId(QueryTextBox, "TerminalSearchQueryBox");
        AutomationProperties.SetAutomationId(MatchCountText, "TerminalSearchMatchCount");
        AutomationProperties.SetAutomationId(CaseSensitiveToggle, "TerminalSearchCaseToggle");
        AutomationProperties.SetAutomationId(RegexToggle, "TerminalSearchRegexToggle");
        AutomationProperties.SetAutomationId(PreviousButton, "TerminalSearchPrevButton");
        AutomationProperties.SetAutomationId(NextButton, "TerminalSearchNextButton");
        AutomationProperties.SetAutomationId(CloseButton, "TerminalSearchCloseButton");

        AddHandler(KeyDownEvent, OnSearchBarKeyDown, RoutingStrategies.Tunnel);
    }

    public string QueryText
    {
        get => QueryTextBox.Text ?? string.Empty;
        set => QueryTextBox.Text = value;
    }

    public bool IsCaseSensitive
    {
        get => CaseSensitiveToggle.IsChecked == true;
        set => CaseSensitiveToggle.IsChecked = value;
    }

    public bool IsRegex
    {
        get => RegexToggle.IsChecked == true;
        set => RegexToggle.IsChecked = value;
    }

    public string MatchStatusText => MatchCountText.Text ?? string.Empty;

    public event Action<TerminalSearchOptions>? QueryChanged;

    public event Action? NextRequested;

    public event Action? PreviousRequested;

    public event Action? CloseRequested;

    public TerminalSearchOptions BuildOptions() =>
        new(QueryText, IsRegex, IsCaseSensitive);

    public void Open(string? initialQuery = null)
    {
        IsVisible = true;
        if (!string.IsNullOrEmpty(initialQuery))
        {
            QueryTextBox.Text = initialQuery;
        }

        if (!QueryTextBox.Focus())
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (IsVisible)
                    {
                        QueryTextBox.Focus();
                        QueryTextBox.SelectAll();
                    }
                },
                DispatcherPriority.Input);
        }
        else
        {
            QueryTextBox.SelectAll();
        }

        NotifyQueryChanged();
    }

    public void Close()
    {
        IsVisible = false;
        UpdateMatchStatus(-1, 0);
    }

    public void UpdateMatchStatus(int currentIndex, int totalMatches)
    {
        if (totalMatches <= 0 || currentIndex < 0)
        {
            MatchCountText.Text = "0 / 0";
            return;
        }

        MatchCountText.Text = $"{currentIndex + 1} / {totalMatches}";
    }

    private void OnSearchBarKeyDown(object? sender, KeyEventArgs e)
    {
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;

        if (e.Key == Key.Escape)
        {
            CloseRequested?.Invoke();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.F3 or Key.Enter or Key.Return)
        {
            if (shift)
            {
                PreviousRequested?.Invoke();
            }
            else
            {
                NextRequested?.Invoke();
            }

            e.Handled = true;
        }
    }

    private void OnQueryTextChanged(object? sender, TextChangedEventArgs e) => NotifyQueryChanged();

    private void OnOptionToggled(object? sender, RoutedEventArgs e) => NotifyQueryChanged();

    private void OnPreviousClicked(object? sender, RoutedEventArgs e) => PreviousRequested?.Invoke();

    private void OnNextClicked(object? sender, RoutedEventArgs e) => NextRequested?.Invoke();

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void NotifyQueryChanged()
    {
        if (IsVisible)
        {
            QueryChanged?.Invoke(BuildOptions());
        }
    }
}
