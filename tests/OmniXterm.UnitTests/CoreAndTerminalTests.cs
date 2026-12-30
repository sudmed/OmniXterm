using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.Terminal.Core;
using OmniXterm.UI.Platform;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class CoreAndTerminalTests
{
    [Fact]
    public void SessionRegistry_Registers_And_Retrieves_Sessions()
    {
        var registry = new SessionRegistry();
        var id = Guid.NewGuid();
        var descriptor = new SessionDescriptor(id, "prod-bastion", SessionProtocol.Ssh, "10.0.0.10", 22);

        registry.Register(descriptor);

        Assert.Equal(1, registry.Count);
        Assert.True(registry.TryGet(id, out SessionDescriptor? loaded));
        Assert.Equal(descriptor, loaded);
        Assert.True(registry.Remove(id));
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void SessionRegistry_Rejects_Duplicate_And_Empty_Id()
    {
        var registry = new SessionRegistry();
        var empty = new SessionDescriptor(Guid.Empty, "bad", SessionProtocol.LocalShell);
        Assert.Throws<ArgumentException>(() => registry.Register(empty));

        var id = Guid.NewGuid();
        var valid = new SessionDescriptor(id, "local", SessionProtocol.LocalShell);
        registry.Register(valid);
        Assert.Throws<InvalidOperationException>(() => registry.Register(valid));
    }

    [Fact]
    public void TerminalScreenBuffer_Writes_Scrolls_And_Resizes()
    {
        var buffer = new TerminalScreenBuffer(new TerminalSize(6, 2));
        buffer.Write("hello\r\nworld\r\nnext");

        Assert.Equal("world", buffer.GetRowText(0));
        Assert.Equal("next", buffer.GetRowText(1));

        buffer.Resize(new TerminalSize(10, 3));
        Assert.Equal(new TerminalSize(10, 3), buffer.Size);
        Assert.Equal("world", buffer.GetRowText(0));
        Assert.Equal("next", buffer.GetRowText(1));
        Assert.Equal(string.Empty, buffer.GetRowText(2));
    }

    [Fact]
    public void Win32DwmInterop_Uses_Win10_Attribute_20_And_Handles_Zero_Handle_Safely()
    {
        Assert.Equal(20, Win32DwmInterop.DwmwaUseImmersiveDarkMode);
        Assert.False(Win32DwmInterop.TryApplyDarkTitleBar(nint.Zero, enabled: true));
    }
}
