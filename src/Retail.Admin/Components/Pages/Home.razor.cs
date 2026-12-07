using System.Net.Http.Json;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;

namespace Retail.Admin.Components.Pages;

public partial class Home
{
    [Parameter, EditorRequired] public string SessionId { get; set; } = "";
    [Parameter] public bool CanManageStock { get; set; }
    [Parameter, EditorRequired] public string Section { get; set; } = "products";
    private Product[]? products;
    private readonly HashSet<Guid> selectedIds = [];
    private Guid? bulkDiscountId;

    private void ClearSelection()
    {
        selectedIds.Clear();
        bulkDiscountId = null;
    }

    private void SelectProducts(Product[] rows, bool selected)
    {
        var ids = rows.Select(p => p.Id);
        if (selected) selectedIds.UnionWith(ids);
        else selectedIds.ExceptWith(ids);
        if (selectedIds.Count == 0) bulkDiscountId = null;
    }

    private Task ApplyBulkDiscountAsync() => RunAsync(async () =>
    {
        if (!CanManageStock || bulkDiscountId is not Guid id || selectedIds.Count == 0) return;
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PutAsJsonAsync("/api/products/discount", new { productIds = selectedIds.ToArray(), discountId = id });
        await EnsureSuccessAsync(response);
        message = T("Զեղչը կիրառվեց {0} ապրանքի համար։", selectedIds.Count);
        ClearSelection();
        await LoadProductsAsync();
    });
    private CatalogOptions? options;
    private const string DiscountsPath = "/api/catalog/discounts";
    private sealed record Discount(Guid Id, string Name, decimal Percent)
    {
        public string Label => $"{Name} ({Percent:0.##}%)";
    }
    private Discount[]? discounts;
    private Guid? discountId, editingDiscount;
    private string discountName = "";
    private decimal discountPercent;
    private int selectionVersion;
    private Guid? categoryId;
    private Guid? unitId;
    private bool editLoaded;
    private string categoryName = "", unitCode = "", unitName = "";

    private bool busy;
    private string? message;
    private string? error;
    private string sku = "";
    private string productName = "";
    [Parameter] public Guid? ProductId { get; set; }
    [Parameter] public bool CanSetIdentifiers { get; set; }
    private Guid? createdProductId;
    private Guid? FormProductId => createdProductId ?? ProductId;
    private decimal? costPrice;
    private string newBarcode = "", newAtg = "", newGtin = "", newMatrix = "";
    private bool newMarked;
    private long price = 1;
    private string selectedProduct = "";
    private decimal quantity = 1;
    [Parameter] public Guid ReturnOrderId { get; set; }
    [Parameter] public Guid ReturnLineId { get; set; }
    [Parameter] public decimal Remaining { get; set; }
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    private decimal returnQuantity = 1;
    private string scanBarcode = "";
    private bool requiresMarking;
    private string movementCodes = "";
    private string returnCodes = "", returnReason = "", refundPaymentMethod = "";
    private readonly Dictionary<object, Guid> pendingRequests = new();

    protected override Task OnInitializedAsync()
    {
        if (Section == "returnLine")
        {
            returnQuantity = Math.Min(1m, Remaining);
            return Task.CompletedTask;
        }
        return !CanManageStock && Section is ("new" or "categories" or "units") ? Task.CompletedTask : RefreshAsync();
    }

    private Task RefreshAsync() => RunAsync(async () =>
    {
        if (Section == "products") await LoadViewFieldsAsync();
        if (CanManageStock && Section is ("new" or "products" or "discounts"))
        {
            using var client = await Sessions.CreateClientAsync(SessionId);
            discounts = await client.GetFromJsonAsync<Discount[]>(DiscountsPath) ?? [];
        }
        if (Section is "products" or "warehouse") await LoadProductsAsync();
        if (CanManageStock && Section is ("new" or "products" or "categories" or "units"))
        {
            using var client = await Sessions.CreateClientAsync(SessionId);
            options = await client.GetFromJsonAsync<CatalogOptions>("/api/catalog/classifications");
            if (Section == "new" && ProductId is Guid id)
            {
                await LoadProductsAsync();
                var item = products?.FirstOrDefault(p => p.Id == id) ?? throw new HttpRequestException(null, null, System.Net.HttpStatusCode.NotFound);
                sku = item.Sku;
                productName = item.Name;
                price = (long)item.UnitPriceAmd;
                costPrice = item.CostPriceAmd;
                discountId = item.DiscountId;
                categoryId = item.CategoryId;
                unitId = item.UnitCode == "UNIT" ? null : item.UnitId;
                newBarcode = item.Barcode ?? "";
                newAtg = item.AtgCode ?? "";
                newGtin = item.Gtin ?? "";
                newMatrix = item.DataMatrix ?? "";
                newMarked = item.RequiresMarking;
                editLoaded = true;
            }
        }
    });

    private const string ProductPath = "/api/products";
    private const string CategoryPath = "/api/catalog/categories";
    private const string UnitPath = "/api/catalog/units";

    private Task DeleteItemAsync(string path, Guid id, string name) => RunAsync(async () =>
    {
        if (!await Js.InvokeAsync<bool>("confirm", T("Ջնջե՞լ «{0}»-ը։", name))) return;
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.DeleteAsync($"{path}/{id}");
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            throw new RetailValidationException(T("Ջնջել հնարավոր չէ․ գրառումն օգտագործվում է։"));
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound) await EnsureSuccessAsync(response);
        if (path == ProductPath)
        {
            selectedIds.Remove(id);
            if (selectedIds.Count == 0) bulkDiscountId = null;
            products = products?.Where(p => p.Id != id).ToArray();
        }
        else if (path == DiscountsPath)
        {
            discounts = discounts?.Where(d => d.Id != id).ToArray();
            if (editingDiscount == id) EditDiscount(null);
        }
        else if (path == CategoryPath && options is not null)
        {
            options = options with { Categories = options.Categories.Where(c => c.Id != id).ToArray() };
            if (categoryId == id) categoryId = null;
        }
        else if (path == UnitPath && options is not null)
        {
            options = options with { Units = options.Units.Where(u => u.Id != id).ToArray() };
            if (unitId == id) unitId = null;
        }
        message = T("«{0}»-ը ջնջված է։", name);
    });

    private void EditDiscount(Discount? item)
    {
        editingDiscount = item?.Id;
        discountName = item?.Name ?? "";
        discountPercent = item?.Percent ?? 0;
    }

    private Task SaveDiscountAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        var input = new { name = discountName.Trim(), percent = discountPercent };
        using var response = editingDiscount is Guid id
            ? await client.PutAsJsonAsync($"{DiscountsPath}/{id}", input)
            : await client.PostAsJsonAsync(DiscountsPath, input);
        await EnsureSuccessAsync(response);
        var saved = await response.Content.ReadFromJsonAsync<Discount>() ?? throw new System.Text.Json.JsonException();
        discounts = (discounts ?? []).Where(d => d.Id != saved.Id).Append(saved).OrderBy(d => d.Name).ToArray();
        EditDiscount(null);
        message = T("Պահպանվել է։");
    });

    private Task AssignDiscountAsync(Product item, string? value) => RunAsync(async () =>
    {
        selectionVersion++;
        var selected = discounts?.FirstOrDefault(d => d.Id.ToString() == value);
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PutAsJsonAsync($"{ProductPath}/{item.Id}/discount", new { id = selected?.Id });
        await EnsureSuccessAsync(response);
        products![Array.IndexOf(products!, item)] = item with { DiscountId = selected?.Id, DiscountName = selected?.Name, DiscountPercent = selected?.Percent ?? 0 };
        message = T("Պահպանվել է։");
    });

    private Task AddCategoryAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PostAsJsonAsync("/api/catalog/categories", new { name = categoryName.Trim() });
        await EnsureSuccessAsync(response);
        var added = await response.Content.ReadFromJsonAsync<Category>() ?? throw new System.Text.Json.JsonException();
        options = options! with { Categories = [..options.Categories, added] };
        categoryId = added.Id;
        categoryName = "";
        message = T("Կատեգորիան ավելացվել է։");
    });

    private Task AddUnitAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PostAsJsonAsync("/api/catalog/units", new { name = unitName.Trim(), code = unitCode.Trim() });
        await EnsureSuccessAsync(response);
        var added = await response.Content.ReadFromJsonAsync<Unit>() ?? throw new System.Text.Json.JsonException();
        options = options! with { Units = [..options.Units, added] };
        unitId = added.Id;
        unitName = unitCode = "";
        message = T("Չափման միավորն ավելացվել է։");
    });

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await RetailApiErrors.DetailAsync(response);
        if (detail is not null) throw new RetailValidationException(detail);
        response.EnsureSuccessStatusCode();
    }

    private static string UnitLabel(string? code, string? name) => code switch
    {
        "UNIT" => T("Հատ"), "KG" => T("Կիլոգրամ"), "L" => T("Լիտր"), _ => name ?? ""
    };

    private async Task LoadProductsAsync()
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        products = await client.GetFromJsonAsync<Product[]>("/api/products") ?? [];
        selectedIds.IntersectWith(products.Select(p => p.Id));
        if (selectedIds.Count == 0) bulkDiscountId = null;
    }

    private Task SaveProductAsync() => RunAsync(async () =>
    {
        var identifiers = CanSetIdentifiers && (ProductId.HasValue || newMarked || new[] { newBarcode, newAtg, newGtin, newMatrix }.Any(v => !string.IsNullOrWhiteSpace(v)))
            ? new { barcode = newBarcode, gtin = newGtin, atgCode = newAtg, dataMatrix = newMatrix, requiresMarking = newMarked } : null;
        var payload = new { identifiers, discount = new { id = discountId }, costPriceAmd = costPrice, sku = sku.Trim(), name = productName.Trim(), unitPriceAmd = price, categoryId, unitId };
        if (ProductId is Guid id)
        {
            if (!editLoaded) return;
            using var client = await Sessions.CreateClientAsync(SessionId);
            using var response = await client.PutAsJsonAsync($"/api/products/{id}", new { requestId = Guid.NewGuid(),
                payload.sku, payload.name, payload.unitPriceAmd, payload.categoryId, payload.unitId, payload.costPriceAmd, payload.identifiers, payload.discount });
            await EnsureSuccessAsync(response);
            message = T("Պահպանվել է։");
            return;
        }
        var created = await PostAsync<Product>("/api/products", payload, requestId =>
            new { requestId, payload.sku, payload.name, payload.unitPriceAmd, payload.categoryId, payload.unitId, payload.costPriceAmd, payload.identifiers, payload.discount });
        createdProductId = created.Id;
        newBarcode = newGtin = newAtg = newMatrix = "";
        newMarked = false;
        costPrice = null;
        discountId = null;
        sku = "";
        productName = "";
        price = 1;
        message = T("Ապրանքն ավելացվել է։");
    });

    private Task ProductChangedAsync() => RunAsync(LoadMarkingSettingAsync);

    private async Task LoadMarkingSettingAsync()
    {
        requiresMarking = false;
        ClearMovementScans();
        if (!Guid.TryParse(selectedProduct, out var id))
            return;
        try
        {
            using var client = await Sessions.CreateClientAsync(SessionId);
            var profile = await client.GetFromJsonAsync<MarkingSetting>($"/api/products/{id}/identifiers");
            requiresMarking = profile?.RequiresMarking ?? throw new System.Text.Json.JsonException();
        }
        catch
        {
            selectedProduct = "";
            throw;
        }
    }

    private Task FindBarcodeAsync() => RunAsync(async () =>
    {
        selectedProduct = "";
        ClearMovementScans();
        requiresMarking = false;
        using var client = await Sessions.CreateClientAsync(SessionId);
        var code = Uri.EscapeDataString(scanBarcode.Trim());
        var product = await client.GetFromJsonAsync<Product>($"/api/products/by-barcode/{code}");
        if (product is null)
            throw new System.Text.Json.JsonException();
        if (products?.Any(item => item.Id == product.Id) != true)
            await LoadProductsAsync();
        selectedProduct = product.Id.ToString();
        await LoadMarkingSettingAsync();
        scanBarcode = "";
        message = T("Ընտրվել է «{0}» ապրանքը։", product.Name);
    });

    private void ClearMovementScans() => movementCodes = "";


    private static string[] ParseScans(string input) =>
        input.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private Task PostMovementAsync() => RunAsync(async () =>
    {
        if (!Guid.TryParse(selectedProduct, out var productId))
        {
            error = T("Ընտրիր ապրանքը։");
            return;
        }

        var markingCodes = ParseScans(movementCodes);
        var payload = new { productId, quantity, movementCodes };
        var result = await PostAsync<Operation>("/api/receipts", payload, requestId =>
            new { requestId, productId, payload.quantity, markingCodes });
        ClearMovementScans();
        message = T("Մուտքը գրանցվել է։ Մնացորդը՝ {0:0.###}։", result.Stock);
        await RefreshAfterPostingAsync();
    });

    private Task PostReturnAsync() => RunAsync(async () =>
    {
        if (returnQuantity <= 0 || returnQuantity > Remaining) throw new RetailValidationException(T("Ստուգիր վերադարձի քանակը։"));

        if (refundPaymentMethod is not ("cash" or "card")) throw new RetailValidationException(T("Ընտրիր վերադարձի վճարման եղանակը։"));
        var markingCodes = ParseScans(returnCodes);
        var payload = new { ReturnOrderId, ReturnLineId, quantity = returnQuantity, returnCodes, returnReason, refundPaymentMethod };
        await PostAsync<Operation>($"/api/sales/orders/{ReturnOrderId}/lines/{ReturnLineId}/returns", payload, requestId =>
            new { requestId, payload.quantity, markingCodes, reason = payload.returnReason, payload.refundPaymentMethod });
        Navigation.NavigateTo("/returns", forceLoad: true);
    });

    private async Task RefreshAfterPostingAsync()
    {
        try
        {
            await LoadProductsAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            error = T("Գործողությունը գրանցվել է։ Ապրանքացանկը չթարմացվեց։ Սեղմիր «Թարմացնել»՝ նոր մնացորդը տեսնելու համար։");
        }
    }

    private async Task<T> PostAsync<T>(string path, object payload, Func<Guid, object> createBody)
    {
        if (!pendingRequests.TryGetValue(payload, out var requestId))
        {
            requestId = Guid.NewGuid();
            pendingRequests.Add(payload, requestId);
        }

        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PostAsJsonAsync(path, createBody(requestId));
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode is >= 400 and < 500)
            {
                pendingRequests.Remove(payload);
            }
            var detail = await RetailApiErrors.DetailAsync(response);
            if (detail is not null)
                throw new RetailValidationException(detail);
            throw new HttpRequestException(null, null, response.StatusCode);
        }
        var result = await response.Content.ReadFromJsonAsync<T>();
        if (result is null)
        {
            throw new HttpRequestException("The API returned an empty response.");
        }

        pendingRequests.Remove(payload);
        return result;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy)
        {
            return;
        }
        busy = true;
        error = null;
        message = null;
        try
        {
            await action();
        }
        catch (RetailValidationException ex)
        {
            error = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            error = ex.StatusCode switch
            {
                System.Net.HttpStatusCode.BadRequest => T("Ստուգիր մուտքագրված տվյալները։"),
                System.Net.HttpStatusCode.NotFound => T("Ապրանքը կամ վաճառքը չի գտնվել։"),
                System.Net.HttpStatusCode.Conflict => T("Գործողությունը չի կատարվել։ Ստուգիր մնացորդը կամ վերադարձի քանակը։"),
                _ => T("Սերվերից հաստատում չի ստացվել։ Ստուգիր կապը և կրկին փորձիր։")
            };
        }
        catch (TaskCanceledException)
        {
            error = T("Սերվերը ժամանակին չպատասխանեց։ Կրկին փորձիր։");
        }
        catch (System.Text.Json.JsonException)
        {
            error = T("Սերվերից ստացվել է անսպասելի պատասխան։");
        }
        finally
        {
            busy = false;
        }
    }

    private sealed record MarkingSetting(bool RequiresMarking);
    private sealed class RetailValidationException(string message) : Exception(message);
    private sealed record Category(Guid Id, string Name);
    private sealed record Unit(Guid Id, string Name, string Code);
    private sealed record CatalogOptions(Category[] Categories, Unit[] Units);
    private sealed record Product(Guid Id, string Sku, string Name, decimal UnitPriceAmd, decimal Stock,
        Guid? CategoryId, string? CategoryName, Guid? UnitId, string? UnitName, string? UnitCode,
        string? Barcode, string? DataMatrix, string? AtgCode, string? Gtin, bool RequiresMarking, decimal? CostPriceAmd, Guid? DiscountId = null, string? DiscountName = null, decimal DiscountPercent = 0);
    private sealed record Operation(Guid Id, Guid ProductId, decimal Quantity, decimal Stock, decimal? TotalAmd);
}
