using System.Net.Http.Json;

namespace Retail.Admin.Components.Pages;

public partial class Home
{
    private const string ViewFieldsPath = "/api/catalog/view-fields";
    private sealed class ViewField
    {
        public string Key { get; set; } = "";
        public bool CanGroup { get; set; }
        public bool CanSort { get; set; }
    }
    private ViewField[] viewFields = [];
    private string groupKey = "", sortKey = "";
    private bool descending;

    private static string FieldLabel(string key) => T(key switch
    {
        "sku" => "Կոդ", "name" => "Ապրանք", "category" => "Կատեգորիա", "unit" => "Չափման միավոր",
        "price" => "Վաճառքի գին, ֏", "cost" => "Ինքնարժեք, ֏", "stock" => "Մնացորդ",
        "discount" => "Զեղչ", "discountPercent" => "Զեղչ, %", "atg" => "ԱՏԳ ԱԱ ծածկագիր (10 նիշ)",
        "barcode" => "Վաճառքի շտրիխկոդ", "gtin" => "GTIN", "dataMatrix" => "Data Matrix նմուշ",
        "marked" => "Պահանջել յուրաքանչյուր միավորի Data Matrix", _ => key
    });

    private static IComparable? FieldValue(Product p, string key) => key switch
    {
        "sku" => p.Sku, "name" => p.Name, "category" => p.CategoryName, "unit" => UnitLabel(p.UnitCode, p.UnitName),
        "price" => p.UnitPriceAmd, "cost" => p.CostPriceAmd, "stock" => p.Stock, "discount" => p.DiscountName,
        "discountPercent" => p.DiscountPercent, "atg" => p.AtgCode, "barcode" => p.Barcode,
        "gtin" => p.Gtin, "dataMatrix" => p.DataMatrix, "marked" => p.RequiresMarking, _ => null
    };

    private IEnumerable<IGrouping<IComparable?, Product>> GroupProducts(Product[] rows)
    {
        IEnumerable<Product> sorted = rows;
        if (sortKey.Length > 0)
            sorted = (descending ? rows.OrderByDescending(p => FieldValue(p, sortKey)) : rows.OrderBy(p => FieldValue(p, sortKey)))
                .ThenBy(p => p.Sku).ThenBy(p => p.Id);
        return sorted.GroupBy(p => FieldValue(p, groupKey)).OrderBy(g => g.Key);
    }

    private async Task LoadViewFieldsAsync()
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        viewFields = await client.GetFromJsonAsync<ViewField[]>(ViewFieldsPath) ?? [];
        if (!viewFields.Any(f => f.CanGroup && f.Key == groupKey)) groupKey = "";
        if (!viewFields.Any(f => f.CanSort && f.Key == sortKey)) sortKey = "";
    }

    private Task SaveViewFieldsAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PutAsJsonAsync(ViewFieldsPath, viewFields);
        await EnsureSuccessAsync(response);
        message = T("Պահպանվել է։");
    });
}
