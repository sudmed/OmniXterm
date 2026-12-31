using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Highlighting;

public static class BuiltInHighlightRules
{
    private static readonly uint RedFg = new TerminalColor(244, 67, 54).ToRgba();
    private static readonly uint AmberFg = new TerminalColor(255, 193, 7).ToRgba();
    private static readonly uint GreenFg = new TerminalColor(76, 175, 80).ToRgba();
    private static readonly uint CyanFg = new TerminalColor(0, 188, 212).ToRgba();
    private static readonly uint BlueFg = new TerminalColor(100, 181, 246).ToRgba();
    private static readonly uint PurpleFg = new TerminalColor(186, 104, 200).ToRgba();
    private static readonly uint MutedGrayFg = new TerminalColor(158, 158, 158).ToRgba();
    private static readonly uint TealFg = new TerminalColor(77, 208, 225).ToRgba();
    private static readonly uint OrangeFg = new TerminalColor(255, 152, 0).ToRgba();

    public static IReadOnlyList<HighlightRule> GetRules(HighlightProfile profiles)
    {
        if (profiles == HighlightProfile.None)
        {
            return [];
        }

        var rules = new List<HighlightRule>();

        if (profiles.HasFlag(HighlightProfile.LinuxSyslog))
        {
            AddLinuxSyslogRules(rules);
        }

        if (profiles.HasFlag(HighlightProfile.NetworkAddresses))
        {
            AddNetworkAddressRules(rules);
        }

        if (profiles.HasFlag(HighlightProfile.Uuids))
        {
            AddUuidRules(rules);
        }

        if (profiles.HasFlag(HighlightProfile.HttpStatus))
        {
            AddHttpStatusRules(rules);
        }

        if (profiles.HasFlag(HighlightProfile.LogLevels))
        {
            AddLogLevelRules(rules);
        }

        if (profiles.HasFlag(HighlightProfile.CiscoCli))
        {
            AddCiscoCliRules(rules);
        }

        return rules;
    }

    private static void AddLinuxSyslogRules(List<HighlightRule> rules)
    {
        rules.Add(new HighlightRule(
            Name: "Syslog.IsoTimestamp",
            Pattern: @"\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d{1,9})?(?:Z|[+-]\d{2}:?\d{2})?\b",
            ForegroundRgba: MutedGrayFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 20));

        rules.Add(new HighlightRule(
            Name: "Syslog.BsdTimestamp",
            Pattern: @"\b(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)\s+\d{1,2}\s+\d{2}:\d{2}:\d{2}\b",
            ForegroundRgba: MutedGrayFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 20));

        rules.Add(new HighlightRule(
            Name: "Syslog.DaemonPid",
            Pattern: @"\b[a-zA-Z0-9_.-]+\[\d+\]:",
            ForegroundRgba: TealFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 30));
    }

    private static void AddNetworkAddressRules(List<HighlightRule> rules)
    {
        const string octet = @"(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)";
        rules.Add(new HighlightRule(
            Name: "Network.IPv4",
            Pattern: $@"\b{octet}\.{octet}\.{octet}\.{octet}(?:/(?:3[0-2]|[12]?\d)|:\d{{1,5}})?\b",
            ForegroundRgba: CyanFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 50));

        rules.Add(new HighlightRule(
            Name: "Network.IPv6",
            Pattern: BuildIpv6Pattern(),
            ForegroundRgba: CyanFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 45));

        rules.Add(new HighlightRule(
            Name: "Network.MacAddress",
            Pattern: @"\b(?:[0-9a-fA-F]{2}[:-]){5}[0-9a-fA-F]{2}\b",
            ForegroundRgba: BlueFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 48));
    }

    private static string BuildIpv6Pattern()
    {
        const string h = "[0-9a-fA-F]{1,4}";
        const string cidr = @"(?:/(?:12[0-8]|1[01]\d|[1-9]?\d))?";
        const string wordTail = cidr + @"\b";
        const string colonTail = @"(?:/(?:12[0-8]|1[01]\d|[1-9]?\d)\b|\B)";

        // Prefix-factored with \b/\B boundaries (no lookarounds) so RegexOptions.NonBacktracking
        // compiles this rule into a linear-time automaton with zero DynamicMethod JIT overhead.
        return
            $@"\b{h}:(?:" +
            $@"{h}:(?:" +
            $@"{h}:(?:" +
            $@"{h}:(?:" +
            $@"{h}:(?:" +
            $@"{h}:(?:" +
            $@"{h}:(?:{h}{wordTail}|:{colonTail})|" +
            $@":{h}{wordTail}|" +
            $@":{colonTail})|" +
            $@"(?::{h}){{1,2}}{wordTail}|" +
            $@":{colonTail})|" +
            $@"(?::{h}){{1,3}}{wordTail}|" +
            $@":{colonTail})|" +
            $@"(?::{h}){{1,4}}{wordTail}|" +
            $@":{colonTail})|" +
            $@"(?::{h}){{1,5}}{wordTail}|" +
            $@":{colonTail})|" +
            $@"(?::{h}){{1,6}}{wordTail}|" +
            $@":{colonTail})|" +
            $@"\B:(?:(?::{h}){{1,7}}{wordTail}|:{colonTail})";
    }

    private static void AddUuidRules(List<HighlightRule> rules)
    {
        rules.Add(new HighlightRule(
            Name: "Uuid.Rfc4122",
            Pattern: @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
            ForegroundRgba: PurpleFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 55));
    }

    private static void AddHttpStatusRules(List<HighlightRule> rules)
    {
        rules.Add(new HighlightRule(
            Name: "Http.Status5xx",
            Pattern: @"\b(?:HTTP/\d(?:\.\d)?\s+|status[=:\s]+)5\d\d\b",
            ForegroundRgba: RedFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 75));

        rules.Add(new HighlightRule(
            Name: "Http.Status4xx",
            Pattern: @"\b(?:HTTP/\d(?:\.\d)?\s+|status[=:\s]+)4\d\d\b",
            ForegroundRgba: AmberFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 70));

        rules.Add(new HighlightRule(
            Name: "Http.Status3xx",
            Pattern: @"\b(?:HTTP/\d(?:\.\d)?\s+|status[=:\s]+)3\d\d\b",
            ForegroundRgba: CyanFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 65));

        rules.Add(new HighlightRule(
            Name: "Http.Status2xx",
            Pattern: @"\b(?:HTTP/\d(?:\.\d)?\s+|status[=:\s]+)2\d\d\b",
            ForegroundRgba: GreenFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 65));
    }

    private static void AddLogLevelRules(List<HighlightRule> rules)
    {
        rules.Add(new HighlightRule(
            Name: "LogLevel.Error",
            Pattern: @"\b(?:FATAL|CRITICAL|CRIT|EMERG|ALERT|ERROR|ERR|FAIL(?:ED|URE)?|EXCEPTION|PANIC)\b",
            ForegroundRgba: RedFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 90));

        rules.Add(new HighlightRule(
            Name: "LogLevel.Warning",
            Pattern: @"\b(?:WARNING|WARN|DEPRECATED|RETRY)\b",
            ForegroundRgba: AmberFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 80));

        rules.Add(new HighlightRule(
            Name: "LogLevel.Info",
            Pattern: @"\b(?:INFO|NOTICE|SUCCESS|PASSED|OK)\b",
            ForegroundRgba: GreenFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 60));

        rules.Add(new HighlightRule(
            Name: "LogLevel.Debug",
            Pattern: @"\b(?:DEBUG|TRACE|VERBOSE)\b",
            ForegroundRgba: MutedGrayFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Dim,
            Priority: 35));
    }

    private static void AddCiscoCliRules(List<HighlightRule> rules)
    {
        rules.Add(new HighlightRule(
            Name: "Cisco.SyslogFacility",
            Pattern: @"%[A-Z0-9_]+-[0-7]-[A-Z0-9_]+",
            ForegroundRgba: OrangeFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 85,
            CaseSensitive: true));

        rules.Add(new HighlightRule(
            Name: "Cisco.Interface",
            Pattern: @"\b(?:TenGigabitEthernet|GigabitEthernet|FastEthernet|Ethernet|Loopback|Port-channel|Tunnel|Vlan|Te|Gi|Fa|Eth|Lo|Po)\d+(?:/\d+)*(?:\.\d+)?\b",
            ForegroundRgba: BlueFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.None,
            Priority: 52));

        rules.Add(new HighlightRule(
            Name: "Cisco.InterfaceDown",
            Pattern: @"\b(?:administratively down|err-disabled|down/down)\b",
            ForegroundRgba: RedFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 88));

        rules.Add(new HighlightRule(
            Name: "Cisco.InterfaceUp",
            Pattern: @"\bup/up\b",
            ForegroundRgba: GreenFg,
            BackgroundRgba: null,
            ExtraAttributes: CellAttributes.Bold,
            Priority: 72));
    }
}
