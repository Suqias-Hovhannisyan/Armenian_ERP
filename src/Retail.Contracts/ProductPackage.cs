namespace Retail.Contracts;

public sealed record ProductPackage(Guid Id, Guid ProductId, string Name, string Barcode, decimal UnitsPerPackage);
public sealed record ProductPackageRequest(Guid RequestId, Guid ProductId, string? Name, string? Barcode, decimal UnitsPerPackage);
