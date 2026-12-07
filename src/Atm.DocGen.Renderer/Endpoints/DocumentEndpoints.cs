using System.Text.Json;
using System.Text.Json.Serialization;
using Atm.DocGen.Renderer;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Atm.DocGen.Renderer.Endpoints;

/// <summary>Request to render a versioned document template to PDF.</summary>
public sealed record RenderDocumentRequest
{
    /// <summary>Supported template identifier.</summary>
    [JsonPropertyName("templateId")]
    public string? TemplateId { get; init; }

    /// <summary>Template version, currently <c>v1</c>.</summary>
    [JsonPropertyName("templateVersion")]
    public string? TemplateVersion { get; init; }

    /// <summary>Requested locale, currently <c>sr-Latn-RS</c>.</summary>
    [JsonPropertyName("locale")]
    public string? Locale { get; init; }

    /// <summary>Template-specific data consumed by the selected template.</summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }
}

internal static class DocumentEndpoints
{
    private static readonly JsonSerializerOptions DataJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                "/api/documents/render",
                async Task<Results<FileContentHttpResult, ProblemHttpResult>> (
                    RenderDocumentRequest? request,
                    HttpContext context,
                    DocumentHtmlRenderer htmlRenderer,
                    GotenbergPdfRenderer pdfRenderer,
                    CancellationToken cancellationToken) =>
                {
                    var validationErrors = ValidateEnvelope(request);
                    if (validationErrors.Count > 0)
                    {
                        return Problem(
                            StatusCodes.Status400BadRequest,
                            "Invalid render request",
                            "Required template and document data fields are missing or invalid.",
                            context,
                            validationErrors);
                    }

                    var renderRequest = request!;
                    var supportedTemplate = renderRequest.TemplateId is "packing-list" or "customer-order-realization";
                    if (!supportedTemplate
                        || renderRequest.TemplateVersion != "v1"
                        || renderRequest.Locale != "sr-Latn-RS")
                    {
                        return Problem(
                            StatusCodes.Status404NotFound,
                            "Template not found",
                            "The requested template, version, or locale is not supported.",
                            context);
                    }

                    RenderedHtml rendered;
                    try
                    {
                        var data = renderRequest.Data!.Value;
                        if (renderRequest.TemplateId == "packing-list")
                        {
                            var model = data.Deserialize<PackingListPrintModel>(DataJsonOptions);
                            var modelErrors = ValidatePackingList(model);
                            if (modelErrors.Count > 0)
                            {
                                return Problem(
                                    StatusCodes.Status400BadRequest,
                                    "Invalid render request",
                                    "Required template and packing-list data fields are missing or invalid.",
                                    context,
                                    modelErrors);
                            }

                            rendered = await htmlRenderer.RenderAsync(
                                renderRequest.TemplateId,
                                renderRequest.TemplateVersion!,
                                renderRequest.Locale!,
                                model!,
                                cancellationToken);
                        }
                        else
                        {
                            var model = data.Deserialize<CustomerOrderRealizationPrintModel>(DataJsonOptions);
                            var modelErrors = ValidateCustomerOrderRealization(model);
                            if (modelErrors.Count > 0)
                            {
                                return Problem(
                                    StatusCodes.Status400BadRequest,
                                    "Invalid render request",
                                    "Required customer-order-realization data fields are missing or invalid.",
                                    context,
                                    modelErrors);
                            }

                            rendered = await htmlRenderer.RenderAsync(
                                renderRequest.TemplateId!,
                                renderRequest.TemplateVersion!,
                                renderRequest.Locale!,
                                model!,
                                cancellationToken);
                        }

                        var pdf = await pdfRenderer.ConvertAsync(rendered, cancellationToken);
                        var fileName = renderRequest.TemplateId == "customer-order-realization"
                            ? "customer-order-realization.pdf"
                            : "document.pdf";
                        return TypedResults.File(pdf, "application/pdf", fileName);
                    }
                    catch (JsonException)
                    {
                        return Problem(
                            StatusCodes.Status400BadRequest,
                            "Invalid render request",
                            "The document data does not match the selected template.",
                            context,
                            new Dictionary<string, string[]>
                            {
                                ["data"] = ["The document data does not match the selected template."]
                            });
                    }
                    catch (UnsupportedTemplateException)
                    {
                        return Problem(
                            StatusCodes.Status404NotFound,
                            "Template not found",
                            "The requested template is not available.",
                            context);
                    }
                    catch (HttpRequestException)
                    {
                        return Problem(
                            StatusCodes.Status503ServiceUnavailable,
                            "PDF renderer unavailable",
                            "The configured PDF renderer could not be reached.",
                            context);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return Problem(
                            StatusCodes.Status504GatewayTimeout,
                            "PDF renderer timed out",
                            "The configured PDF renderer did not complete before the timeout.",
                            context);
                    }
                    catch (GotenbergConversionException exception)
                    {
                        return Problem(
                            StatusCodes.Status502BadGateway,
                            "PDF conversion failed",
                            exception.Message,
                            context);
                    }
                })
            .WithName("RenderDocument")
            .WithSummary("Render a supported document template as PDF")
            .WithDescription(
                "Renders packing-list/v1 or customer-order-realization/v1 for sr-Latn-RS and returns the Gotenberg-generated PDF.")
            .Accepts<RenderDocumentRequest>("application/json")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return endpoints;
    }

    private static ProblemHttpResult Problem(
        int status,
        string title,
        string detail,
        HttpContext context,
        object? errors = null)
    {
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };

        if (errors is not null)
        {
            problem.Extensions["errors"] = errors;
        }

        return TypedResults.Problem(problem);
    }

    private static Dictionary<string, string[]> ValidateEnvelope(RenderDocumentRequest? request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request is null)
        {
            errors["request"] = ["A JSON request body is required."];
            return errors;
        }

        AddRequired(errors, "templateId", request.TemplateId);
        AddRequired(errors, "templateVersion", request.TemplateVersion);
        AddRequired(errors, "locale", request.Locale);
        if (request.Data is null || request.Data.Value.ValueKind == JsonValueKind.Null)
        {
            errors["data"] = ["Document data is required."];
        }

        return errors;
    }

    private static Dictionary<string, string[]> ValidatePackingList(PackingListPrintModel? data)
    {
        var errors = new Dictionary<string, string[]>();
        if (data is null)
        {
            errors["data"] = ["Document data is required."];
            return errors;
        }

        if (data.Header is null)
        {
            errors["data.header"] = ["Document header is required."];
        }
        else
        {
            AddRequired(errors, "data.header.documentNumber", data.Header.DocumentNumber);
            AddRequired(errors, "data.header.workOrder", data.Header.WorkOrder);
            AddRequired(errors, "data.header.sender", data.Header.Sender);
            AddRequired(errors, "data.header.recipient", data.Header.Recipient);
            AddRequired(errors, "data.header.deliveryLocation", data.Header.DeliveryLocation);
            if (data.Header.DocumentDate == default)
            {
                errors["data.header.documentDate"] = ["A valid document date is required."];
            }
        }

        if (data.PalletRows is null || data.PalletRows.Count == 0)
        {
            errors["data.palletRows"] = ["At least one pallet row is required."];
        }
        else
        {
            for (var index = 0; index < data.PalletRows.Count; index++)
            {
                var row = data.PalletRows[index];
                var prefix = $"data.palletRows[{index}]";
                if (row is null)
                {
                    errors[prefix] = ["A pallet row is required."];
                    continue;
                }

                AddRequired(errors, $"{prefix}.palletCode", row.PalletCode);
                AddRequired(errors, $"{prefix}.lineNumber", row.LineNumber);
                AddRequired(errors, $"{prefix}.itemCode", row.ItemCode);
                AddRequired(errors, $"{prefix}.itemDescription", row.ItemDescription);
                AddRequired(errors, $"{prefix}.unit", row.Unit);
                AddRequired(errors, $"{prefix}.lot", row.Lot);
                if (row.Quantity <= 0)
                {
                    errors[$"{prefix}.quantity"] = ["Quantity must be greater than zero."];
                }

                if (row.NetWeightKg <= 0 || row.GrossWeightKg <= 0)
                {
                    errors[$"{prefix}.weights"] = ["Net and gross weights must be greater than zero."];
                }
            }
        }

        if (data.Packaging is null)
        {
            errors["data.packaging"] = ["Packaging details are required."];
        }
        else
        {
            AddRequired(errors, "data.packaging.description", data.Packaging.Description);
            if (data.Packaging.PalletCount <= 0 || data.Packaging.ItemCount <= 0)
            {
                errors["data.packaging.counts"] = ["Pallet and item counts must be greater than zero."];
            }
        }

        if (data.Weights is null)
        {
            errors["data.weights"] = ["Completed net and gross weights are required."];
        }
        else if (data.Weights.NetWeightKg <= 0 || data.Weights.GrossWeightKg <= 0)
        {
            errors["data.weights"] = ["Net and gross weights must be greater than zero."];
        }

        return errors;
    }

    private static Dictionary<string, string[]> ValidateCustomerOrderRealization(
        CustomerOrderRealizationPrintModel? data)
    {
        var errors = new Dictionary<string, string[]>();
        if (data is null)
        {
            errors["data"] = ["Document data is required."];
            return errors;
        }

        AddRequired(errors, "data.reportTitle", data.ReportTitle);
        if (data.Filters is null)
        {
            errors["data.filters"] = ["Applied filters are required."];
        }

        if (data.Rows is null)
        {
            errors["data.rows"] = ["Rows are required; an empty list is allowed."];
        }
        else
        {
            for (var index = 0; index < data.Rows.Count; index++)
            {
                var row = data.Rows[index];
                var prefix = $"data.rows[{index}]";
                if (row is null)
                {
                    errors[prefix] = ["A customer-order realization row is required."];
                    continue;
                }

                AddRequired(errors, $"{prefix}.orderNumber", row.OrderNumber);
                AddRequired(errors, $"{prefix}.customer", row.Customer);
                AddRequired(errors, $"{prefix}.itemCode", row.ItemCode);
                AddRequired(errors, $"{prefix}.itemName", row.ItemName);
                AddRequired(errors, $"{prefix}.unitOfMeasure", row.UnitOfMeasure);
                if (row.RequestedDeliveryDate == default)
                {
                    errors[$"{prefix}.requestedDeliveryDate"] = ["A valid requested delivery date is required."];
                }
            }
        }

        if (data.Totals is null)
        {
            errors["data.totals"] = ["Unit totals are required; an empty list is allowed."];
        }
        else
        {
            if (data.Rows is { Count: > 0 } && data.Totals.Count == 0)
            {
                errors["data.totals"] = ["Totals are required when report rows are present."];
            }

            for (var index = 0; index < data.Totals.Count; index++)
            {
                var total = data.Totals[index];
                if (total is null)
                {
                    errors[$"data.totals[{index}]"] = ["A unit total is required."];
                    continue;
                }

                AddRequired(errors, $"data.totals[{index}].unitOfMeasure", total.UnitOfMeasure);
            }
        }

        return errors;
    }

    private static void AddRequired(IDictionary<string, string[]> errors, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors[name] = ["A non-empty value is required."];
        }
    }
}
