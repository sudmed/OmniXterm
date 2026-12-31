using Avalonia.Input;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalHostView
{
    public void OpenSearch()
    {
        if (IsDisposed)
        {
            return;
        }

        string? initialQuery = ExtractSingleLineSelection();
        Terminal.IsSearchActive = true;
        SearchBar.Open(initialQuery);
    }

    public void CloseSearch()
    {
        if (IsDisposed)
        {
            return;
        }

        SearchBar.Close();
        Terminal.IsSearchActive = false;
        Terminal.ClearSearchResults();
        Terminal.Focus();
    }

    public void NavigateSearch(bool previous)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!SearchBar.IsVisible && _searchSession.Matches.Count == 0)
        {
            OpenSearch();
            return;
        }

        SearchMatch? match = previous ? _searchSession.PreviousMatch() : _searchSession.NextMatch();
        ApplySearchStateToTerminal(match);
    }

    private void OnSearchQueryChanged(TerminalSearchOptions options)
    {
        if (IsDisposed)
        {
            return;
        }

        _searchSession.UpdateQuery(options);
        ApplySearchStateToTerminal(_searchSession.CurrentMatch);
    }

    private void OnHostKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsDisposed && SearchBar.IsVisible && e.Key == Key.Escape)
        {
            CloseSearch();
            e.Handled = true;
        }
    }

    private void OnSearchNextRequested() => NavigateSearch(previous: false);

    private void OnSearchPreviousRequested() => NavigateSearch(previous: true);

    private void ApplySearchStateToTerminal(SearchMatch? activeMatch, bool scrollToMatch = true)
    {
        Terminal.SetSearchResults(_searchSession.Matches, _searchSession.CurrentIndex);
        SearchBar.UpdateMatchStatus(_searchSession.CurrentIndex, _searchSession.Matches.Count);

        if (scrollToMatch && activeMatch is not null)
        {
            Terminal.ScrollToAbsoluteLine(activeMatch.AbsoluteLine);
        }
    }

    private string? ExtractSingleLineSelection()
    {
        if (Terminal.CurrentSelection is not { } selection || selection.IsEmpty)
        {
            return null;
        }

        string text = _sessionController.ScreenBuffer.ExtractText(selection);
        return string.IsNullOrEmpty(text) || TerminalPasteService.IsMultiLine(text) ? null : text;
    }
}
