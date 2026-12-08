namespace Retail.Contracts;

public sealed record PrintField(string Key, string Label);
public sealed record PrintModel(string Key, string Label, PrintField[] Fields, string? LabelEn = null, string? LabelRu = null);

public static class PrintModels
{
    public static IReadOnlyList<PrintModel> Views { get; } =
    [
        new("products", "Ապրանքացանկ", [new("Sku", "Կոդ"), new("Name", "Ապրանք"), new("CategoryId", "Կատեգորիա"), new("UnitId", "Չափման միավոր"), new("Stock", "Մնացորդ"), new("UnitPriceAmd", "Վաճառքի գին, ֏"), new("CostPriceAmd", "Ինքնարժեք, ֏"), new("DiscountId", "Զեղչ"), new("Classification", "Դասակարգում")]),
        new("discounts", "Զեղչեր", [new("Name", "Զեղչ")]),
        new("categories", "Կատեգորիաներ", [new("Name", "Անվանում")]),
        new("units", "Չափման միավորներ", [new("Name", "Անվանում")]),
        new("suppliers", "Մատակարարներ", [new("Name", "Մատակարար")]),
        new("purchase-draft", "Նոր գնման պատվեր", [new("ProductId", "Ապրանք"), new("SupplierId", "Մատակարար"), new("Quantity", "Քանակ"), new("UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %"), new("LineTotal", "Տողի գումար")]),
        new("purchase_orders", "Գնման պատվերներ", [new("Number", "Գնման պատվեր"), new("SupplierId", "Մատակարար"), new("ProductId", "Ապրանք"), new("Quantity", "Քանակ"), new("UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %"), new("LineTotal", "Տողի գումար"), new("OrderTotal", "Պատվերի գումար"), new("Received", "Ստացված քանակ"), new("Outstanding", "Սպասվող քանակ")]),
        new("pos-cart", "Վաճառքի զամբյուղ", [new("ProductId", "Ապրանք"), new("Quantity", "Քանակ"), new("UnitPriceAmd", "Միավորի գին"), new("DiscountPercent", "Զեղչ, %"), new("TotalAmd", "Գումար")]),
        new("sales_order_lines", "Վերջին գրանցված վաճառքը", [new("ProductId", "Ապրանք"), new("Quantity", "Քանակ"), new("TotalAmd", "Գումար"), new("SaleId", "Վաճառքի տողի ID")]),
        new("sales_orders", "Վաճառքի կտրոններ", [new("Id", "Կտրոն և ապրանքներ"), new("CreatedAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("CashierEmail", "Վաճառող աշխատակից"), new("Status", "Կարգավիճակ"), new("TotalAmd", "Վաճառքի գումար")]),
        new("stock-lots", "Խմբաքանակներ", [new("Product", "Ապրանք"), new("LotCode", "Խմբաքանակի կոդ"), new("ExpiryDate", "Պիտանելիության ժամկետ"), new("ReceivedQuantity", "Ստացված քանակ"), new("RemainingQuantity", "Մնացորդ"), new("Status", "Կարգավիճակ")]),
        new("stock-lot-sales", "Խմբաքանակի վաճառքներ", [new("OccurredAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("OrderId", "Պատվերի ID"), new("SaleId", "Վաճառքի տողի ID"), new("Quantity", "Վաճառված քանակ"), new("ReturnedQuantity", "Վերադարձված քանակ"), new("NetQuantity", "Զուտ վաճառված քանակ")]),
        new("stock-lot-writeoffs", "Դուրսգրումների պատմություն", [new("OccurredAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("Quantity", "Դուրսգրվող քանակ"), new("Reason", "Պատճառ")]),
        new("returns", "Վերադարձներ", [new("OccurredAtUtc", "Ամսաթիվ և ժամ (ՀՀ)"), new("OrderId", "Պատվերի ID"), new("SaleId", "Վաճառքի տողի ID"), new("ProductId", "Ապրանք"), new("QuantityDelta", "Վերադարձի քանակ"), new("TotalAmd", "Գումար, ֏"), new("RefundPaymentMethod", "Վերադարձի վճարման եղանակ"), new("TestFiscalReference", "Թեստային վերադարձի կտրոն"), new("OriginalTestFiscalReference", "Սկզբնական թեստային կտրոն")]),
        new("accounts", "Օգտատերեր", [new("Email", "Էլ․ հասցե"), new("Role", "Դեր")]),
        new("field-types", "Դաշտերի տեսակներ", [new("Key", "Կոդ"), new("Label", "Անվանում"), new("BaseType", "Հիմքային տեսակ")]),
        new("list-settings", "Ցուցակների կարգավորումներ", [new("Key", "Դաշտ"), new("CanGroup", "Խմբավորել ըստ"), new("CanSort", "Դասավորել ըստ")]),
        new("employee-sales", "Աշխատակիցների վաճառքներ", [new("Employee", "Աշխատակից"), new("ReceiptCount", "Կտրոնների քանակ"), new("SalesAmd", "Վաճառքներ"), new("ReturnsAmd", "Վերադարձներ"), new("NetAmd", "Մաքուր վաճառք")]),
        new("model-fields", "Մոդելի դաշտեր", [new("Key", "Դաշտ"), new("Type", "Տեսակ"), new("Position", "Դիրքը ձևում"), new("ManagerCanUse", "Մենեջերի հասանելիություն"), new("Label", "Անվանում"), new("Nullable", "Կարող է դատարկ լինել")]),
        new("warehouse", "Պահեստի մնացորդներ", [new("Sku", "Կոդ"), new("Name", "Ապրանք"), new("CategoryId", "Կատեգորիա"), new("UnitId", "Չափման միավոր"), new("Stock", "Մնացորդ")]),
        new("inventory-valuation", "Պահեստի գնահատում", [new("StockedProducts", "Առկա ապրանքատեսակներ"), new("KnownCostAmd", "Պահեստի հայտնի ինքնարժեքը"), new("SaleValueAmd", "Վաճառքի ընդհանուր արժեքը ցուցակային գներով"), new("EstimatedGrossProfitAmd", "Սպասվող համախառն շահույթը հայտնի ինքնարժեքով ապրանքներից")]),
    ];
}
