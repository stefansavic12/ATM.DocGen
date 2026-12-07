using System.IO.Compression;
using System.Xml;
using Atm.DocGen.WordImporter;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Atm.DocGen.Renderer.Endpoints;

/// <summary>A converted, untrusted HTML draft and Mammoth conversion warnings.</summary>
public sealed record WordImportResponse(string Html, IReadOnlyList<string> Warnings);

internal static class WordImportEndpoints
{
    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public static IEndpointRouteBuilder MapWordImportEndpoints(this IEndpointRouteBuilder endpoints, long maxFileSize)
    {
        var maxRequestSize = checked(maxFileSize + 64 * 1024);
        endpoints.MapPost("/api/documents/word-import", async (HttpContext context, CancellationToken cancellationToken) =>
        {
            if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType)
                || !string.Equals(mediaType.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
                return Problem(415, "Expected multipart/form-data.", context);

            IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(cancellationToken);
            }
            catch (InvalidDataException)
            {
                return Problem(400, "Invalid multipart upload.", context);
            }

            if (form.Count != 0 || form.Files.Count != 1 || form.Files[0].Name != "file")
                return Problem(400, "Exactly one file field named 'file' is required.", context);

            var file = form.Files[0];
            if (file.Length == 0 || file.Length > maxFileSize)
                return Problem(400, "The file is empty or exceeds the configured maximum size.", context);
            if (!string.Equals(Path.GetExtension(file.FileName), ".docx", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(file.ContentType, DocxContentType, StringComparison.OrdinalIgnoreCase))
                return Problem(400, "A .docx file with the DOCX content type is required.", context);

            await using var stream = file.OpenReadStream();
            if (stream.ReadByte() != 0x50 || stream.ReadByte() != 0x4b)
                return Problem(400, "The file is not a valid DOCX package.", context);
            stream.Position = 0;
            try
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
                {
                    if (archive.GetEntry("[Content_Types].xml") is null
                        || archive.GetEntry("word/document.xml") is null)
                        return Problem(400, "The file is not a valid DOCX package.", context);
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentOutOfRangeException)
            {
                return Problem(400, "The file is not a valid DOCX package.", context);
            }

            stream.Position = 0;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = WordDocumentConverter.Convert(stream);
                return Results.Ok(new WordImportResponse(WordDocumentConverter.WrapHtml(result.Fragment), result.Warnings));
            }
            catch (Exception exception) when (exception is InvalidDataException or XmlException)
            {
                return Problem(400, "The file is not a valid DOCX document.", context);
            }
        })
            .WithName("ImportWordDocument")
            .WithSummary("Convert a DOCX file to an untrusted HTML draft")
            .WithDescription("Accepts one multipart file field named 'file'. Does not publish or archive the result.")
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<WordImportResponse>()
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(413)
            .ProducesProblem(415)
            .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = maxRequestSize })
            .WithMetadata(new RequestSizeLimitAttribute(maxRequestSize))
            .DisableAntiforgery();

        return endpoints;
    }

    private static IResult Problem(int status, string detail, HttpContext context) =>
        Results.Problem(statusCode: status, title: "Word import failed", detail: detail, instance: context.Request.Path);
}
