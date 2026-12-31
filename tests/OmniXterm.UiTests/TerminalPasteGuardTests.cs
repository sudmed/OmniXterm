using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalPasteGuardTests
{
    [AvaloniaFact]
    public async Task MultiLine_Paste_Asks_Confirmation_And_Cancels_When_Declined()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "echo one\necho two\necho three" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        var received = new List<string>();

        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(ConfirmMultiLinePaste: true),
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        bool pasted = await control.PasteFromClipboardAsync();

        Assert.False(pasted);
        Assert.Equal(1, confirmer.CallCount);
        Assert.Equal(3, confirmer.LastLineCount);
        Assert.Empty(received);
    }

    [AvaloniaFact]
    public async Task MultiLine_Paste_Sends_Bracketed_Payload_When_Approved_And_Mode_Active()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var parser = new VtTerminalParser(buffer);
        parser.Feed("\x1b[?2004h"u8);

        var clipboard = new InMemoryTerminalClipboard { Text = "line1\r\nline2\x1b[201~injected" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = true };
        var received = new List<string>();

        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(ConfirmMultiLinePaste: true),
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        bool pasted = await control.PasteFromClipboardAsync();

        Assert.True(pasted);
        Assert.Equal(1, confirmer.CallCount);
        Assert.Single(received);
        Assert.Equal("\x1b[200~line1\rline2injected\x1b[201~", received[0]);
    }

    [AvaloniaFact]
    public async Task SingleLine_Paste_Does_Not_Invoke_MultiLine_Confirmer()
    {
        using var buffer = new TerminalScreenBuffer(80, 24);
        var clipboard = new InMemoryTerminalClipboard { Text = "git status" };
        var confirmer = new StubMultiLinePasteConfirmer { Approve = false };
        var received = new List<string>();

        var control = new TerminalControl
        {
            ScreenBuffer = buffer,
            Clipboard = clipboard,
            MultiLinePasteConfirmer = confirmer,
            Options = new TerminalViewOptions(ConfirmMultiLinePaste: true),
        };
        control.InputGenerated += data => received.Add(Encoding.UTF8.GetString(data.Span));

        bool pasted = await control.PasteFromClipboardAsync();

        Assert.True(pasted);
        Assert.Equal(0, confirmer.CallCount);
        Assert.Single(received);
        Assert.Equal("git status", received[0]);
    }

    [AvaloniaFact]
    public void MultiLinePasteDialog_Displays_LineCount_And_Preview_And_Closes_Cleanly()
    {
        var dialog = new MultiLinePasteDialog("cmd1\ncmd2\ncmd3", 3);
        dialog.Show();

        Assert.Equal(3, dialog.LineCount);
        Assert.Equal("cmd1\ncmd2\ncmd3", dialog.PayloadText);

        var preview = dialog.FindControl<TextBox>("PreviewTextBox");
        var summary = dialog.FindControl<TextBlock>("SummaryTextBlock");
        Assert.NotNull(preview);
        Assert.NotNull(summary);
        Assert.Contains("3 lines", summary!.Text, StringComparison.Ordinal);
        Assert.Equal("cmd1\ncmd2\ncmd3", preview!.Text);

        dialog.Close();
    }

    [Theory]
    [InlineData("before\x1b[20\x1b[201~1~after", "beforeafter")]
    [InlineData("before\x1b[20\x1b[200~0~after", "beforeafter")]
    [InlineData("before\u009b201~injected", "beforeinjected")]
    [InlineData("before\u009b200~injected", "beforeinjected")]
    [InlineData("a\u009b20\u009b201~1~b", "ab")]
    public void Bracketed_Paste_Sanitizes_Nested_And_C1_Paste_Markers(string input, string expectedInner)
    {
        byte[] encoded = TerminalKeyEncoder.EncodePastePayload(input, TerminalModeFlags.BracketedPaste);
        string text = Encoding.UTF8.GetString(encoded);

        Assert.StartsWith("\x1b[200~", text, StringComparison.Ordinal);
        Assert.EndsWith("\x1b[201~", text, StringComparison.Ordinal);

        string inner = text[6..^6];
        Assert.Equal(expectedInner, inner);
        Assert.DoesNotContain("\x1b[200~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[201~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b200~", inner, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b201~", inner, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task MultiLinePasteDialog_Confirm_And_Cancel_Return_Expected_Dialog_Result()
    {
        var owner = new Window { Width = 400, Height = 300 };
        owner.Show();

        var confirmDialog = new MultiLinePasteDialog("line1\nline2", 2);
        Task<bool> confirmTask = confirmDialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();

        Button confirmButton = confirmDialog.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.IsDefault || (b.Content?.ToString()?.Contains("Paste", StringComparison.OrdinalIgnoreCase) ?? false));
        confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(await confirmTask);

        var cancelDialog = new MultiLinePasteDialog("line1\nline2", 2);
        Task<bool> cancelTask = cancelDialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();

        Button cancelButton = cancelDialog.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.IsCancel || (b.Content?.ToString()?.Contains("Cancel", StringComparison.OrdinalIgnoreCase) ?? false));
        cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.False(await cancelTask);

        owner.Close();
    }
}
