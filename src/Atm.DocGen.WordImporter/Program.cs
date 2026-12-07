using System.Text;
using System.Text.Json;
using Atm.DocGen.Renderer;
using Atm.DocGen.WordImporter;

if ((args.Length != 2 && args.Length != 4 && args.Length != 8)
    || args.Any(string.IsNullOrWhiteSpace)
    || (args.Length >= 4 && (args[2] != "--validate" || args[3] != "packing-list/v1"))
    || (args.Length == 8 && (args[4] != "--preview-data" || args[6] != "--preview-output")))
{
    Console.Error.WriteLine(
        "Usage: Atm.DocGen.WordImporter <input.docx> <output.html> [--validate packing-list/v1 [--preview-data <data.json> --preview-output <preview.html>]]");
    return 1;
}

try
{
    var inputPath = Path.GetFullPath(args[0]);
    var outputPath = Path.GetFullPath(args[1]);
    if (!string.Equals(Path.GetExtension(inputPath), ".docx", StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Input must be a .docx file.");
    if (!File.Exists(inputPath))
        throw new FileNotFoundException("Input .docx file was not found.", inputPath);
    var workspace = FindWorkspaceRoot();
    ValidateOutputPath(outputPath, workspace);

    string fragment;
    try
    {
        var result = WordDocumentConverter.Convert(inputPath);
        foreach (var warning in result.Warnings)
            Console.Error.WriteLine($"Conversion warning: {warning}");
        fragment = result.Fragment;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"DOCX conversion failed: {exception.Message}");
        return 1;
    }

    var valid = true;
    RepeatResult? repeatResult = null;
    if (args.Length >= 4)
    {
        var fieldsValid = PackingListFieldValidator.Validate(fragment);
        repeatResult = PackingListRepeatProcessor.Process(fragment, preparePreview: args.Length == 8 && fieldsValid);
        valid = fieldsValid && repeatResult.IsValid;
        if (valid)
            fragment = repeatResult.Html;
    }

    var html = WordDocumentConverter.WrapHtml(fragment);
    WriteNewHtml(outputPath, html);
    Console.WriteLine($"HTML draft written: {outputPath}");
    if (!valid)
        return 1;
    if (args.Length != 8)
        return 0;
    if (repeatResult!.PreviewError is not null)
    {
        Console.Error.WriteLine($"HTML preview failed: {repeatResult.PreviewError}");
        return 1;
    }

    var previewPath = Path.GetFullPath(args[7]);
    ValidateOutputPath(previewPath, workspace);
    if (string.Equals(outputPath, previewPath, OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        throw new ArgumentException("Preview output must be different from the draft output.");

    PackingListPrintModel? model;
    try
    {
        model = JsonSerializer.Deserialize<PackingListPrintModel>(
            File.ReadAllText(Path.GetFullPath(args[5])),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                RespectRequiredConstructorParameters = true,
                RespectNullableAnnotations = true
            });
    }
    catch (JsonException exception)
    {
        Console.Error.WriteLine($"Invalid packing-list preview JSON: {exception.Message}");
        return 1;
    }

    if (model is null || model.PalletRows.Any(row => row is null))
    {
        Console.Error.WriteLine("Invalid packing-list preview JSON: document and pallet rows must not be null.");
        return 1;
    }

    string preview;
    try
    {
        preview = DocumentHtmlRenderer.RenderSource(WordDocumentConverter.WrapHtml(repeatResult.PreviewHtml!), outputPath, model);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"HTML preview rendering failed: {exception.Message}");
        return 1;
    }
    WriteNewHtml(previewPath, preview);
    Console.WriteLine($"HTML preview written: {previewPath}");
    return 0;
}
catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
{
    Console.Error.WriteLine($"Word import failed: {exception.Message}");
    return 1;
}

static void WriteNewHtml(string outputPath, string html)
{
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    using var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    using var writer = new StreamWriter(stream, new UTF8Encoding(false));
    writer.Write(html);
}

static void ValidateOutputPath(string outputPath, string workspace)
{
    if (!string.Equals(Path.GetExtension(outputPath), ".html", StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Output must be an .html file.");
    var draftsRoot = Path.Combine(workspace, "output");
    var relativeOutput = Path.GetRelativePath(draftsRoot, outputPath);
    if (Path.IsPathRooted(relativeOutput)
        || relativeOutput == ".."
        || relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        throw new ArgumentException($"Output must be inside the draft directory: {draftsRoot}");

    for (var path = outputPath; path is not null && path.Length >= workspace.Length; path = Path.GetDirectoryName(path))
    {
        if ((File.Exists(path) || Directory.Exists(path))
            && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException($"Output path cannot contain a symbolic link or junction: {path}");
    }
}

static string FindWorkspaceRoot()
{
    for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
            || File.Exists(Path.Combine(directory.FullName, ".git")))
            return directory.FullName;
    }

    throw new IOException("Cannot locate the DocGen repository root and its output directory.");
}
