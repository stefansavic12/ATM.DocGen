using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Atm.DocGen.Renderer;
using Atm.DocGen.Renderer.Endpoints;
using Atm.DocGen.Renderer.Storage;

if (args.Contains("--api", StringComparer.Ordinal))
{
    await RunApiAsync(args.Where(argument => argument != "--api").ToArray());
}
else
{
    await RunCliAsync(args);
}

static async Task RunCliAsync(string[] arguments)
{
    var templatesRoot = GetOption(arguments, "--templates-root")
        ?? Environment.GetEnvironmentVariable("TemplatesRoot")
        ?? Path.Combine(AppContext.BaseDirectory, "Templates");
    var outputPath = GetOption(arguments, "--output") ?? Path.Combine("output", "packing-list-v1.html");
    var assetsRoot = Path.Combine(AppContext.BaseDirectory, "assets");
    var renderer = new DocumentHtmlRenderer(ResolvePath(templatesRoot), assetsRoot);
    var model = DemoPackingList.Create();
    var rendered = await renderer.RenderAsync(
        "packing-list",
        "v1",
        "sr-Latn-RS",
        model,
        CancellationToken.None);

    VerifyRenderedHtml(rendered.Html, model);
    var fullOutputPath = ResolvePath(outputPath);
    var outputDirectory = Path.GetDirectoryName(fullOutputPath)
        ?? throw new InvalidOperationException($"Output path '{fullOutputPath}' has no parent directory.");

    Directory.CreateDirectory(outputDirectory);
    await File.WriteAllTextAsync(
        fullOutputPath,
        rendered.Html,
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    WriteAssets(rendered.Assets, outputDirectory);

    Console.WriteLine($"Rendered and verified: {fullOutputPath}");
    Console.WriteLine($"Rows: {model.PalletRows.Count}; final row: {model.PalletRows[^1].ItemCode}");
    Console.WriteLine($"Net/gross: {model.Weights.NetWeightText} / {model.Weights.GrossWeightText} kg");
}

static async Task RunApiAsync(string[] arguments)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = arguments,
        ContentRootPath = AppContext.BaseDirectory
    });

    builder.Services.AddOpenApi();
    builder.Services.AddProblemDetails();

    var serviceKey = builder.Configuration["DocGen:ServiceKey"];
    if (string.IsNullOrWhiteSpace(serviceKey))
        throw new InvalidOperationException("DocGen:ServiceKey must be configured for the HTTP API.");
    var serviceKeyHash = SHA256.HashData(Encoding.UTF8.GetBytes(serviceKey));
    var maxWordFileSize = builder.Configuration.GetValue<long?>("DocGen:WordImport:MaxFileSizeBytes") ?? 50L * 1024 * 1024;
    if (maxWordFileSize <= 0 || maxWordFileSize > long.MaxValue - 64 * 1024)
        throw new InvalidOperationException("DocGen:WordImport:MaxFileSizeBytes must be a positive size.");

    var templatesRoot = ResolvePath(
        builder.Configuration["TemplatesRoot"] ?? Path.Combine(AppContext.BaseDirectory, "Templates"));
    var assetsRoot = Path.Combine(AppContext.BaseDirectory, "assets");
    var gotenbergBaseUrl = builder.Configuration["GotenbergBaseUrl"] ?? "http://127.0.0.1:3000/";
    if (!Uri.TryCreate(gotenbergBaseUrl, UriKind.Absolute, out var gotenbergUri)
        || gotenbergUri.Scheme is not ("http" or "https"))
    {
        throw new InvalidOperationException("GotenbergBaseUrl must be an absolute HTTP or HTTPS URL.");
    }

    var timeoutSeconds = builder.Configuration.GetValue("GotenbergTimeoutSeconds", 90);
    if (timeoutSeconds <= 0)
    {
        throw new InvalidOperationException("GotenbergTimeoutSeconds must be greater than zero.");
    }

    builder.Services.AddSingleton(new DocumentHtmlRenderer(templatesRoot, assetsRoot, assetUrlPrefix: ""));
    builder.Services.AddSingleton<IDocumentStore>(_ =>
    {
        var root = builder.Configuration["DocGen:Storage:DocumentsRoot"];
        return new PdfDocumentStore(string.IsNullOrWhiteSpace(root) ? null : ResolvePath(root));
    });
    builder.Services.AddHttpClient<GotenbergPdfRenderer>(client =>
    {
        client.BaseAddress = gotenbergUri;
        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
    });

    var app = builder.Build();
    app.UseExceptionHandler();
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/documents/render")
            || path.StartsWithSegments("/api/documents/archive")
            || path.StartsWithSegments("/api/documents/word-import"))
        {
            var keys = context.Request.Headers["X-DocGen-Service-Key"];
            if (keys.Count != 1
                || !CryptographicOperations.FixedTimeEquals(
                    serviceKeyHash,
                    SHA256.HashData(Encoding.UTF8.GetBytes(keys[0] ?? string.Empty))))
            {
                context.Response.Headers.WWWAuthenticate = "ApiKey";
                await TypedResults.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "A valid service key is required.").ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    });
    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    app.MapDocumentEndpoints();
    app.MapDocumentArchiveEndpoints();
    app.MapWordImportEndpoints(maxWordFileSize);
    await app.RunAsync();
}

static string ResolvePath(string path) =>
    Path.GetFullPath(
        Path.IsPathRooted(path)
            ? path
            : Path.Combine(FindWorkspaceRoot() ?? AppContext.BaseDirectory, path));

static string? FindWorkspaceRoot()
{
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
         directory is not null;
         directory = directory.Parent)
    {
        if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
            || File.Exists(Path.Combine(directory.FullName, ".git")))
        {
            return directory.FullName;
        }
    }

    return null;
}

static void WriteAssets(IEnumerable<RenderedAsset> assets, string outputDirectory)
{
    foreach (var asset in assets)
    {
        var destination = Path.Combine(
            outputDirectory,
            asset.FileName.Replace('/', Path.DirectorySeparatorChar));
        var assetDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException($"Asset path '{destination}' has no parent directory.");

        Directory.CreateDirectory(assetDirectory);
        File.WriteAllBytes(destination, asset.Content);
    }
}

static string? GetOption(string[] arguments, string optionName)
{
    for (var index = 0; index < arguments.Length; index++)
    {
        if (arguments[index] == optionName)
        {
            if (index + 1 >= arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Option '{optionName}' requires a value.");
            }

            return arguments[index + 1];
        }
    }

    return null;
}

static void VerifyRenderedHtml(string html, PackingListPrintModel model)
{
    if (model.PalletRows.Sum(row => row.NetWeightKg) != model.Weights.NetWeightKg
        || model.PalletRows.Sum(row => row.GrossWeightKg) != model.Weights.GrossWeightKg)
    {
        throw new InvalidOperationException("The weight totals in the print model do not match its pallet rows.");
    }

    var tbody = Regex.Match(html, @"<tbody>(.*?)</tbody>", RegexOptions.Singleline);
    if (!tbody.Success)
    {
        throw new InvalidOperationException("Rendered HTML does not contain a table body.");
    }

    var rowCount = Regex.Matches(tbody.Groups[1].Value, @"<tr(?:\s+class=""last-row"")?>").Count;
    if (rowCount != 24)
    {
        throw new InvalidOperationException($"Expected 24 rendered data rows; found {rowCount}.");
    }

    var finalRow = model.PalletRows[^1];
    if (!html.Contains(finalRow.ItemCode, StringComparison.Ordinal)
        || !html.Contains(finalRow.ItemDescription, StringComparison.Ordinal))
    {
        throw new InvalidOperationException("The recognizable final row is missing from the rendered HTML.");
    }

    if (!html.Contains("č, ć, š, ž, đ", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Serbian Latin characters were not preserved in the rendered HTML.");
    }

    if (!html.Contains("A&amp;B", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("The ampersand in the item name was not HTML-encoded.");
    }

    if (model.PalletRows[0].ItemDescription.Length < 80)
    {
        throw new InvalidOperationException("The test model no longer contains a long item name.");
    }

    if (!html.Contains($"{model.Weights.NetWeightText} kg", StringComparison.Ordinal)
        || !html.Contains($"{model.Weights.GrossWeightText} kg", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Rendered net/gross totals do not match the print model.");
    }
}
