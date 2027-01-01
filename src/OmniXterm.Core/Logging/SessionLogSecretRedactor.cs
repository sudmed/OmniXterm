using System.Text.RegularExpressions;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Logging;

public sealed class SessionLogSecretRedactor : ISecretRedactor
{
    private const RegexOptions SafePatternOptions =
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex PemPrivateKeyBlockRegex = new(
        @"-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]{0,40}PRIVATE KEY-----",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex PemPrivateKeyHeaderRegex = new(
        @"-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex BearerTokenRegex = new(
        @"(?i)\b(Bearer)[ \t]+[A-Za-z0-9._~+/=-]{6,}",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex BasicAuthRegex = new(
        @"(?i)\b(Basic)[ \t]+[A-Za-z0-9+/=]{8,}",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex UrlCredentialRegex = new(
        @"(?i)\b(https?|ssh|sftp|ftp)://([^:@/\s]{1,128}):([^@/\s]{1,256})@",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex KeyValueSecretRegex = new(
        @"(?i)\b(password|passwd|pwd|secret|api[_-]?key|access[_-]?token|auth[_-]?token|private[_-]?key|client[_-]?secret)[ \t]*([:=])[ \t]*(""[^""\r\n]{1,512}""|'[^'\r\n]{1,512}'|[^\s'"",;]{1,512})",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex KnownTokenPrefixRegex = new(
        @"\b(?:ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_-]{20,}|sk-[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,})\b",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex SecretIntroducerTailRegex = new(
        @"(?i)(?:\b(?:Bearer|Basic|password|passwd|pwd|secret|api[_-]?key|access[_-]?token|auth[_-]?token|private[_-]?key|client[_-]?secret)[ \t:=]*|\b(?:https?|ssh|sftp|ftp)://[^\s@]{0,256}|-----BEGIN[A-Z0-9 ]{0,40})$",
        SafePatternOptions,
        PatternTimeout);

    private static readonly Regex[] StreamingBoundaryPatterns =
    [
        PemPrivateKeyHeaderRegex,
        BearerTokenRegex,
        BasicAuthRegex,
        UrlCredentialRegex,
        KeyValueSecretRegex,
        KnownTokenPrefixRegex,
    ];

    private readonly ISecretRedactor? _innerRedactor;

    public SessionLogSecretRedactor(ISecretRedactor? innerRedactor = null)
    {
        _innerRedactor = innerRedactor;
    }

    public void RegisterSecret(ReadOnlySpan<char> secret) => _innerRedactor?.RegisterSecret(secret);

    public void ClearRegisteredSecrets() => _innerRedactor?.ClearRegisteredSecrets();

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        string current = _innerRedactor is not null ? _innerRedactor.Redact(input) : input;
        return ApplyPatternRedactions(current);
    }

    internal int FindSafeSplitIndex(string snapshot, int targetSplit, int overlapChars)
    {
        int split = Math.Clamp(targetSplit, 0, snapshot.Length);
        if (split == 0)
        {
            return 0;
        }

        split = PullBackPastRegexBoundaryMatches(snapshot, split, overlapChars);
        split = PullBackToTokenBoundary(snapshot, split, overlapChars);
        split = PullBackPastSecretIntroducer(snapshot, split);
        return Math.Max(0, split);
    }

    private static int PullBackPastRegexBoundaryMatches(string snapshot, int split, int overlapChars)
    {
        int scanStart = Math.Max(0, split - Math.Max(overlapChars * 2, 1024));
        int scanLen = snapshot.Length - scanStart;
        string window = snapshot.Substring(scanStart, scanLen);

        int earliest = split;
        foreach (Regex pattern in StreamingBoundaryPatterns)
        {
            foreach (Match match in pattern.Matches(window))
            {
                int absStart = scanStart + match.Index;
                int absEnd = absStart + match.Length;
                if (absStart < earliest && absEnd >= earliest)
                {
                    earliest = absStart;
                }
            }
        }

        return earliest;
    }

    private static int PullBackToTokenBoundary(string snapshot, int split, int overlapChars)
    {
        if (split <= 0 || split >= snapshot.Length)
        {
            return split;
        }

        if (char.IsWhiteSpace(snapshot[split - 1]) || char.IsWhiteSpace(snapshot[split]))
        {
            return split;
        }

        int minSplit = Math.Max(0, split - Math.Max(overlapChars, 512));
        for (int i = split - 1; i > minSplit; i--)
        {
            if (char.IsWhiteSpace(snapshot[i - 1]))
            {
                return i;
            }
        }

        return minSplit;
    }

    private static int PullBackPastSecretIntroducer(string snapshot, int split)
    {
        if (split <= 0)
        {
            return 0;
        }

        int lookbackStart = Math.Max(0, split - 128);
        string tail = snapshot.Substring(lookbackStart, split - lookbackStart);
        Match intro = SecretIntroducerTailRegex.Match(tail);
        if (intro.Success)
        {
            return lookbackStart + intro.Index;
        }

        return split;
    }

    private static string ApplyPatternRedactions(string input)
    {
        string result = PemPrivateKeyBlockRegex.Replace(input, ISecretRedactor.DefaultMask);
        result = PemPrivateKeyHeaderRegex.Replace(result, ISecretRedactor.DefaultMask);
        result = BearerTokenRegex.Replace(result, $"$1 {ISecretRedactor.DefaultMask}");
        result = BasicAuthRegex.Replace(result, $"$1 {ISecretRedactor.DefaultMask}");
        result = UrlCredentialRegex.Replace(result, $"$1://$2:{ISecretRedactor.DefaultMask}@");
        result = KeyValueSecretRegex.Replace(result, $"$1$2{ISecretRedactor.DefaultMask}");
        result = KnownTokenPrefixRegex.Replace(result, ISecretRedactor.DefaultMask);
        return result;
    }
}
