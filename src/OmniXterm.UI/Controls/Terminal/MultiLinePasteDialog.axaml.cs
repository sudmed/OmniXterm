using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class MultiLinePasteDialog : Window
{
    private const int MaxPreviewChars = 4096;

    public MultiLinePasteDialog()
        : this(string.Empty, 0)
    {
    }

    public MultiLinePasteDialog(string payloadText, int lineCount)
    {
        InitializeComponent();

        PayloadText = payloadText ?? string.Empty;
        LineCount = Math.Max(0, lineCount);

        AutomationProperties.SetAutomationId(this, "MultiLinePasteDialog");
        AutomationProperties.SetAutomationId(PreviewTextBox, "MultiLinePastePreview");
        AutomationProperties.SetAutomationId(PasteButton, "MultiLinePasteConfirmButton");
        AutomationProperties.SetAutomationId(CancelButton, "MultiLinePasteCancelButton");

        SummaryTextBlock.Text =
            $"You are about to paste {LineCount} lines ({PayloadText.Length} characters) into the terminal. " +
            "Commands ending with newlines may execute immediately.";
        PreviewTextBox.Text = FormatPreview(PayloadText);
    }

    public string PayloadText { get; }

    public int LineCount { get; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        _ = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, enabled: true);
        CancelButton.Focus();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close(false);

    private void OnPasteClicked(object? sender, RoutedEventArgs e) => Close(true);

    private static string FormatPreview(string text)
    {
        if (text.Length <= MaxPreviewChars)
        {
            return text;
        }

        int omitted = text.Length - MaxPreviewChars;
        return $"{text[..MaxPreviewChars]}{Environment.NewLine}... ({omitted} more characters omitted)";
    }
}
