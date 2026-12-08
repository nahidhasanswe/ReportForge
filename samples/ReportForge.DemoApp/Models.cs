namespace AspNet.Core.ReportForge.DemoApp;

public record InvoiceLine(string Description, int Quantity, decimal UnitPrice)
{
    public decimal Amount => Quantity * UnitPrice;
}

public record InvoiceDto(string Number, DateOnly Date, string Customer, List<InvoiceLine> Lines)
{
    public decimal Total => Lines.Sum(l => l.Amount);
}

public record RegionSales(string Region, int Orders, decimal Amount);

public record MonthlySummary(string Month, string VerifyUrl, List<RegionSales> Regions)
{
    public decimal Total => Regions.Sum(r => r.Amount);
}
