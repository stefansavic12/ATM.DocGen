using Atm.DocGen.Renderer;

if (args.Length != 3)
    throw new ArgumentException("Expected template root, asset root and rendered output path.");

var model = new PackingListPrintModel(
    new DocumentHeader("PL-DEMO", new DateOnly(2026, 12, 5), "RN-1", "ATM", "Kupac", "Novi Sad"),
    [
        new PalletRow("QR-PAL-001", "1", "A", "Prva", 10, "kom", "L1", 1, 2, false),
        new PalletRow("QR-PAL-002", "2", "B", "Druga", 20, "kom", "L2", 3, 4, false)
    ],
    new PackagingDetails(2, 2, "Palete"),
    new WeightTotals(4, 6));

var renderer = new DocumentHtmlRenderer(args[0], args[1]);
var result = await renderer.RenderAsync("packing-list", "v1", "sr-Latn-RS", model, CancellationToken.None);
await File.WriteAllTextAsync(args[2], result.Html);
