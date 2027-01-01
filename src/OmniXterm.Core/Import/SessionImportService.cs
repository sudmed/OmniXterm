using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Import;

public sealed class SessionImportService : ISessionImportService
{
    private readonly IReadOnlyList<ISessionImporter> _importers;
    private readonly Dictionary<string, ISessionImporter> _byExtension;
    private readonly Dictionary<string, ISessionImporter> _byFormatName;

    public SessionImportService()
        : this(CreateDefaultImporters())
    {
    }

    public SessionImportService(IEnumerable<ISessionImporter> importers)
    {
        ArgumentNullException.ThrowIfNull(importers);

        _importers = importers.ToArray();
        _byExtension = new Dictionary<string, ISessionImporter>(StringComparer.OrdinalIgnoreCase);
        _byFormatName = new Dictionary<string, ISessionImporter>(StringComparer.OrdinalIgnoreCase);

        foreach (ISessionImporter importer in _importers)
        {
            ArgumentNullException.ThrowIfNull(importer);
            _byFormatName.TryAdd(importer.FormatName, importer);

            foreach (string ext in importer.SupportedExtensions)
            {
                string normalized = NormalizeExtension(ext);
                if (!string.IsNullOrEmpty(normalized))
                {
                    _byExtension.TryAdd(normalized, importer);
                }
            }
        }
    }

    public IReadOnlyList<ISessionImporter> Importers => _importers;

    public static IReadOnlyList<ISessionImporter> CreateDefaultImporters() =>
    [
        new MxtSessionsImporter(),
        new PuttyRegImporter(),
        new RdpFileImporter(),
        new AnsibleInventoryImporter(),
        new CsvSessionImporter(),
        new JsonSessionImporter(),
    ];

    public ISessionImporter? FindByExtension(string fileNameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrExtension))
        {
            return null;
        }

        string ext = Path.GetExtension(fileNameOrExtension);
        string normalized = NormalizeExtension(string.IsNullOrEmpty(ext) ? fileNameOrExtension : ext);
        return _byExtension.TryGetValue(normalized, out ISessionImporter? importer) ? importer : null;
    }

    public ISessionImporter? FindByFormatName(string formatName)
    {
        if (string.IsNullOrWhiteSpace(formatName))
        {
            return null;
        }

        return _byFormatName.TryGetValue(formatName.Trim(), out ISessionImporter? importer) ? importer : null;
    }

    public Task<ImportResult> ImportAsync(
        Stream input,
        string sourceName,
        string? formatName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        ISessionImporter importer = ResolveImporter(sourceName, formatName);
        return importer.ImportAsync(input, sourceName, ct);
    }

    public async Task<ImportResult> ImportFileAsync(
        string filePath,
        string? formatName = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        ISessionImporter importer = ResolveImporter(fullPath, formatName);

        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            16_384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return await importer.ImportAsync(stream, Path.GetFileName(fullPath), ct).ConfigureAwait(false);
    }

    private ISessionImporter ResolveImporter(string sourceName, string? formatName)
    {
        ISessionImporter? importer = !string.IsNullOrWhiteSpace(formatName)
            ? FindByFormatName(formatName)
            : FindByExtension(sourceName);

        if (importer is null)
        {
            string descriptor = !string.IsNullOrWhiteSpace(formatName)
                ? $"format '{formatName}'"
                : $"extension '{Path.GetExtension(sourceName)}'";
            throw new NotSupportedException($"No session importer is registered for {descriptor}.");
        }

        return importer;
    }

    private static string NormalizeExtension(string ext)
    {
        string trimmed = ext.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }
}
