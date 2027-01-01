using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;

namespace OmniXterm.UI.Controls.Terminal;

public sealed class TerminalControlAutomationPeer : ControlAutomationPeer, IValueProvider
{
    public TerminalControlAutomationPeer(TerminalControl owner)
        : base(owner)
    {
    }

    private TerminalControl OwnerTerminal => (TerminalControl)Owner;

    public bool IsReadOnly => !OwnerTerminal.IsEffectivelyEnabled;

    public string? Value => OwnerTerminal.GetAccessibleViewportText();

    public void SetValue(string? value)
    {
        if (IsReadOnly || string.IsNullOrEmpty(value))
        {
            return;
        }

        OwnerTerminal.SubmitAccessibleTextInput(value);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() =>
        AutomationControlType.Document;

    protected override string GetClassNameCore() => nameof(TerminalControl);

    protected override string GetNameCore()
    {
        string? baseName = base.GetNameCore();
        if (!string.IsNullOrWhiteSpace(baseName))
        {
            return baseName;
        }

        return string.IsNullOrWhiteSpace(OwnerTerminal.AccessibleName)
            ? "Terminal"
            : OwnerTerminal.AccessibleName;
    }

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
