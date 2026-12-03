using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed record PurchaseSettings([property: System.Text.Json.Serialization.JsonRequired] bool AllowPartialReceipts);
internal sealed record SupplierRequest(Guid RequestId, string? Name);
internal sealed record PurchaseLine(Guid ProductId, decimal Quantity, long UnitPriceAmd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] decimal DiscountPercent = 0);
internal sealed record PurchaseReceiptRequest(Guid RequestId, Guid ProductId, decimal Quantity, string[]? MarkingCodes = null,
    decimal? OpeningUnitCostAmd = null);
internal sealed record PurchaseRequest(Guid RequestId, Guid SupplierId, PurchaseLine?[]? Lines);

internal sealed partial class RetailStore
{
    internal sealed class PurchasingService(RetailStore store)
    {
        internal static void MapPurchase(WebApplication app)
        {
            var group = app.MapGroup("/api/purchase").WithMetadata(new InventoryManagement());
            group.MapGet("/settings", (PurchasingService service, CancellationToken token) => service.ReadPurchaseAsync(
                "SELECT AllowPartialReceipts AS allowPartialReceipts FROM dbo.PurchaseSettings WHERE Id=1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", token));
            group.MapPut("/settings", async (PurchaseSettings settings, PurchasingService service, CancellationToken token) =>
            {
                await service.SavePurchaseSettingsAsync(settings, token);
                return Results.NoContent();
            }).WithMetadata(new AdminOnly());
            group.MapGet("/suppliers", (PurchasingService service, CancellationToken token) => service.ReadPurchaseAsync(
                "SELECT Id AS id, Name AS name FROM dbo.PurchaseSuppliers ORDER BY Name FOR JSON PATH", token));
            group.MapGet("/orders", (PurchasingService service, CancellationToken token) => service.ReadPurchaseAsync("""
                SELECT o.Number AS number,s.Name AS supplier,l.Id AS lineId,p.Id AS productId,p.Name AS product,
                    u.Name AS unitName,u.Code AS unitCode,p.RequiresMarking AS marked,l.Quantity AS quantity,l.UnitPriceAmd AS unitPriceAmd,l.DiscountPercent AS discountPercent,l.Received AS received
                FROM dbo.PurchaseOrders o JOIN dbo.PurchaseSuppliers s ON s.Id=o.SupplierId
                JOIN dbo.PurchaseLines l ON l.OrderId=o.Id JOIN dbo.Products p ON p.Id=l.ProductId
                JOIN dbo.ProductUnits u ON u.Id=l.OrderUnitId
                ORDER BY o.Number DESC,p.Name FOR JSON PATH
                """, token));
            group.MapPost("/suppliers", async (SupplierRequest input, PurchasingService service, CancellationToken token) =>
                Results.Content(await service.AddSupplierAsync(input, token), "application/json", statusCode:201));
            group.MapPost("/orders", async (PurchaseRequest input, PurchasingService service, CancellationToken token) =>
                Results.Content(await service.AddOrderAsync(input, token), "application/json", statusCode:201));
            group.MapPost("/lines/{id:guid}/receive", async (Guid id, PurchaseReceiptRequest input, InventoryService inventory, CancellationToken token) =>
                Results.Content(await inventory.ReceiveAsync(new StockRequest(input.RequestId, input.ProductId, input.Quantity, input.MarkingCodes), token, id, input.OpeningUnitCostAmd), "application/json", statusCode:201));
        }

        private async Task SavePurchaseSettingsAsync(PurchaseSettings settings, CancellationToken token)
        {
            await using var connection = new SqlConnection(store.ConnectionString);
            await connection.OpenAsync(token);
            using var cmd = new SqlCommand("UPDATE dbo.PurchaseSettings SET AllowPartialReceipts=@allow WHERE Id=1", connection);
            cmd.Parameters.Add("@allow", SqlDbType.Bit).Value = settings.AllowPartialReceipts;
            await cmd.ExecuteNonQueryAsync(token);
        }

        private async Task<IResult> ReadPurchaseAsync(string sql, CancellationToken token)
        {
            await using var connection = new SqlConnection(store.ConnectionString);
            await connection.OpenAsync(token);
            using var cmd = new SqlCommand(sql, connection);
            using var reader = await cmd.ExecuteReaderAsync(token);
            var json = new System.Text.StringBuilder();
            while (await reader.ReadAsync(token)) json.Append(reader.GetString(0));
            return Results.Content(json.Length == 0 ? "[]" : json.ToString(), "application/json");
        }

        private Task<string> AddSupplierAsync(SupplierRequest input, CancellationToken token)
        {
            var name = input.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 160) throw RetailException.Invalid("Enter a supplier name (1–160 characters).");
            return store.ExecuteWriteAsync(input.RequestId, new { Operation = "supplier", name }, async (conn, tx) =>
            {
                var id = Guid.NewGuid();
                using var cmd = new SqlCommand("INSERT dbo.PurchaseSuppliers(Id,Name) VALUES(@id,@name)", conn, tx);
                AddId(cmd, "@id", id);
                cmd.Parameters.Add("@name", SqlDbType.NVarChar,160).Value = name;
                try { await cmd.ExecuteNonQueryAsync(token); }
                catch(SqlException ex) when(ex.Number is 2601 or 2627) { throw RetailException.Conflict("Supplier already exists."); }
                return new { id, name };
            }, token);
        }

        private Task<string> AddOrderAsync(PurchaseRequest input, CancellationToken token)
        {
            if(input.Lines is not {Length: >0 and <=500} lines) throw RetailException.Invalid("Enter 1–500 purchase lines.");
            var seen = new HashSet<Guid>();
            foreach(var line in lines)
            {
                if(line is null || !seen.Add(line.ProductId) || line.UnitPriceAmd is <0 or >MaximumPrice)
                    throw RetailException.Invalid("Invalid purchase line or repeated product.");
                ValidateDiscount(line.DiscountPercent);
                ValidateQuantity(line.Quantity);
            }
            return store.ExecuteWriteAsync(input.RequestId,new { Operation="purchase-order",input.SupplierId,lines },async (conn, tx) =>
            {
                var id = Guid.NewGuid();
                using var cmd = new SqlCommand("INSERT dbo.PurchaseOrders(Id,SupplierId) OUTPUT INSERTED.Number VALUES(@id,@supplier)",conn,tx);
                AddId(cmd,"@id",id);
                AddId(cmd,"@supplier",input.SupplierId);
                try
                {
                    var number = (long)(await cmd.ExecuteScalarAsync(token))!;
                    foreach(var entry in lines)
                    {
                        var line = entry!;
                        using var add = new SqlCommand("INSERT dbo.PurchaseLines(Id,OrderId,ProductId,Quantity,UnitPriceAmd,OrderUnitId,DiscountPercent) SELECT NEWID(),@id,@product,@qty,@price,UnitId,@discount FROM dbo.Products WHERE Id=@product",conn,tx);
                        AddId(add,"@id",id);
                        AddId(add,"@product",line.ProductId);
                        AddQuantity(add,"@qty",line.Quantity);
                        AddQuantity(add,"@discount",line.DiscountPercent);
                        add.Parameters.Add("@price",SqlDbType.BigInt).Value=line.UnitPriceAmd;
                        if (await add.ExecuteNonQueryAsync(token) != 1) throw RetailException.Invalid("Unknown product.");
                    }
                    return new {id, number};
                }
                catch(SqlException ex) when(ex.Number==547) { throw RetailException.Invalid("Unknown supplier or product."); }
            }, token);
        }

        internal static async Task LinkReceiptAsync(SqlConnection conn, SqlTransaction tx, Guid lineId, Product product, StockMovement movement, decimal? openingUnitCost, CancellationToken token)
        {
            using var cmd = new SqlCommand("""
                UPDATE dbo.PurchaseLines SET Received=Received+@qty
                WHERE Id=@line AND ProductId=@product AND OrderUnitId=(SELECT UnitId FROM dbo.Products WHERE Id=@product) AND Quantity-Received>=@qty
                  AND (Quantity-Received=@qty OR EXISTS(SELECT 1 FROM dbo.PurchaseSettings WHERE Id=1 AND AllowPartialReceipts=1));
                """,conn,tx);
            AddId(cmd,"@line",lineId);
            AddId(cmd,"@product",movement.ProductId);
            AddQuantity(cmd,"@qty",movement.Quantity);
            if(await cmd.ExecuteNonQueryAsync(token)!=1) throw RetailException.Conflict("Check the purchase line, unit of measure and remaining quantity. Partial receipts may be disabled.");
            cmd.CommandText = "SELECT UnitPriceAmd * (1 - DiscountPercent / 100.0) FROM dbo.PurchaseLines WHERE Id=@line";
            var netPrice = (decimal)(await cmd.ExecuteScalarAsync(token))!;
            if (openingUnitCost.HasValue && (product.Stock == 0 || product.CostPriceAmd.HasValue))
                throw RetailException.Conflict("Stock or cost has changed. Refresh the purchase and retry.");
            var previousCost = product.CostPriceAmd ?? openingUnitCost;
            if (product.Stock > 0 && previousCost is null)
                throw RetailException.Conflict("Set the cost of the existing stock before receiving this purchase.");
            var weightedCost = product.Stock == 0 ? netPrice :
                (product.Stock * previousCost!.Value + movement.Quantity * netPrice) / movement.Stock;
            cmd.CommandText = "UPDATE dbo.Products SET CostPriceAmd=@cost WHERE Id=@product";
            BindCost(cmd, decimal.Round(weightedCost, 6, MidpointRounding.AwayFromZero));
            await cmd.ExecuteNonQueryAsync(token);

            cmd.CommandText="INSERT dbo.PurchaseReceipts(MovementId,LineId) VALUES(@movement,@line)";
            AddId(cmd,"@movement",movement.Id);
            await cmd.ExecuteNonQueryAsync(token);
        }
    }
}
