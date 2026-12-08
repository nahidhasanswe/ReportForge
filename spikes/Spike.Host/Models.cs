namespace Spike.Host;

public record InvoiceLine(string Item, int Qty, decimal Price);
public record InvoiceDto(string Number, string Customer, List<InvoiceLine> Lines);
