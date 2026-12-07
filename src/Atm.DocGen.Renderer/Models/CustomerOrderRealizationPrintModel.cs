using System.Globalization;

namespace Atm.DocGen.Renderer;

/// <summary>Report rows, applied filters, and precomputed totals for printing.</summary>
public sealed record CustomerOrderRealizationPrintModel(
    string ReportTitle,
    CustomerOrderRealizationFilters Filters,
    IReadOnlyList<CustomerOrderRealizationRow> Rows,
    IReadOnlyList<CustomerOrderRealizationUnitTotal> Totals);

/// <summary>Filters applied by the report producer; values are displayed as supplied.</summary>
public sealed record CustomerOrderRealizationFilters(
    string? Customer,
    DateOnly? RequestedDeliveryDateFrom,
    DateOnly? RequestedDeliveryDateTo,
    string? RemainingQuantityDescription)
{
    private static readonly CultureInfo SerbianCulture = CultureInfo.GetCultureInfo("sr-Latn-RS");

    public string RequestedDeliveryDateRangeText =>
        $"{RequestedDeliveryDateFrom?.ToString("dd.MM.yyyy", SerbianCulture) ?? "bez početka"} – " +
        $"{RequestedDeliveryDateTo?.ToString("dd.MM.yyyy", SerbianCulture) ?? "bez kraja"}";
}

/// <summary>One customer-order item with shipment, return, and remaining quantities.</summary>
public sealed record CustomerOrderRealizationRow(
    string OrderNumber,
    string Customer,
    string ItemCode,
    string ItemName,
    DateOnly RequestedDeliveryDate,
    string UnitOfMeasure,
    decimal OrderedQuantity,
    decimal RecordedShipmentQuantity,
    decimal ReturnQuantity,
    decimal NetDeliveredQuantity,
    decimal RemainingToDeliverQuantity)
{
    private static readonly CultureInfo SerbianCulture = CultureInfo.GetCultureInfo("sr-Latn-RS");

    public string RequestedDeliveryDateText =>
        RequestedDeliveryDate.ToString("dd.MM.yyyy", SerbianCulture);
    public string OrderedQuantityText => Format(OrderedQuantity);
    public string RecordedShipmentQuantityText => Format(RecordedShipmentQuantity);
    public string ReturnQuantityText => Format(ReturnQuantity);
    public string NetDeliveredQuantityText => Format(NetDeliveredQuantity);
    public string RemainingToDeliverQuantityText => Format(RemainingToDeliverQuantity);

    private static string Format(decimal quantity) =>
        quantity.ToString("#,##0.####", SerbianCulture);
}

/// <summary>Precomputed quantity totals for one unit of measure.</summary>
public sealed record CustomerOrderRealizationUnitTotal(
    string UnitOfMeasure,
    decimal OrderedQuantity,
    decimal RecordedShipmentQuantity,
    decimal ReturnQuantity,
    decimal NetDeliveredQuantity,
    decimal RemainingToDeliverQuantity)
{
    private static readonly CultureInfo SerbianCulture = CultureInfo.GetCultureInfo("sr-Latn-RS");

    public string OrderedQuantityText => Format(OrderedQuantity);
    public string RecordedShipmentQuantityText => Format(RecordedShipmentQuantity);
    public string ReturnQuantityText => Format(ReturnQuantity);
    public string NetDeliveredQuantityText => Format(NetDeliveredQuantity);
    public string RemainingToDeliverQuantityText => Format(RemainingToDeliverQuantity);

    private static string Format(decimal quantity) =>
        quantity.ToString("#,##0.####", SerbianCulture);
}
