using System.Globalization;

namespace Atm.DocGen.Renderer;

/// <summary>Complete typed data model consumed by the packing-list print template.</summary>
public sealed record PackingListPrintModel(
    DocumentHeader Header,
    IReadOnlyList<PalletRow> PalletRows,
    PackagingDetails Packaging,
    WeightTotals Weights);

/// <summary>Document identity, parties, and delivery destination.</summary>
public sealed record DocumentHeader(
    string DocumentNumber,
    DateOnly DocumentDate,
    string WorkOrder,
    string Sender,
    string Recipient,
    string DeliveryLocation)
{
    public string DocumentDateText =>
        DocumentDate.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("sr-Latn-RS"));
}

/// <summary>One product row with pallet, lot, quantity, and weight details.</summary>
public sealed record PalletRow(
    string PalletCode,
    string LineNumber,
    string ItemCode,
    string ItemDescription,
    int Quantity,
    string Unit,
    string Lot,
    decimal NetWeightKg,
    decimal GrossWeightKg,
    bool IsLastRow)
{
    private static readonly CultureInfo SerbianCulture = CultureInfo.GetCultureInfo("sr-Latn-RS");

    public string NetWeightText => NetWeightKg.ToString("N2", SerbianCulture);
    public string GrossWeightText => GrossWeightKg.ToString("N2", SerbianCulture);
}

/// <summary>Summary of the packages and pallets represented by the rows.</summary>
public sealed record PackagingDetails(
    int PalletCount,
    int ItemCount,
    string Description);

/// <summary>Completed net and gross weights printed in the summary block.</summary>
public sealed record WeightTotals(decimal NetWeightKg, decimal GrossWeightKg)
{
    private static readonly CultureInfo SerbianCulture = CultureInfo.GetCultureInfo("sr-Latn-RS");

    public string NetWeightText => NetWeightKg.ToString("N2", SerbianCulture);
    public string GrossWeightText => GrossWeightKg.ToString("N2", SerbianCulture);
}

internal static class DemoPackingList
{
    private static readonly decimal[] NetWeights =
    [
        84.00m, 36.80m, 12.00m, 27.00m, 27.60m, 55.00m, 18.00m, 43.20m,
        38.40m, 9.60m, 31.20m, 64.00m, 40.50m, 57.60m, 16.00m, 24.00m,
        44.80m, 22.00m, 8.00m, 39.20m, 28.00m, 35.20m, 12.80m, 1.00m
    ];

    private static readonly decimal[] GrossWeights =
    [
        91.20m, 41.60m, 14.40m, 31.20m, 31.80m, 60.00m, 21.00m, 48.24m,
        43.20m, 12.00m, 35.04m, 70.40m, 45.90m, 64.00m, 19.20m, 28.00m,
        50.56m, 25.00m, 10.40m, 44.80m, 32.00m, 40.00m, 15.36m, 1.40m
    ];

    public static PackingListPrintModel Create()
    {
        var rows = Enumerable.Range(1, 24)
            .Select(number =>
            {
                var palletNumber = ((number - 1) / 4) + 1;
                var lastRow = number == 24;
                var description = number switch
                {
                    1 => "Nosač prednjeg sklopa, pocinkovani čelik sa zaštitnim slojem za montažu u industrijsku opremu A&B",
                    24 => "KRAJ PROBNE LISTE — POSLEDNJI RED (č, ć, š, ž, đ)",
                    _ => $"Sintetička komponenta od čelika, stavka {number:00}"
                };

                return new PalletRow(
                    $"PAL-{palletNumber:000}",
                    number.ToString("00", CultureInfo.InvariantCulture),
                    lastRow ? "DEMO-END" : $"ATM-{41000 + number}",
                    description,
                    lastRow ? 1 : number * 10,
                    "kom",
                    lastRow ? "LOT-DEMO-END" : $"LOT-26-{1200 + number}",
                    NetWeights[number - 1],
                    GrossWeights[number - 1],
                    lastRow);
            })
            .ToArray();

        return new PackingListPrintModel(
            new DocumentHeader(
                "PL-DEMO-2026-0042",
                new DateOnly(2026, 12, 5),
                "WO-DEMO-7318",
                "ATM Industrija — probni pogon",
                "Test kupac d.o.o., Novi Sad",
                "Bulevar Evrope 42, Novi Sad"),
            rows,
            new PackagingDetails(6, rows.Length, "6 drvenih paleta"),
            new WeightTotals(775.90m, 876.70m));
    }
}
