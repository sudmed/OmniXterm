using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class AnsibleInventoryImporter : ISessionImporter
{
    public const string ImporterFormatName = "Ansible Inventory (*.ini;*.yml;*.yaml)";

    private static readonly string[] Extensions = [".ini", ".yml", ".yaml", ".hosts", ".inventory"];

    public string FormatName => ImporterFormatName;

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public async Task<ImportResult> ImportAsync(
        Stream input,
        string sourceName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        byte[] rawBytes = await ImportEncodingHelper.ReadAllBytesBoundedAsync(input, ct: ct).ConfigureAwait(false);
        string text = ImportEncodingHelper.DecodeTextAuto(rawBytes, out _);

        bool isYaml = DetectYaml(sourceName, text);
        return isYaml
            ? AnsibleYamlParser.Parse(text, FormatName, sourceName, ct)
            : AnsibleIniParser.Parse(text, FormatName, sourceName, ct);
    }

    private static bool DetectYaml(string sourceName, string text)
    {
        string ext = Path.GetExtension(sourceName);
        if (ext.Equals(".yml", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ext.Equals(".ini", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
            {
                continue;
            }

            if (trimmed.StartsWith("---", StringComparison.Ordinal) || trimmed.EndsWith(':'))
            {
                return true;
            }

            if (trimmed.StartsWith('['))
            {
                return false;
            }

            break;
        }

        return false;
    }
}
