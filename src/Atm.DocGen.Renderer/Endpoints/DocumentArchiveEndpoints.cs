using System.Net.Http.Headers;
using Atm.DocGen.Renderer.Storage;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Atm.DocGen.Renderer.Endpoints;

/// <summary>Relative storage key for an archived PDF document.</summary>
public sealed record ArchiveDocumentResponse(string Key);

internal static class DocumentArchiveEndpoints
{
    public static IEndpointRouteBuilder MapDocumentArchiveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var archive = endpoints.MapGroup("/api/documents/archive");

        archive.MapPost("/{documentType}/{archiveId}", async Task<Results<Ok<ArchiveDocumentResponse>, ProblemHttpResult>> (
                string documentType,
                string archiveId,
                HttpContext context,
                IDocumentStore store,
                CancellationToken cancellationToken) =>
            {
                if (!Guid.TryParse(archiveId, out var id))
                    return Problem(StatusCodes.Status400BadRequest, "Invalid archive identifier",
                        "A valid, non-empty archive ID is required.", context);
                if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
                    || !string.Equals(contentType.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                    return Problem(StatusCodes.Status415UnsupportedMediaType, "Unsupported media type",
                        "The request body must have Content-Type application/pdf.", context);

                try
                {
                    using var body = new MemoryStream();
                    await context.Request.Body.CopyToAsync(body, cancellationToken);
                    var key = await store.WriteAsync(documentType, id, body.ToArray(), cancellationToken);
                    return TypedResults.Ok(new ArchiveDocumentResponse(key));
                }
                catch (DocumentStorageConflictException)
                {
                    return Problem(StatusCodes.Status409Conflict, "Document archive conflict",
                        "A different PDF is already stored for this document type and archive ID.", context);
                }
                catch (DocumentStorageNotConfiguredException)
                {
                    return NotConfigured(context);
                }
                catch (ArgumentException)
                {
                    return Problem(StatusCodes.Status400BadRequest, "Invalid archive request",
                        "The document type, archive ID, or PDF content is invalid.", context);
                }
            })
            .WithName("ArchiveDocument")
            .WithSummary("Store an already generated PDF document")
            .WithDescription("Stores a PDF idempotently and returns its relative storage key.")
            .Accepts<byte[]>("application/pdf")
            .Produces<ArchiveDocumentResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        archive.MapGet("/{documentType}/{archiveId}", async Task<Results<FileContentHttpResult, ProblemHttpResult>> (
                string documentType,
                string archiveId,
                HttpContext context,
                IDocumentStore store,
                CancellationToken cancellationToken) =>
            {
                if (!Guid.TryParse(archiveId, out var id))
                    return Problem(StatusCodes.Status400BadRequest, "Invalid archive identifier",
                        "A valid, non-empty archive ID is required.", context);

                try
                {
                    var pdf = await store.ReadAsync(documentType, id, cancellationToken);
                    return TypedResults.File(pdf, "application/pdf");
                }
                catch (FileNotFoundException)
                {
                    return Problem(StatusCodes.Status404NotFound, "Archived document not found",
                        "No PDF exists for this document type and archive ID.", context);
                }
                catch (DirectoryNotFoundException)
                {
                    return Problem(StatusCodes.Status404NotFound, "Archived document not found",
                        "No PDF exists for this document type and archive ID.", context);
                }
                catch (DocumentStorageNotConfiguredException)
                {
                    return NotConfigured(context);
                }
                catch (ArgumentException)
                {
                    return Problem(StatusCodes.Status400BadRequest, "Invalid archive request",
                        "The document type or archive ID is invalid.", context);
                }
            })
            .WithName("GetArchivedDocument")
            .WithSummary("Read an archived PDF document")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static ProblemHttpResult NotConfigured(HttpContext context) =>
        Problem(StatusCodes.Status503ServiceUnavailable, "Document archive unavailable",
            "DocGen:Storage:DocumentsRoot is not configured.", context);

    private static ProblemHttpResult Problem(int status, string title, string detail, HttpContext context) =>
        TypedResults.Problem(statusCode: status, title: title, detail: detail, instance: context.Request.Path);
}
