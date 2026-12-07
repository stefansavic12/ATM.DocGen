using System.Text.RegularExpressions;

namespace Atm.DocGen.Renderer.Storage;

internal interface IDocumentStore
{
    Task<string> WriteAsync(
        string documentType,
        Guid archiveId,
        ReadOnlyMemory<byte> pdf,
        CancellationToken cancellationToken = default);

    Task<byte[]> ReadAsync(string key, CancellationToken cancellationToken = default);

    Task<byte[]> ReadAsync(string documentType, Guid archiveId, CancellationToken cancellationToken = default);
}

internal sealed class DocumentStorageConflictException(string key)
    : IOException($"A different document already exists for key '{key}'.");

internal sealed class DocumentStorageNotConfiguredException()
    : InvalidOperationException("DocGen:Storage:DocumentsRoot is not configured.");

internal sealed class PdfDocumentStore(string? documentsRoot) : IDocumentStore
{
    private static readonly Regex DocumentTypePattern = new(
        @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex ReservedWindowsName = new(
        @"\A(?:con|prn|aux|nul|com[1-9]|lpt[1-9])\z",
        RegexOptions.CultureInvariant);

    public async Task<string> WriteAsync(
        string documentType,
        Guid archiveId,
        ReadOnlyMemory<byte> pdf,
        CancellationToken cancellationToken = default)
    {
        var key = CreateKey(documentType, archiveId);
        if (pdf.Length < 5 || !pdf.Span[..5].SequenceEqual("%PDF-"u8))
            throw new ArgumentException("Content must be a PDF document.", nameof(pdf));

        var root = GetRoot();
        Directory.CreateDirectory(root);
        RejectLink(root);
        var typeDirectory = Path.Combine(root, documentType);
        Directory.CreateDirectory(typeDirectory);
        RejectLink(typeDirectory);
        var destination = Path.Combine(root, key);
        var temporary = Path.Combine(typeDirectory, $".{Guid.NewGuid():N}.tmp");
        var temporaryCreated = false;
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                temporaryCreated = true;
                await stream.WriteAsync(pdf, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, destination, overwrite: false);
            }
            catch (IOException) when (File.Exists(destination))
            {
                RejectLink(destination);
                var existing = await File.ReadAllBytesAsync(destination, cancellationToken);
                if (!pdf.Span.SequenceEqual(existing))
                    throw new DocumentStorageConflictException(key);
            }

            return key;
        }
        finally
        {
            if (temporaryCreated)
                File.Delete(temporary);
        }
    }

    public Task<byte[]> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var parts = key.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        if (parts.Length != 2 || !parts[1].EndsWith(".pdf", StringComparison.Ordinal)
            || !Guid.TryParseExact(parts[1][..^4], "D", out var archiveId)
            || !string.Equals(key, CreateKey(parts[0], archiveId), StringComparison.Ordinal))
            throw new ArgumentException("Invalid document storage key.", nameof(key));

        var root = GetRoot();
        var typeDirectory = Path.Combine(root, parts[0]);
        var destination = Path.Combine(root, key);
        RejectLink(root);
        RejectLink(typeDirectory);
        RejectLink(destination);
        return File.ReadAllBytesAsync(destination, cancellationToken);
    }

    public Task<byte[]> ReadAsync(string documentType, Guid archiveId, CancellationToken cancellationToken = default) =>
        ReadAsync(CreateKey(documentType, archiveId), cancellationToken);

    private string GetRoot()
    {
        if (string.IsNullOrWhiteSpace(documentsRoot))
            throw new DocumentStorageNotConfiguredException();
        if (!Path.IsPathFullyQualified(documentsRoot))
            throw new InvalidOperationException("DocGen:Storage:DocumentsRoot must resolve to an absolute path.");
        return Path.GetFullPath(documentsRoot);
    }

    private static string CreateKey(string documentType, Guid archiveId)
    {
        if (string.IsNullOrEmpty(documentType) || documentType.Length > 64
            || !DocumentTypePattern.IsMatch(documentType) || ReservedWindowsName.IsMatch(documentType))
            throw new ArgumentException(
                "Document type must be a safe lowercase segment of up to 64 characters.", nameof(documentType));
        if (archiveId == Guid.Empty)
            throw new ArgumentException("Archive ID must not be empty.", nameof(archiveId));
        return Path.Combine(documentType, $"{archiveId:D}.pdf");
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path))
            && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Document storage path must not be a symbolic link or junction: {path}");
    }
}
