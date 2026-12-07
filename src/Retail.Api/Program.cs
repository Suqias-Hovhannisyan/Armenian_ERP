using Retail.Api;
using Microsoft.AspNetCore.DataProtection;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSerilog((_, loggerConfiguration) => loggerConfiguration
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console());

var connectionString = builder.Configuration.GetConnectionString("Retail")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__Retail before starting the API.");

builder.Services.AddRetailAccounts(connectionString);
builder.Services.AddSingleton(sp => new RetailStore(connectionString, sp.GetRequiredService<IHttpContextAccessor>()));
builder.Services.AddSingleton<RetailStore.CatalogService>();
builder.Services.AddSingleton<RetailStore.InventoryService>();
builder.Services.AddSingleton<RetailStore.SalesService>();
builder.Services.AddSingleton<RetailStore.PurchasingService>();
builder.Services.AddHostedService(sp => new WriteRequestRetentionService(
    connectionString, sp.GetRequiredService<ILogger<WriteRequestRetentionService>>()));

var dataProtectionKeyPath = builder.Configuration["DataProtection:KeyPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeyPath))
{
    Directory.CreateDirectory(dataProtectionKeyPath);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath))
        .SetApplicationName("ArmenianERP");
}
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(new ModelEditorAccess(builder.Configuration));
builder.Services.AddSingleton(new ProductModelEditor(connectionString));

var app = builder.Build();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();
if (app.Environment.IsProduction() && builder.Configuration.GetValue<bool>("EnforceHttps"))
    app.UseHttpsRedirection();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseRouting();
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (RetailException exception)
    {
        await Results.Problem(statusCode: exception.StatusCode, detail: exception.Message).ExecuteAsync(context);
    }
});

app.UseAuthentication();
app.Use(RetailAccounts.AuthorizeOperationalRequest);
app.UseAuthorization();
app.MapRetailAccounts();

app.MapGet("/api/products", async Task<IResult> (
    HttpContext context, RetailStore.CatalogService store, CancellationToken cancellationToken) =>
{
    var products = await store.ListProductsAsync(cancellationToken);
    if (context.Items[typeof(RetailRole)] is RetailRole.Cashier)
        return Results.Ok(products.Select(CashierProduct.From));
    return Results.Ok(products);
});

app.MapGet("/api/products/{id:guid}/stock", async (Guid id, RetailStore.InventoryService store, CancellationToken cancellationToken) =>
    Results.Ok(await store.GetStockAsync(id, cancellationToken)));

app.MapPost("/api/purchase/scanned-products", async (ScannedProductRequest input, RetailStore.CatalogService store, CancellationToken token) =>
{
    if (string.IsNullOrWhiteSpace(input.Barcode)) throw RetailException.Invalid("Barcode is required.");
    var request = new CreateProductRequest(input.RequestId, input.Sku, input.Name, input.UnitPriceAmd,
        CostPriceAmd: input.CostPriceAmd, Identifiers: new ProductCodes(input.Barcode, null, null, null, false));
    return Results.Content(await store.CreateProductAsync(request, token), "application/json", statusCode: 201);
}).WithMetadata(new InventoryManagement());

app.MapPost("/api/products", async (CreateProductRequest request, RetailStore.CatalogService store, HttpContext context, CancellationToken cancellationToken) =>
{
    if (request.Identifiers is not null && context.Items[typeof(RetailRole)] is not RetailRole.Admin)
        throw new RetailException(403, "Administrator access is required to set product identifiers.");
    return Results.Content(await store.CreateProductAsync(request, cancellationToken), "application/json", statusCode: 201);
})
    .WithMetadata(new InventoryManagement());

app.MapPut("/api/products/{id:guid}", async (Guid id, CreateProductRequest request, RetailStore.CatalogService store, HttpContext context, CancellationToken token) =>
{
    if (request.Identifiers is not null && context.Items[typeof(RetailRole)] is not RetailRole.Admin)
        throw new RetailException(403, "Administrator access is required to set product identifiers.");
    return Results.Content(await store.UpdateProductAsync(id, request, token), "application/json");
}).WithMetadata(new InventoryManagement());

app.MapPost("/api/products/import", async (RetailStore.CatalogService.ProductImport request, RetailStore.CatalogService store, HttpContext context, CancellationToken token) =>
    Results.Content(await store.ImportProductsAsync(request, context.Items[typeof(RetailRole)] is RetailRole.Admin, token), "application/json"))
    .WithMetadata(new InventoryManagement());

app.MapPost("/api/receipts", async (StockRequest request, RetailStore.InventoryService store, CancellationToken cancellationToken) =>
    Results.Content(await store.ReceiveAsync(request, cancellationToken), "application/json", statusCode: 201))
    .WithMetadata(new InventoryManagement());

app.MapPost("/api/sales", async (HttpContext context, StockRequest request, RetailStore.SalesService store, CancellationToken cancellationToken) =>
    Results.Content(await store.SellAsync(request, AccountInfo.Current(context), cancellationToken), "application/json", statusCode: 201));

app.MapGet("/api/pos/test-terminal", () => new { Enabled = app.Configuration.GetValue<bool>("Pos:EnableTestTerminal") });
app.MapPost("/api/sales/cart", async (HttpContext context, CartRequest request, RetailStore.SalesService store, CancellationToken cancellationToken) =>
{
    if (request.TestCardOutcome is not null)
    {
        if (!app.Configuration.GetValue<bool>("Pos:EnableTestTerminal"))
            throw new RetailException(403, "The test terminal is disabled.");
        if (request.TestCardOutcome is not ("approved" or "declined" or "timeout"))
            throw RetailException.Invalid("Invalid test terminal outcome.");
        if (request.TestCardOutcome == "declined")
            throw RetailException.Conflict("Test terminal: card payment declined.");
    }

    var newSale = false;
    var receipt = await store.CheckoutAsync(request, AccountInfo.Current(context), cancellationToken, () => newSale = true,
        simulateFiscal: app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Pos:EnableTestFiscal"));
    if (newSale && request.TestCardOutcome == "timeout")
        return Results.Problem("Test terminal: confirmation interrupted. Retry the same checkout.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    return Results.Content(receipt, "application/json", statusCode: 201);
});

app.MapPost("/api/sales/{id:guid}/returns", async (HttpContext context, Guid id, ReturnRequest request, RetailStore.SalesService store, CancellationToken cancellationToken) =>
    Results.Content(await store.ReturnAsync(id, request, cancellationToken, actor: AccountInfo.Current(context)), "application/json", statusCode: 201));

app.MapPost("/api/sales/orders/{orderId:guid}/lines/{id:guid}/returns", async (HttpContext context, Guid orderId, Guid id, ReturnRequest request, RetailStore.SalesService store, CancellationToken token) =>
    Results.Content(await store.ReturnAsync(id, request, token, orderId, AccountInfo.Current(context)), "application/json", statusCode: 201));

RetailStore.PurchasingService.MapPurchase(app);
RetailStore.MapSupplierPayables(app);
RetailStore.MapDiscounts(app);
app.MapCatalogView(connectionString);
app.MapListViews(connectionString);
app.MapSalesHistory(connectionString);
app.MapManagementReports(connectionString);
app.MapBusinessAssistant(connectionString);
RetailStore.MapStockLots(app);
RetailStore.MapProductPackaging(app);
RetailStore.MapPosRegisters(app);
app.MapPost("/api/inventory/adjustments", async (StockAdjustmentRequest request, RetailStore.InventoryService store, CancellationToken token) =>
    Results.Content(await store.AdjustAsync(request, token), "application/json", statusCode: 201))
    .WithMetadata(new InventoryManagement());
app.MapBuiltInModels(connectionString);
app.MapModelSchemaRevision(connectionString);
app.MapPrintSettings(connectionString);
app.MapModelEditor();
app.MapFieldTypes(connectionString);
CatalogModels.MapEndpoints(app, connectionString);
ProductIdentifiers.MapEndpoints(app, connectionString);
ProductClassifications.MapEndpoints(app, connectionString);

app.Run();

public partial class Program { }
