namespace ReportForge.DemoApp;

public record InvoiceLine(string Description, int Quantity, decimal UnitPrice)
{
    public decimal Amount => Quantity * UnitPrice;
}

public record InvoiceDto(string Number, DateOnly Date, string Customer, List<InvoiceLine> Lines)
{
    public decimal Total => Lines.Sum(l => l.Amount);
}
