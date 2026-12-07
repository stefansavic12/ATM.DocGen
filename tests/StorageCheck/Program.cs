using System.Globalization;
using System.Text;
using Atm.DocGen.Renderer.Storage;

var root = Path.Combine(Environment.CurrentDirectory, "output", $"storage-check-{Guid.NewGuid():N}");
var store = new PdfDocumentStore(root);
var id = Guid.NewGuid();
var concurrentId = Guid.NewGuid();
var pdf = CreatePdf("Synthetic A");
var otherPdf = CreatePdf("Synthetic B");
var typeDirectory = Path.Combine(root, "packing-list");

try
{
    var key = await store.WriteAsync("packing-list", id, pdf);
    if (key != Path.Combine("packing-list", $"{id:D}.pdf") || Path.IsPathRooted(key))
        throw new InvalidOperationException("The generated key is not the expected relative key.");
    CheckEqual(pdf, await store.ReadAsync(key));

    var repeatedKeys = await Task.WhenAll(
        Enumerable.Range(0, 8).Select(_ => store.WriteAsync("packing-list", id, pdf)));
    if (repeatedKeys.Any(repeated => repeated != key) || Directory.GetFiles(typeDirectory).Length != 1)
        throw new InvalidOperationException("An identical write created a duplicate.");

    await ExpectAsync<DocumentStorageConflictException>(
        () => store.WriteAsync("packing-list", id, otherPdf));
    CheckEqual(pdf, await store.ReadAsync(key));
    if (Directory.GetFiles(typeDirectory).Length != 1)
        throw new InvalidOperationException("A conflicting write left an extra file.");

    var concurrent = await Task.WhenAll(AttemptWrite(pdf), AttemptWrite(otherPdf));
    if (concurrent.Count(result => result) != 1)
        throw new InvalidOperationException("Different concurrent writes did not produce exactly one winner.");
    var concurrentKey = Path.Combine("packing-list", $"{concurrentId:D}.pdf");
    CheckEqual(concurrent[0] ? pdf : otherPdf, await store.ReadAsync(concurrentKey));
    if (Directory.GetFiles(typeDirectory).Length != 2)
        throw new InvalidOperationException("Concurrent writes left unexpected files.");

    await ExpectAsync<ArgumentException>(() => store.WriteAsync("../escape", id, pdf));
    await ExpectAsync<ArgumentException>(() => store.WriteAsync("con", id, pdf));
    await ExpectAsync<ArgumentException>(() => store.WriteAsync("packing-list\n", id, pdf));
    await ExpectAsync<ArgumentException>(() => store.ReadAsync(Path.Combine("..", $"{id:D}.pdf")));
    await ExpectAsync<ArgumentException>(() => store.WriteAsync("packing-list", id, "not a pdf"u8.ToArray()));
    await ExpectAsync<InvalidOperationException>(() => new PdfDocumentStore(null).ReadAsync(key));
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    await ExpectAsync<OperationCanceledException>(
        () => store.WriteAsync("packing-list", id, pdf, cancellation.Token));
    await ExpectAsync<OperationCanceledException>(() => store.ReadAsync(key, cancellation.Token));
    CheckEqual(pdf, await store.ReadAsync(key));
    if (Directory.GetFiles(typeDirectory).Length != 2)
        throw new InvalidOperationException("Cancelled write left an extra file.");
    Console.WriteLine("PASS: PDF round-trip, idempotency, conflicts, concurrency, safe keys and cancellation.");
}
finally
{
    File.Delete(Path.Combine(typeDirectory, $"{id:D}.pdf"));
    File.Delete(Path.Combine(typeDirectory, $"{concurrentId:D}.pdf"));
    if (Directory.Exists(typeDirectory))
        Directory.Delete(typeDirectory);
    if (Directory.Exists(root))
        Directory.Delete(root);
}

async Task<bool> AttemptWrite(byte[] bytes)
{
    try
    {
        await store.WriteAsync("packing-list", concurrentId, bytes);
        return true;
    }
    catch (DocumentStorageConflictException)
    {
        return false;
    }
}

static void CheckEqual(byte[] expected, byte[] actual)
{
    if (!expected.AsSpan().SequenceEqual(actual))
        throw new InvalidOperationException("Stored PDF bytes differ.");
}

static async Task ExpectAsync<TException>(Func<Task> operation) where TException : Exception
{
    try
    {
        await operation();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static byte[] CreatePdf(string label)
{
    using var stream = new MemoryStream();
    var offsets = new List<long>();
    void Write(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes);
    }
    void Object(int number, string body)
    {
        offsets.Add(stream.Position);
        Write($"{number} 0 obj\n{body}\nendobj\n");
    }

    Write("%PDF-1.4\n");
    Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
    Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
    Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>");
    var content = $"BT /F1 10 Tf 10 50 Td ({label}) Tj ET\n";
    Object(4, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");
    Object(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    var xref = stream.Position;
    Write("xref\n0 6\n0000000000 65535 f \n");
    foreach (var offset in offsets)
        Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
    Write($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    return stream.ToArray();
}
