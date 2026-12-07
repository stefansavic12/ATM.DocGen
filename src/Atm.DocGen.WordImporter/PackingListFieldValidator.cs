using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Atm.DocGen.Renderer;

internal static class PackingListFieldValidator
{
    private static readonly Regex Tags = new(
        @"<(?:""[^""]*""|'[^']*'|[^'"">])*>",
        RegexOptions.CultureInvariant);
    private static readonly Regex BlockTag = new(
        @"^</?(?:p|h[1-6]|div|table|tr|td|th|ul|ol|li|br|blockquote)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SimpleField = new(
        @"^[a-zA-Z_][a-zA-Z0-9_]*(?:\.[a-zA-Z_][a-zA-Z0-9_]*)?$",
        RegexOptions.CultureInvariant);
    private static readonly Regex CapitalLetter = new(
        @"(?<!^)(?=[A-Z])",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Fields = CreateFields();
    private static readonly HashSet<string> RowFields = CreateRowFields();

    public static bool IsKnownField(string field) => Fields.Contains(field);
    public static bool IsRowField(string field) => RowFields.Contains(field);

    public static bool Validate(string htmlFragment, bool rowOnly = false)
    {
        var text = WebUtility.HtmlDecode(Tags.Replace(
            htmlFragment,
            match => BlockTag.IsMatch(match.Value) ? "\n" : string.Empty));
        var valid = true;
        var offset = 0;
        while (offset < text.Length)
        {
            var start = text.IndexOf("{{", offset, StringComparison.Ordinal);
            if (start < 0)
                break;

            var end = text.IndexOf("}}", start + 2, StringComparison.Ordinal);
            if (end < 0)
            {
                Console.Error.WriteLine($"Incomplete field marker: {text[start..]}");
                return false;
            }

            var marker = text[start..(end + 2)];
            var expression = text[(start + 2)..end].Trim();
            if (!SimpleField.IsMatch(expression))
            {
                Console.Error.WriteLine($"Complex or invalid field marker: {marker}");
                valid = false;
            }
            else if (!(rowOnly ? RowFields : Fields).Contains(expression))
            {
                Console.Error.WriteLine($"Unknown field marker: {marker}");
                valid = false;
            }
            else
            {
                Console.WriteLine($"Valid field marker: {marker}");
            }
            offset = end + 2;
        }

        return valid;
    }

    private static HashSet<string> CreateFields()
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        AddFields<DocumentHeader>(fields, ToScribanName(nameof(PackingListPrintModel.Header)));
        AddFields<PackagingDetails>(fields, ToScribanName(nameof(PackingListPrintModel.Packaging)));
        AddFields<WeightTotals>(fields, ToScribanName(nameof(PackingListPrintModel.Weights)));
        fields.UnionWith(CreateRowFields());
        return fields;
    }

    private static HashSet<string> CreateRowFields()
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        AddFields<PalletRow>(fields, "item");
        return fields;
    }

    private static void AddFields<T>(HashSet<string> fields, string prefix)
    {
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            fields.Add($"{prefix}.{ToScribanName(property.Name)}");
    }

    private static string ToScribanName(string name) =>
        CapitalLetter.Replace(name, "_").ToLowerInvariant();
}
