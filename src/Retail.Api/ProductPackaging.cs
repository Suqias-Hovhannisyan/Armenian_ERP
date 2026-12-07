using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapProductPackaging(WebApplication app)
    {
        app.MapGet("/api/products/packages", (RetailStore store, CancellationToken token) => store.ListPackagesAsync(token));
        app.MapPost("/api/products/packages", async (ProductPackageRequest request, RetailStore store, CancellationToken token) =>
            Results.Content(await store.CreatePackageAsync(request, token), "application/json", statusCode: 201))
            .WithMetadata(new AdminOnly());
    }

    private async Task<ProductPackage[]> ListPackagesAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            SELECT Id,ProductId,Name,Barcode,UnitsPerPackage FROM dbo.ProductPackages ORDER BY ProductId,Name,Id;
            """, connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var packages = new List<ProductPackage>();
        while (await reader.ReadAsync(token))
            packages.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3),reader.GetDecimal(4)));
        return packages.ToArray();
    }

    private Task<string> CreatePackageAsync(ProductPackageRequest request, CancellationToken token)
    {
        var barcode = ProductIdentifiers.ValidateBarcode(request.Barcode);
        var lookup = ProductIdentifiers.LookupKey(barcode);
        var name = request.Name?.Trim();
        ValidateQuantity(request.UnitsPerPackage);
        if (barcode is null || name is not { Length: > 0 and <= 100 } || request.UnitsPerPackage <= 1)
            throw RetailException.Invalid("Enter a package name, barcode and more than one base unit.");

        return ExecuteWriteAsync(request.RequestId, new { Operation = "product-package", request.ProductId,
            Barcode = barcode, Name = name, Quantity = FormatQuantity(request.UnitsPerPackage) },
            async (connection, transaction) =>
            {
                var product = await GetProductAsync(connection, transaction, request.ProductId, token, forUpdate: true);
                if (product.RequiresMarking || product.UnitCode == "UNIT" && request.UnitsPerPackage != decimal.Truncate(request.UnitsPerPackage))
                    throw RetailException.Invalid("Packages require an unmarked product and valid base units.");

                using var collision = new SqlCommand("""
                    SELECT TOP (1) 1 FROM dbo.Products WITH (UPDLOCK,HOLDLOCK) WHERE BarcodeLookup=@lookup OR Gtin=@lookup;
                    """, connection, transaction);
                collision.Parameters.Add("@lookup", SqlDbType.VarChar, 64).Value = lookup!;
                if (await collision.ExecuteScalarAsync(token) is not null)
                    throw RetailException.Conflict("This barcode already belongs to a product.");

                var id = Guid.NewGuid();
                using var command = new SqlCommand("""
                    INSERT dbo.ProductPackages(Id,ProductId,Name,Barcode,BarcodeLookup,UnitsPerPackage)
                    VALUES (@id,@product,@name,@barcode,@lookup,@units);
                    """, connection, transaction);
                AddId(command,"@id",id);
                AddId(command,"@product",request.ProductId);
                command.Parameters.Add("@name", SqlDbType.NVarChar, 100).Value = name;
                command.Parameters.Add("@barcode", SqlDbType.VarChar, 64).Value = barcode;
                command.Parameters.Add("@lookup", SqlDbType.VarChar, 64).Value = lookup!;
                AddQuantity(command,"@units",request.UnitsPerPackage);
                try { await command.ExecuteNonQueryAsync(token); }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                { throw RetailException.Conflict("This packaging barcode is already in use."); }
                return new ProductPackage(id,request.ProductId,name,barcode,request.UnitsPerPackage);
            }, token);
    }
}
