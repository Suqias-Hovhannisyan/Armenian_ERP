using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Http;

namespace Retail.Api;

internal sealed partial class RetailStore(string connectionString, IHttpContextAccessor httpContextAccessor)
{
    private const decimal MaximumQuantity = 1_000_000m;
    private const decimal MaximumStock = 1_000_000_000_000m;
    private const long MaximumPrice = 1_000_000_000;
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    internal const string ProductProjection = """
        SELECT p.Id, p.Sku, p.Name, p.UnitPriceAmd, p.Stock,
               p.CategoryId, c.Name, p.UnitId, u.Name, u.Code, p.Barcode, p.CatalogDataMatrix, p.AtgCode, p.Gtin, p.RequiresMarking, p.CostPriceAmd, d.Id, d.Name, d.PercentOff
        FROM dbo.Products p
        JOIN dbo.ProductUnits u ON u.Id = p.UnitId
        LEFT JOIN dbo.SalesDiscounts d ON d.Id = p.DiscountId
        LEFT JOIN dbo.ProductCategories c ON c.Id = p.CategoryId
        """;

    public async Task<IReadOnlyList<Product>> ListProductsAsync(CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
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

    public async Task<ProductStock> GetStockAsync(Guid productId, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        var product = await GetProductAsync(connection, null, productId, token);
        return new ProductStock(product.Id, product.Stock);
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
        return ExecuteWriteAsync(request.RequestId, input,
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
        return ExecuteWriteAsync(request.RequestId, new { Operation = "update-product", id, request }, async (connection, transaction) =>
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
        return ExecuteWriteAsync(request.RequestId, new { Operation = "product-import", rows = fingerprint },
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

    public Task<string> ReceiveAsync(StockRequest request, CancellationToken token, Guid? purchaseLineId = null, decimal? openingUnitCost = null)
    {
        ValidateQuantity(request.Quantity);
        var codes = MarkingLedger.Parse(request.MarkingCodes);
        object receipt = new { Operation = "receipt", request.ProductId, Quantity = FormatQuantity(request.Quantity) };
        if (purchaseLineId.HasValue) receipt = new { Receipt = receipt, purchaseLineId };
        if (openingUnitCost is decimal cost)
        {
            if (cost is < 0 or > MaximumPrice || decimal.Round(cost, 6) != cost)
                throw RetailException.Invalid("Enter a valid opening unit cost (up to six decimal places).");
            receipt = new { Receipt = receipt, OpeningUnitCost = cost.ToString("0.######", CultureInfo.InvariantCulture) };
        }
        return ExecuteWriteAsync(request.RequestId, MarkingLedger.Fingerprint(receipt, codes),
            async (connection, transaction) =>
            {
                var product = await GetProductAsync(connection, transaction, request.ProductId, token, forUpdate: true);
                var movement = new StockMovement(Guid.NewGuid(), product.Id, request.Quantity, product.Stock + request.Quantity);
                await SetStockAsync(connection, transaction, movement.ProductId, movement.Stock, token);
                await AddMovementAsync(connection, transaction, movement.Id, product.Id, null, "receipt",
                    request.Quantity, null, null, token);
                await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, null, "receipt", request.Quantity, codes, token);
                if (purchaseLineId is Guid lineId)
                    await LinkReceiptAsync(connection, transaction, lineId, product, movement, openingUnitCost, token);
                return movement;
            }, token);
    }

    public Task<string> SellAsync(StockRequest request, AccountInfo cashier, CancellationToken token)
    {
        ValidateQuantity(request.Quantity);
        var codes = MarkingLedger.Parse(request.MarkingCodes);
        return ExecuteWriteAsync(request.RequestId,
            MarkingLedger.Fingerprint(new { Operation = "sale", request.ProductId, Quantity = FormatQuantity(request.Quantity) }, codes),
            (connection, transaction) => SellLineAsync(connection, transaction, request.ProductId, request.Quantity, codes, cashier, token),
            token);
    }

    public Task<string> CheckoutAsync(CartRequest request, AccountInfo cashier, CancellationToken token)
    {
        if (request.Lines is not { Length: > 0 and <= 500 })
            throw RetailException.Invalid("Provide between 1 and 500 cart lines.");

        var manualDiscountReason = request.ManualDiscountReason?.Trim();
        if (manualDiscountReason is { Length: > 500 })
            throw RetailException.Invalid("Discount reason must be 500 characters or fewer.");

        var products = new HashSet<Guid>();
        var units = new HashSet<(string Gtin, string Serial)>();
        var lines = new List<(Guid ProductId, decimal Quantity, ScannedUnit[] Codes, decimal DiscountPercent)>();
        foreach (var line in request.Lines)
        {
            if (line is null || line.ProductId == Guid.Empty || !products.Add(line.ProductId))
                throw RetailException.Invalid("Each line must specify a distinct product.");
            ValidateQuantity(line.Quantity);
            ValidateDiscount(line.DiscountPercent);
            var codes = MarkingLedger.Parse(line.MarkingCodes);
            if (codes.Any(code => !units.Add((code.Gtin, code.Serial))))
                throw RetailException.Invalid("A unit was scanned more than once in this cart.");
            lines.Add((line.ProductId, line.Quantity, codes, line.DiscountPercent));
        }

        var fingerprint = new
        {
            Operation = "cart",
            Lines = lines.Select(line => new
            {
                line.ProductId,
                Quantity = FormatQuantity(line.Quantity),
                Codes = line.Codes.Select(code => code.Payload)
            })
        };
        object cartInput = lines.Any(l => l.DiscountPercent != 0) || manualDiscountReason is not null
            ? new
            {
                Cart = fingerprint,
                Discounts = lines.Select(l => l.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)),
                ManualDiscountReason = manualDiscountReason
            }
            : fingerprint;
        return ExecuteWriteAsync(request.RequestId, cartInput, async (connection, transaction) =>
        {
            foreach (var productId in lines.Select(line => line.ProductId).OrderBy(id => id))
                await GetProductAsync(connection, transaction, productId, token, forUpdate: true);

            var receiptId = Guid.NewGuid();
            await using var header = new SqlCommand(
                "INSERT INTO dbo.PosReceipts(Id) VALUES (@receiptId);", connection, transaction);
            AddId(header, "@receiptId", receiptId);
            await header.ExecuteNonQueryAsync(token);

            var movements = new List<SaleMovement>(lines.Count);
            await using var link = new SqlCommand("""
                INSERT INTO dbo.PosReceiptLines(ReceiptId, LineNumber, SaleId)
                VALUES (@receiptId, @number, @saleId);
                """, connection, transaction);
            AddId(link, "@receiptId", receiptId);
            var number = link.Parameters.Add("@number", SqlDbType.Int);
            var saleId = link.Parameters.Add("@saleId", SqlDbType.UniqueIdentifier);
            foreach (var line in lines)
            {
                var movement = await SellLineAsync(connection, transaction, line.ProductId, line.Quantity, line.Codes, cashier, token, line.DiscountPercent, manualDiscountReason);
                number.Value = movements.Count + 1;
                saleId.Value = movement.Id;
                await link.ExecuteNonQueryAsync(token);
                movements.Add(movement);
            }
            return new CartReceipt(receiptId, movements.Sum(line => line.TotalAmd), movements);
        }, token);
    }

    private static async Task<SaleMovement> SellLineAsync(SqlConnection connection, SqlTransaction transaction,
        Guid productId, decimal quantity, ScannedUnit[] codes, AccountInfo cashier, CancellationToken token, decimal discountPercent = 0, string? manualDiscountReason = null)
    {
        var product = await GetProductAsync(connection, transaction, productId, token, forUpdate: true);
        if (product.Stock < quantity)
        {
            throw RetailException.Conflict("Insufficient stock for this sale.");
        }

        var effectiveDiscount = product.DiscountPercent;
        if (discountPercent > product.DiscountPercent)
        {
            if (cashier.Role is not ("Manager" or "Admin"))
                throw new RetailException(403, "A Manager or Admin must approve discounts above the configured product discount.");
            if (string.IsNullOrWhiteSpace(manualDiscountReason))
                throw RetailException.Invalid("Enter a reason for the manual discount.");
            effectiveDiscount = discountPercent;
        }

        var id = Guid.NewGuid();
        var movement = new SaleMovement(id, product.Id, quantity, product.Stock - quantity,
            product.UnitPriceAmd, CalculateTotal(quantity, product.UnitPriceAmd, effectiveDiscount));
        await using var command = new SqlCommand("""
            INSERT INTO dbo.Sales(Id, ProductId, Quantity, ReturnedQuantity, UnitPriceAmd, CashierUserId, CashierEmail, DiscountPercent, DiscountReason)
            VALUES (@id, @productId, @quantity, 0, @price, @cashierId, @cashierEmail, @discount, @discountReason);
            """, connection, transaction);
        AddId(command, "@id", id);
        AddId(command, "@productId", product.Id);
        AddQuantity(command, "@quantity", quantity);
        command.Parameters.Add("@price", SqlDbType.BigInt).Value = product.UnitPriceAmd;
        AddQuantity(command, "@discount", effectiveDiscount);
        command.Parameters.Add("@discountReason", SqlDbType.NVarChar, 500).Value =
            effectiveDiscount > product.DiscountPercent ? manualDiscountReason! : DBNull.Value;
        command.Parameters.Add("@cashierId", SqlDbType.NVarChar, 450).Value = (object?)cashier.UserId ?? DBNull.Value;
        command.Parameters.Add("@cashierEmail", SqlDbType.NVarChar, 256).Value = (object?)cashier.Email ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(token);

        await SetStockAsync(connection, transaction, product.Id, movement.Stock, token);
        await AddMovementAsync(connection, transaction, movement.Id, product.Id, id, "sale",
            -quantity, movement.UnitPriceAmd, movement.TotalAmd, token);
        await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, id, "sale", quantity, codes, token);
        return movement;
    }

    public Task<string> ReturnAsync(Guid saleId, ReturnRequest request, CancellationToken token, Guid? orderId = null, AccountInfo? actor = null)
    {
        ValidateQuantity(request.Quantity);
        var reason = request.Reason?.Trim();
        if (reason is { Length: > 500 }) throw RetailException.Invalid("Return reason must be 500 characters or fewer.");
        if (actor?.Role is not ("Manager" or "Admin") && string.IsNullOrWhiteSpace(reason))
            throw new RetailException(403, "A manager approval or return reason is required.");
        var codes = MarkingLedger.Parse(request.MarkingCodes);
        object input = MarkingLedger.Fingerprint(new { Operation = "return", SaleId = saleId, Quantity = FormatQuantity(request.Quantity), Reason = reason }, codes);
        if (orderId.HasValue) input = new { OrderId = orderId.Value, Return = input };
        return ExecuteWriteAsync(request.RequestId, input,
            async (connection, transaction) =>
            {
                if (orderId is Guid expected)
                {
                    using var check = new SqlCommand("SELECT COALESCE((SELECT ReceiptId FROM dbo.PosReceiptLines WHERE SaleId=@line), @line)", connection, transaction);
                    AddId(check, "@line", saleId);
                    if (!Equals(await check.ExecuteScalarAsync(token), expected)) throw RetailException.Missing("Order line not found.");
                }
                var sale = await GetSaleAsync(connection, transaction, saleId, token);
                var returnedQuantity = sale.ReturnedQuantity + request.Quantity;
                if (returnedQuantity > sale.Quantity)
                {
                    throw RetailException.Conflict("The requested quantity exceeds the remaining returnable quantity.");
                }

                var product = await GetProductAsync(connection, transaction, sale.ProductId, token, forUpdate: true);
                var totalAmd = CalculateTotal(returnedQuantity, sale.UnitPriceAmd, sale.DiscountPercent)
                    - CalculateTotal(sale.ReturnedQuantity, sale.UnitPriceAmd, sale.DiscountPercent);
                var movement = new SaleMovement(Guid.NewGuid(), product.Id, request.Quantity,
                    product.Stock + request.Quantity, sale.UnitPriceAmd, totalAmd);
                await using var command = new SqlCommand(
                    "UPDATE dbo.Sales SET ReturnedQuantity = @quantity WHERE Id = @id;", connection, transaction);
                AddQuantity(command, "@quantity", returnedQuantity);
                AddId(command, "@id", saleId);
                await command.ExecuteNonQueryAsync(token);

                await SetStockAsync(connection, transaction, product.Id, movement.Stock, token);
                await AddMovementAsync(connection, transaction, movement.Id, product.Id, saleId, "return",
                    request.Quantity, movement.UnitPriceAmd, movement.TotalAmd, token, request.Reason);
                await MarkingLedger.ApplyAsync(connection, transaction, product.Id, movement.Id, saleId, "return", request.Quantity, codes, token);
                return movement;
            }, token);
    }

    private async Task<string> ExecuteWriteAsync<T>(Guid requestId, object input,
        Func<SqlConnection, SqlTransaction, Task<T>> apply, CancellationToken token,
        Func<SqlConnection, SqlTransaction, Task<object?>>? readOldValue = null)
    {
        if (requestId == Guid.Empty)
        {
            throw RetailException.Invalid("A non-empty requestId is required.");
        }

        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);

        var existing = await GetWriteRequestAsync(connection, transaction, requestId, token);
        if (existing is { } previous)
        {
            if (!CryptographicOperations.FixedTimeEquals(previous.Fingerprint, fingerprint))
            {
                throw RetailException.Conflict("This requestId was already used with different data.");
            }

            await transaction.CommitAsync(token);
            return previous.ResponseJson;
        }

        var oldValue = readOldValue is null ? null : await readOldValue(connection, transaction);
        var response = await apply(connection, transaction);
        var json = JsonSerializer.Serialize(response, ResponseJson);
        var oldJson = oldValue is null ? null : JsonSerializer.Serialize(oldValue, ResponseJson);

        var http = httpContextAccessor.HttpContext;
        var account = http?.Items[typeof(AccountInfo)] as AccountInfo;
        var entityId = response is not null && response.GetType().GetProperty("Id")?.GetValue(response) is Guid id
            ? id
            : requestId;
        var action = $"{http?.Request.Method} {http?.Request.Path.Value}";
        if (action.Length > 200) action = action[..200];
        await using (var audit = new SqlCommand("""
            INSERT INTO dbo.AuditEvents(Id, ActorUserId, ActorEmail, Action, EntityId, OldValue, NewValue)
            VALUES (@id, @actorUserId, @actorEmail, @action, @entityId, @oldValue, @newValue);
            """, connection, transaction))
        {
            AddId(audit, "@id", Guid.NewGuid());
            audit.Parameters.Add("@actorUserId", SqlDbType.NVarChar, 450).Value = (object?)account?.UserId ?? DBNull.Value;
            audit.Parameters.Add("@actorEmail", SqlDbType.NVarChar, 256).Value = (object?)account?.Email ?? DBNull.Value;
            audit.Parameters.Add("@action", SqlDbType.NVarChar, 200).Value = action;
            AddId(audit, "@entityId", entityId);
            audit.Parameters.Add("@oldValue", SqlDbType.NVarChar, -1).Value = (object?)oldJson ?? DBNull.Value;
            audit.Parameters.Add("@newValue", SqlDbType.NVarChar, -1).Value = json;
            await audit.ExecuteNonQueryAsync(token);
        }
        await using var command = new SqlCommand("""
            INSERT INTO dbo.WriteRequests(RequestId, Fingerprint, ResponseJson)
            VALUES (@requestId, @fingerprint, @json);
            """, connection, transaction);
        AddId(command, "@requestId", requestId);
        command.Parameters.Add("@fingerprint", SqlDbType.Binary, 32).Value = fingerprint;
        command.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return json;
    }

    private static async Task<(byte[] Fingerprint, string ResponseJson)?> GetWriteRequestAsync(
        SqlConnection connection, SqlTransaction transaction, Guid requestId, CancellationToken token)
    {
        await using var command = new SqlCommand(
            "SELECT Fingerprint, ResponseJson FROM dbo.WriteRequests WITH (UPDLOCK, HOLDLOCK) WHERE RequestId = @requestId;",
            connection, transaction);
        AddId(command, "@requestId", requestId);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return (reader.GetFieldValue<byte[]>(0), reader.GetString(1));
        }

        return null;
    }

    private static async Task<Product> GetProductAsync(SqlConnection connection, SqlTransaction? transaction,
        Guid id, CancellationToken token, bool forUpdate = false)
    {
        var projection = forUpdate
            ? ProductProjection.Replace("FROM dbo.Products p", "FROM dbo.Products p WITH (UPDLOCK, ROWLOCK)")
            : ProductProjection;
        await using var command = new SqlCommand(
            projection + " WHERE p.Id = @id;", connection, transaction);
        AddId(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return ReadProduct(reader);
        }

        throw RetailException.Missing("Product was not found.");
    }

    internal static Product ReadProduct(SqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetDecimal(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetGuid(7), reader.GetString(8), reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetString(13), reader.GetBoolean(14), reader.IsDBNull(15) ? null : reader.GetDecimal(15),
            reader.IsDBNull(16) ? null : reader.GetGuid(16), reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? 0 : reader.GetDecimal(18));

    private static async Task<(Guid ProductId, decimal Quantity, decimal ReturnedQuantity, long UnitPriceAmd, decimal DiscountPercent)> GetSaleAsync(
        SqlConnection connection, SqlTransaction transaction, Guid id, CancellationToken token)
    {
        await using var command = new SqlCommand("""
            SELECT ProductId, Quantity, ReturnedQuantity, UnitPriceAmd, DiscountPercent FROM dbo.Sales WITH (UPDLOCK, ROWLOCK) WHERE Id = @id;
            """, connection, transaction);
        AddId(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            return (reader.GetGuid(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetInt64(3), reader.GetDecimal(4));
        }

        throw RetailException.Missing("Sale was not found.");
    }

    private static async Task SetStockAsync(SqlConnection connection, SqlTransaction transaction,
        Guid productId, decimal stock, CancellationToken token)
    {
        if (stock > MaximumStock)
        {
            throw RetailException.Conflict("This change would exceed the maximum supported stock.");
        }

        await using var command = new SqlCommand(
            "UPDATE dbo.Products SET Stock = @stock WHERE Id = @id;", connection, transaction);
        AddId(command, "@id", productId);
        AddQuantity(command, "@stock", stock);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task AddMovementAsync(SqlConnection connection, SqlTransaction transaction,
        Guid id, Guid productId, Guid? saleId, string kind, decimal delta, long? price, long? total,
        CancellationToken token, string? reason = null)
    {
        await using var command = new SqlCommand("""
            INSERT INTO dbo.StockMovements(Id, ProductId, SaleId, Kind, QuantityDelta, UnitPriceAmd, TotalAmd, Reason)
            VALUES (@id, @productId, @saleId, @kind, @delta, @price, @total, @reason);
            """, connection, transaction);
        AddId(command, "@id", id);
        AddId(command, "@productId", productId);
        AddId(command, "@saleId", saleId);
        command.Parameters.Add("@kind", SqlDbType.VarChar, 8).Value = kind;
        AddQuantity(command, "@delta", delta);
        command.Parameters.Add("@price", SqlDbType.BigInt).Value = (object?)price ?? DBNull.Value;
        command.Parameters.Add("@total", SqlDbType.BigInt).Value = (object?)total ?? DBNull.Value;
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 500).Value = (object?)reason ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(token);
    }

    private static void ValidateQuantity(decimal quantity)
    {
        if (quantity <= 0 || quantity > MaximumQuantity || decimal.Round(quantity, 3) != quantity)
        {
            throw RetailException.Invalid("Quantity must be positive, at most 1,000,000, with up to three decimal places.");
        }
    }

    private static string FormatQuantity(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    private static void ValidateDiscount(decimal percent)
    {
        if (percent is < 0 or > 100 || decimal.Round(percent, 2) != percent)
            throw RetailException.Invalid("Discount must be 0–100 percent with at most two decimal places.");
    }

    private static long CalculateTotal(decimal quantity, long unitPriceAmd, decimal discountPercent = 0) =>
        (long)decimal.Round(quantity * unitPriceAmd * (1 - discountPercent / 100m), 0, MidpointRounding.AwayFromZero);

    private static void AddId(SqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(name, SqlDbType.UniqueIdentifier).Value = (object?)value ?? DBNull.Value;

    private static void AddQuantity(SqlCommand command, string name, decimal value)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 19;
        parameter.Scale = 3;
        parameter.Value = value;
    }
}
