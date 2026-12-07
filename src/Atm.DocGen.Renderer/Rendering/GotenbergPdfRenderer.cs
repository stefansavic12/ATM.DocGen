using System.Net.Http.Headers;
using System.Text;

namespace Atm.DocGen.Renderer;

internal sealed class GotenbergConversionException(string message) : Exception(message);

internal sealed class GotenbergPdfRenderer(HttpClient httpClient)
{
    public async Task<byte[]> ConvertAsync(RenderedHtml rendered, CancellationToken cancellationToken)
    {
        using var multipart = new MultipartFormDataContent();
        var htmlContent = new ByteArrayContent(Encoding.UTF8.GetBytes(rendered.Html));
        htmlContent.Headers.ContentType = new MediaTypeHeaderValue("text/html")
        {
            CharSet = "utf-8"
        };
        multipart.Add(htmlContent, "files", "index.html");

        foreach (var asset in rendered.Assets)
        {
            multipart.Add(new ByteArrayContent(asset.Content), "files", asset.FileName);
        }

        using var response = await httpClient.PostAsync(
            "forms/chromium/convert/html",
            multipart,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new GotenbergConversionException(
                $"Gotenberg returned HTTP {(int)response.StatusCode} during PDF conversion.");
        }

        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new GotenbergConversionException("Gotenberg did not return an application/pdf response.");
        }

        var pdf = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (pdf.Length < 5 || !pdf.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
        {
            throw new GotenbergConversionException("Gotenberg returned an invalid or empty PDF response.");
        }

        return pdf;
    }
}
