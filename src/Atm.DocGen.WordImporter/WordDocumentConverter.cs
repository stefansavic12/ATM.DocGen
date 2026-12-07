using Mammoth;

namespace Atm.DocGen.WordImporter;

public sealed record WordConversionResult(string Fragment, IReadOnlyList<string> Warnings);

public static class WordDocumentConverter
{
    public static WordConversionResult Convert(string path) =>
        ConvertResult(new DocumentConverter().ConvertToHtml(path));

    public static WordConversionResult Convert(Stream stream) =>
        ConvertResult(new DocumentConverter().ConvertToHtml(stream));

    private static WordConversionResult ConvertResult(IResult<string> result) =>
        new(result.Value, result.Warnings.ToArray());

    public static string WrapHtml(string fragment) =>
        """
            <!doctype html>
            <html>
            <head>
            <meta charset="utf-8">
            <title>Word import draft</title>
            <style>
            body { font-family: sans-serif; line-height: 1.4; margin: 2rem; }
            table { border-collapse: collapse; }
            td, th { border: 1px solid #777; padding: 0.3rem; }
            img { max-width: 100%; height: auto; }
            </style>
            </head>
            <body>
            """ + "\n" + fragment + """

            </body>
            </html>
            """;
}
