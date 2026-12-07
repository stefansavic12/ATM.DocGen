using System.Text;
using Scriban;

namespace Atm.DocGen.Renderer;

internal sealed record RenderedAsset(string FileName, byte[] Content);

internal sealed record RenderedHtml(string Html, IReadOnlyList<RenderedAsset> Assets);

internal sealed class UnsupportedTemplateException(string message) : Exception(message);

internal sealed class DocumentHtmlRenderer(
    string templatesRoot,
    string assetsRoot,
    string assetUrlPrefix = "assets/")
{
    public async Task<RenderedHtml> RenderAsync<TModel>(
        string templateId,
        string templateVersion,
        string locale,
        TModel model,
        CancellationToken cancellationToken)
    {
        var supportedTemplate =
            (templateId == "packing-list" || templateId == "customer-order-realization")
            && templateVersion == "v1"
            && locale == "sr-Latn-RS";
        if (!supportedTemplate)
        {
            throw new UnsupportedTemplateException(
                $"Template '{templateId}/{templateVersion}' is not available for locale '{locale}'.");
        }

        var templatePath = Path.Combine(templatesRoot, templateId, $"{templateVersion}.html");
        if (!File.Exists(templatePath))
        {
            throw new FileNotFoundException($"Template was not found at '{templatePath}'.", templatePath);
        }

        var source = await File.ReadAllTextAsync(templatePath, Encoding.UTF8, cancellationToken);
        var renderedHtml = RenderSource(source, templatePath, model, assetUrlPrefix);
        var assets = new List<RenderedAsset>();
        if (Directory.Exists(assetsRoot))
        {
            foreach (var assetPath in Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(assetsRoot, assetPath)
                    .Replace(Path.DirectorySeparatorChar, '/');
                assets.Add(new RenderedAsset(
                    $"assets/{relativePath}",
                    await File.ReadAllBytesAsync(assetPath, cancellationToken)));
            }
        }

        if (assets.Count == 0)
        {
            throw new FileNotFoundException($"No local template resources were found under '{assetsRoot}'.");
        }

        return new RenderedHtml(renderedHtml, assets);
    }

    internal static string RenderSource<TModel>(
        string source,
        string sourceName,
        TModel model,
        string assetUrlPrefix = "assets/")
    {
        var template = Template.Parse(source, sourceName);
        if (template.HasErrors)
        {
            throw new InvalidOperationException(
                $"Template parsing failed:{Environment.NewLine}{string.Join(Environment.NewLine, template.Messages)}");
        }

        return template.Render(new { Model = model, AssetUrlPrefix = assetUrlPrefix });
    }
}
