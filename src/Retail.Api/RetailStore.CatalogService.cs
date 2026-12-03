using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal sealed class CatalogService(RetailStore store)
    {
        public async Task<IReadOnlyList<Product>> ListProductsAsync(CancellationToken token)
        {
            await using var connection = new SqlConnection(store.ConnectionString);
            await connection.OpenAsync(token);
            await using var command = new SqlCommand(
                ProductProjection + " ORDER BY p.Sku;", connection);
            await using var reader = await command.ExecuteReaderAsync(token);

            var products = new List<Product>();
            while (await reader.ReadAsync(token))
            {
                products.Add(ReadProduct(reader));
            }

            return products;
        }

        public Task<string> CreateProductAsync(CreateProductRequest request, CancellationToken token)
        {
            var (sku, name) = ValidateProduct(request);
            var unitId = request.UnitId ?? ProductClassifications.DefaultUnit;
            var productInput = new { Operation = "product", sku, name, request.UnitPriceAmd };
            // Existing request IDs used this fingerprint before classifications were added.
            object input = request.CategoryId is null && unitId == ProductClassifications.DefaultUnit
                ? productInput : new { Product = productInput, request.CategoryId, UnitId = unitId };
            if (request.CostPriceAmd.HasValue || request.Identifiers is not null)
                input = new { Product = input, request.CostPriceAmd, request.Identifiers };
            if (request.Discount?.Id is Guid discountId) input = new { Product = input, discountId };
            return store.ExecuteWriteAsync(request.RequestId, input,
                async (connection, transaction) =>
                {
                    var id = await InsertProductAsync(connection, transaction, request, token);
                    if (id is null) throw RetailException.Conflict("The SKU is already in use.");
                    if (request.Identifiers is { } codes)
                        await SaveCodesAsync(connection, transaction, id.Value, sku, codes, token);
                    return await GetProductAsync(connection, transaction, id.Value, token);
                }, token);
        }

        internal Task<string> UpdateProductAsync(Guid id, CreateProductRequest request, CancellationToken token)
        {
            var (sku, name) = ValidateProduct(request);
            return store.ExecuteWriteAsync(request.RequestId, new { Operation = "update-product", id, request }, async (connection, transaction) =>
            {
                using var cmd = new SqlCommand("""
                    UPDATE dbo.Products SET Sku=@sku,Name=@name,UnitPriceAmd=@price,CostPriceAmd=@cost,
                        DiscountId=CASE WHEN @setDiscount=1 THEN @discount ELSE DiscountId END,
                        CategoryId=@categoryId,UnitId=@unitId WHERE Id=@id;
                    """, connection, transaction);
                AddId(cmd, "@id", id);
                cmd.Parameters.Add("@sku", SqlDbType.NVarChar, 64).Value = sku;
                cmd.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = name;
                cmd.Parameters.Add("@price", SqlDbType.BigInt).Value = request.UnitPriceAmd;
                BindCost(cmd, request.CostPriceAmd);
                cmd.Parameters.Add("@setDiscount", SqlDbType.Bit).Value = request.Discount is not null;
                cmd.Parameters.Add("@discount", SqlDbType.UniqueIdentifier).Value = (object?)request.Discount?.Id ?? DBNull.Value;
                ProductClassifications.Bind(cmd, request.CategoryId, request.UnitId ?? ProductClassifications.DefaultUnit);
                try
                {
                    if (await ProductClassifications.ExecuteClassificationWriteAsync(cmd, token) == 0)
                        throw RetailException.Missing("Product not found.");
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    throw RetailException.Conflict("The SKU is already in use.");
                }
                if (request.Identifiers is { } codes)
                {
                    await SaveCodesAsync(connection, transaction, id, sku, codes, token);
                    if (string.IsNullOrWhiteSpace(codes.DataMatrix))
                    {
                        cmd.CommandText = "UPDATE dbo.Products SET CatalogDataMatrix=NULL WHERE Id=@id";
                        await cmd.ExecuteNonQueryAsync(token);
                    }
                }
                return await GetProductAsync(connection, transaction, id, token);
            }, token, async (connection, transaction) =>
                await GetProductAsync(connection, transaction, id, token, forUpdate: true));
        }

        internal sealed record ImportRow(Guid RequestId, string? Sku, string? Name, long UnitPriceAmd,
            Guid? CategoryId = null, Guid? UnitId = null, string? Barcode = null, string? DataMatrix = null,
            string? AtgCode = null, string? Gtin = null, bool RequiresMarking = false,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? CostPriceAmd = null)
        {
            internal CreateProductRequest Product => new(RequestId, Sku, Name, UnitPriceAmd, CategoryId, UnitId, CostPriceAmd);
            internal bool HasIdentifiers => RequiresMarking || new[] { Barcode, DataMatrix, AtgCode, Gtin }.Any(v => !string.IsNullOrWhiteSpace(v));
        }

        internal sealed record ProductImport(Guid RequestId, ImportRow?[]? Rows);

        internal Task<string> ImportProductsAsync(ProductImport request, bool isAdmin, CancellationToken token)
        {
            if (request.Rows is not { Length: > 0 and <= 1000 } rows)
                throw RetailException.Invalid("Provide between 1 and 1000 products.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row is null) throw RetailException.Invalid("Empty product row.");
                if (row.HasIdentifiers && !isAdmin) throw new RetailException(403, "Administrator access is required to import product identifiers.");
                var (sku, _) = ValidateProduct(row.Product);
                if (!seen.Add(sku)) throw RetailException.Invalid($"Repeated SKU: {sku}");
            }
            object fingerprint = rows.Any(row => row!.HasIdentifiers) ? (object)rows : rows.Select(row => row!.Product).ToArray();
            return store.ExecuteWriteAsync(request.RequestId, new { Operation = "product-import", rows = fingerprint },
                async (connection, transaction) =>
                {
                    var created = 0;
                    foreach (var row in rows)
                    {
                        var item = row!;
                        var id = await InsertProductAsync(connection, transaction, item.Product, token);
                        if (id is null) continue;
                        if (item.HasIdentifiers)
                        {
                            await SaveCodesAsync(connection, transaction, id.Value, item.Sku,
                                new(item.Barcode, item.Gtin, item.AtgCode, item.DataMatrix, item.RequiresMarking), token);
                        }
                        created++;
                    }
                    return new { Created = created, Skipped = rows.Length - created };
                }, token);
        }

        private static async Task SaveCodesAsync(SqlConnection connection, SqlTransaction transaction, Guid id,
            string? sku, ProductCodes item, CancellationToken token)
        {
            var gtin = item.Gtin;
            if (!string.IsNullOrWhiteSpace(item.DataMatrix))
            {
                var unit = MarkingLedger.Parse([item.DataMatrix]).Single();
                if (!string.IsNullOrWhiteSpace(gtin) && gtin.Trim().PadLeft(14, '0') != unit.Gtin)
                    throw RetailException.Invalid($"GTIN and Data Matrix differ for {sku}.");
                gtin = unit.Gtin;
            }
            await ProductIdentifiers.WriteAsync(id, new(item.Barcode, gtin, item.AtgCode, item.RequiresMarking),
                connection, transaction, token);
            if (!string.IsNullOrWhiteSpace(item.DataMatrix))
            {
                using var cmd = new SqlCommand("UPDATE dbo.Products SET CatalogDataMatrix=@code WHERE Id=@id", connection, transaction);
                cmd.Parameters.Add("@code", SqlDbType.VarChar, 515).Value = item.DataMatrix;
                AddId(cmd, "@id", id);
                await cmd.ExecuteNonQueryAsync(token);
            }
        }

        private static void BindCost(SqlCommand command, decimal? cost)
        {
            var parameter = command.Parameters.Add("@cost", SqlDbType.Decimal);
            parameter.Precision = 19;
            parameter.Scale = 6;
            parameter.Value = (object?)cost ?? DBNull.Value;
        }

        private static (string Sku, string Name) ValidateProduct(CreateProductRequest request)
        {
            var sku = request.Sku?.Trim();
            var name = request.Name?.Trim();
            if (string.IsNullOrEmpty(sku) || sku.Length > 64 || string.IsNullOrEmpty(name) || name.Length > 200)
            {
                throw RetailException.Invalid("Provide a SKU of 1–64 characters and a product name of 1–200 characters.");
            }

            if (request.UnitPriceAmd is < 1 or > MaximumPrice)
            {
                throw RetailException.Invalid("Unit price must be a positive whole AMD amount up to 1,000,000,000.");
            }

            if (request.CostPriceAmd is decimal cost && (cost is < 0 or > MaximumPrice || decimal.Round(cost, 6) != cost))
                throw RetailException.Invalid("Cost must be between 0 and 1,000,000,000 AMD.");
            return (sku, name);
        }

        private static async Task<Guid?> InsertProductAsync(SqlConnection connection, SqlTransaction transaction,
            CreateProductRequest request, CancellationToken token)
        {
            var id = Guid.NewGuid();
            await using var command = new SqlCommand("""
                INSERT INTO dbo.Products(Id, Sku, Name, UnitPriceAmd, Stock, CategoryId, UnitId, CostPriceAmd, DiscountId)
                SELECT @id, @sku, @name, @price, 0, @categoryId, @unitId, @cost, @discount
                WHERE NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Sku = @sku);
                """, connection, transaction);
            AddId(command, "@id", id);
            command.Parameters.Add("@sku", SqlDbType.NVarChar, 64).Value = request.Sku!.Trim();
            command.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = request.Name!.Trim();
            command.Parameters.Add("@price", SqlDbType.BigInt).Value = request.UnitPriceAmd;
            BindCost(command, request.CostPriceAmd);
            command.Parameters.Add("@discount", SqlDbType.UniqueIdentifier).Value = (object?)request.Discount?.Id ?? DBNull.Value;
            ProductClassifications.Bind(command, request.CategoryId, request.UnitId ?? ProductClassifications.DefaultUnit);
            return await ProductClassifications.ExecuteClassificationWriteAsync(command, token) == 0 ? null : id;
        }
    }
}
