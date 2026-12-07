using AngleSharp.Dom;
using AngleSharp.Html.Parser;

internal sealed record RepeatResult(string Html, bool IsValid, string? PreviewHtml = null, string? PreviewError = null);

internal static class PackingListRepeatProcessor
{
    private const string Marker = "[[repeat:palletRows]]";

    public static RepeatResult Process(string fragment, bool preparePreview = false)
    {
        var document = new HtmlParser().ParseDocument("<!doctype html><html><body>" + fragment + "</body></html>");
        var body = document.Body!;
        var nodes = TextNodes(body);
        var text = string.Concat(nodes.Select(node => node.Data));
        var first = text.IndexOf(Marker, StringComparison.Ordinal);
        if (first < 0)
            return preparePreview ? PreparePreview(fragment, body, null, null, null) : new RepeatResult(fragment, true);
        if (text.IndexOf(Marker, first + Marker.Length, StringComparison.Ordinal) >= 0)
            return Error(fragment, "Only one palletRows repeat marker is allowed.");

        var firstNode = NodeAt(nodes, first);
        var lastNode = NodeAt(nodes, first + Marker.Length - 1);
        var cell = firstNode.ParentElement?.Closest("td, th");
        if (cell is null || lastNode.ParentElement?.Closest("td, th") != cell)
            return Error(fragment, "The palletRows repeat marker must be inside one table cell.");
        var row = cell.Closest("tr");
        var table = cell.Closest("table");
        if (row is null || table is null || row.Closest("table") != table)
            return Error(fragment, "The palletRows repeat marker must be inside a table row.");
        if (row.QuerySelector("table") is not null)
            return Error(fragment, "Nested tables in a repeated row are not supported.");
        if (new[] { row }.Concat(row.QuerySelectorAll("*")).Any(element =>
            element.Attributes.Any(attribute => attribute.Value.Contains("{{", StringComparison.Ordinal))))
            return Error(fragment, "Field expressions in repeated-row HTML attributes are not supported.");
        if (!PackingListFieldValidator.Validate(row.OuterHtml, rowOnly: true))
            return Error(fragment, "The repeated row contains invalid or non-pallet fields.");

        ReplaceRange(nodes, first, Marker.Length, string.Empty);
        foreach (var rowCell in row.Children.Where(element => element.LocalName is "td" or "th"))
        {
            var cellNodes = TextNodes(rowCell);
            var cellText = string.Concat(cellNodes.Select(node => node.Data));
            var fields = new List<(int Start, int Length)>();
            for (var position = 0; position < cellText.Length;)
            {
                var start = cellText.IndexOf("{{", position, StringComparison.Ordinal);
                if (start < 0)
                    break;
                var end = cellText.IndexOf("}}", start + 2, StringComparison.Ordinal);
                if (end < 0)
                    return Error(fragment, "A field in the repeated row is not closed within its cell.");
                fields.Add((start, end + 2 - start));
                position = end + 2;
            }

            foreach (var field in fields.AsEnumerable().Reverse())
                ReplaceRange(cellNodes, field.Start, field.Length, cellText.Substring(field.Start, field.Length));
        }

        var parent = row.Parent!;
        var loopStart = document.CreateTextNode("{{ for item in model.pallet_rows }}");
        var loopEnd = document.CreateTextNode("{{ end }}");
        parent.InsertBefore(loopStart, row);
        parent.InsertBefore(loopEnd, row.NextSibling);
        var draft = body.InnerHtml;
        return preparePreview
            ? PreparePreview(draft, body, row, loopStart, loopEnd)
            : new RepeatResult(draft, true);
    }

    private static RepeatResult PreparePreview(
        string draft,
        IElement body,
        IElement? repeatedRow,
        IText? loopStart,
        IText? loopEnd)
    {
        var prefix = "DOCGEN" + Guid.NewGuid().ToString("N") + "TOKEN";
        while (body.InnerHtml.Contains(prefix, StringComparison.Ordinal))
            prefix = "DOCGEN" + Guid.NewGuid().ToString("N") + "TOKEN";
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        string Token(string expression)
        {
            var token = prefix + replacements.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "X";
            replacements.Add(token, expression);
            return token;
        }

        if (loopStart is not null && loopEnd is not null)
        {
            loopStart.Data = Token("{{ for item in model.pallet_rows }}");
            loopEnd.Data = Token("{{ end }}");
        }

        var nodes = TextNodes(body);
        var text = string.Concat(nodes.Select(node => node.Data));
        var fields = new List<(int Start, int Length, string Expression)>();
        for (var position = 0; position < text.Length;)
        {
            var start = text.IndexOf("{{", position, StringComparison.Ordinal);
            if (start < 0)
                break;
            var end = text.IndexOf("}}", start + 2, StringComparison.Ordinal);
            if (end < 0)
                return PreviewFailure(draft, "An incomplete field marker cannot be previewed.");

            var field = text[(start + 2)..end].Trim();
            if (!PackingListFieldValidator.IsKnownField(field))
                return PreviewFailure(draft, $"Unknown or complex field cannot be previewed: {{{{ {field} }}}}");

            var firstRow = NodeAt(nodes, start).ParentElement?.Closest("tr");
            var lastRow = NodeAt(nodes, end + 1).ParentElement?.Closest("tr");
            if (PackingListFieldValidator.IsRowField(field)
                && (repeatedRow is null || firstRow != repeatedRow || lastRow != repeatedRow))
                return PreviewFailure(draft, $"Pallet field '{field}' must be inside the repeated row for preview.");

            var expression = PackingListFieldValidator.IsRowField(field) ? field : "model." + field;
            fields.Add((start, end + 2 - start, "{{ " + expression + " | html.escape }}"));
            position = end + 2;
        }

        foreach (var field in fields.AsEnumerable().Reverse())
            ReplaceRange(nodes, field.Start, field.Length, Token(field.Expression));

        var source = body.InnerHtml;
        if (source.Contains("{{", StringComparison.Ordinal) || source.Contains("}}", StringComparison.Ordinal))
            return PreviewFailure(draft, "Field markers in HTML attributes, comments or malformed text cannot be previewed.");
        foreach (var replacement in replacements)
            source = source.Replace(replacement.Key, replacement.Value, StringComparison.Ordinal);
        return new RepeatResult(draft, true, source);
    }

    private static RepeatResult PreviewFailure(string draft, string message) =>
        new(draft, true, PreviewError: message);

    private static RepeatResult Error(string fragment, string message)
    {
        Console.Error.WriteLine($"Repeat row error: {message}");
        return new RepeatResult(fragment, false);
    }

    private static List<IText> TextNodes(INode root)
    {
        var result = new List<IText>();
        Collect(root, result);
        return result;
    }

    private static void Collect(INode node, List<IText> result)
    {
        if (node is IText text)
            result.Add(text);
        else
            foreach (var child in node.ChildNodes)
                Collect(child, result);
    }

    private static IText NodeAt(IReadOnlyList<IText> nodes, int offset)
    {
        foreach (var node in nodes)
        {
            if (offset < node.Data.Length)
                return node;
            offset -= node.Data.Length;
        }
        throw new InvalidOperationException("Text offset is outside the document.");
    }

    private static void ReplaceRange(IReadOnlyList<IText> nodes, int start, int length, string replacement)
    {
        var end = start + length;
        var offset = 0;
        var inserted = false;
        foreach (var node in nodes)
        {
            var nodeEnd = offset + node.Data.Length;
            var from = Math.Max(start, offset);
            var to = Math.Min(end, nodeEnd);
            if (from < to)
            {
                var localStart = from - offset;
                node.Data = node.Data[..localStart]
                    + (inserted ? string.Empty : replacement)
                    + node.Data[(to - offset)..];
                inserted = true;
            }
            offset = nodeEnd;
        }
    }
}
