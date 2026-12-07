namespace Retail.Contracts;

public sealed record ListViewField(string Key, string Label);
public sealed record ListViewDefinition(string Key, string Label, ListViewField[] Fields, string? LabelEn = null, string? LabelRu = null);
public sealed record ListViewRule(string Key, bool CanGroup, bool CanSort);

public static class ListViews
{
    public const string CustomPrefix = "custom-";
    public static IReadOnlyList<ListViewDefinition> BuiltIn { get; } =
    [
        new("warehouse", "Պահեստի մնացորդներ", [new("Item.Sku", "Կոդ"), new("Item.Name", "Ապրանք"), new("Item.Stock", "Մնացորդ"), new("Item.UnitName", "Չափման միավոր"), new("Item.CategoryName", "Կատեգորիա")]),
        new("categories", "Կատեգորիաներ", [new("Name", "Անվանում")]),
        new("units", "Չափման միավորներ", [new("Name", "Անվանում"), new("Code", "Կոդ")]),
        new("discounts", "Զեղչեր", [new("Name", "Անվանում"), new("Percent", "Զեղչ, %")]),
        new("suppliers", "Մատակարարներ", [new("Name", "Մատակարար")]),
        new("purchase-orders", "Գնման պատվերներ", [new("Number", "Գնման պատվեր"), new("Supplier", "Մատակարար"), new("Product", "Ապրանք"), new("Quantity", "Քանակ"), new("UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %"), new("Received", "Ստացված քանակ"), new("UnitName", "Չափման միավոր")]),
        new("purchase-draft", "Գնման պատվերի տողեր", [new("Quantity", "Քանակ"), new("UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %")]),
        new("sales", "Վաճառքներ", [new("CreatedAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("Status", "Կարգավիճակ"), new("CashierEmail", "Վաճառող աշխատակից"), new("TotalAmd", "Վաճառքի գումար")]),
        new("returns", "Վերադարձներ", [new("CreatedAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("OrderId", "Պատվերի ID"), new("Name", "Ապրանք"), new("Sku", "Կոդ"), new("Quantity", "Վերադարձի քանակ"), new("TotalAmd", "Գումար, ֏"), new("Unit", "Չափման միավոր")]),
        new("accounts", "Հաշիվներ", [new("Email", "Էլ․ հասցե"), new("Role", "Դեր")]),
        new("model-fields", "Մոդելի դաշտեր", [new("Label", "Դաշտ"), new("Type", "Տեսակ"), new("Position", "Դիրք")]),
        new("pos-cart", "Զամբյուղ", [new("Product.Name", "Ապրանք"), new("Quantity", "Քանակ"), new("Product.UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %"), new("Total", "Գումար, ֏")]),
        new("pos-receipt", "Կտրոնի տողեր", [new("Quantity", "Քանակ"), new("TotalAmd", "Գումար, ֏")]),
    ];

    public const string CustomValuePrefix = "Values.";

    public static ListViewDefinition Custom(string key, string label, IEnumerable<ListViewField>? fields = null) =>
        new(CustomPrefix + key, label, [new("Name", "Անվանում"), .. (fields ?? [])]);
}
