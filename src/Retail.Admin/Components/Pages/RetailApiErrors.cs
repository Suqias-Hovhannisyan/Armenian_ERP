using System.Text.Json;

namespace Retail.Admin.Components.Pages;

internal static class RetailApiErrors
{
    public static async Task<string?> DetailAsync(HttpResponseMessage response)
    {
        if ((int)response.StatusCode is < 400 or >= 500 ||
            response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            return null;

        try
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            return problem.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                ? LocalizedDetail(detail.GetString())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? LocalizedDetail(string? detail) => detail switch
    {
        "A non-empty requestId is required." => T("Պահանջվում է հարցման ոչ դատարկ ID։"),
        "A unit was scanned more than once in this cart." => T("Միավորը մեկից ավելի անգամ է սկանավորվել այս զամբյուղում։"),
        "A unit was scanned more than once in this document." => T("Միավորը մեկից ավելի անգամ է սկանավորվել այս փաստաթղթում։"),
        "A valid GTIN is required for marked products." => T("Դրոշմավորված ապրանքների համար անհրաժեշտ է վավեր GTIN։"),
        "Administrator access is required to update product identifiers." => T("Ապրանքի նույնացուցիչները փոխելու համար անհրաժեշտ է ադմինիստրատորի իրավունք։"),
        "Another product already uses this barcode or GTIN." => T("Այդ շտրիխկոդը կամ GTIN-ն արդեն օգտագործվում է այլ ապրանքի համար։"),
        "Barcode is required." => T("Մուտքագրիր շտրիխկոդը։"),
        "Barcode not found." => T("Շտրիխկոդը չի գտնվել։"),
        "Each line must specify a distinct product." => T("Յուրաքանչյուր տողում պետք է լինի առանձին ապրանք։"),
        "Enable marking only after reconciling existing stock to zero." => T("Դրոշմավորումը միացրու առկա մնացորդը զրոյացնելուց հետո։"),
        "Enter the ten digits of the commodity code." => T("Մուտքագրիր ԱՏԳ ԱԱ ծածկագրի տասը նիշերը։"),
        "Insufficient stock for this sale." => T("Այս վաճառքի համար պահեստի մնացորդը բավարար չէ։"),
        "Invalid GTIN or check digit." => T("GTIN-ը կամ ստուգիչ նիշը սխալ է։"),
        "Invalid serial or group separator in the scanned marking code." => T("Սկանավորված դրոշմավորման կոդի սերիական համարը կամ բաժանիչը սխալ է։"),
        "Inventory is busy. Retry the profile update." => T("Պահեստի տվյալները զբաղված են։ Կրկին փորձիր պահպանել տվյալները։"),
        "Product not found." => T("Ապրանքը չի գտնվել։"),
        "Product was not found." => T("Նշված ապրանքը չի գտնվել։"),
        "Provide a SKU of 1–64 characters and a product name of 1–200 characters." => T("Մուտքագրիր 1–64 նիշից բաղկացած SKU և 1–200 նիշից բաղկացած ապրանքի անվանում։"),
        "Provide a name of 1–100 characters." => T("Մուտքագրիր 1–100 նիշից բաղկացած անվանում։"),
        "Provide between 1 and 500 cart lines." => T("Զամբյուղում պետք է լինի 1–500 տող։"),
        "Quantity must be positive, at most 1,000,000, with up to three decimal places." => T("Քանակը պետք է լինի դրական, առավելագույնը՝ 1 000 000 և մինչև երեք տասնորդական նիշով։"),
        "Sale was not found." => T("Վաճառքը չի գտնվել։"),
        "Scan a GS1 Data Matrix with AI 01 (GTIN) followed by AI 21 (serial)." => T("Սկանավորիր GS1 Data Matrix-ը, որտեղ AI 01-ից (GTIN) հետո նշված է AI 21-ը (սերիական համար)։"),
        "Scan one matching product marking code for each whole unit." => T("Յուրաքանչյուր ամբողջ միավորի համար սկանավորիր ապրանքին համապատասխանող մեկ դրոշմավորման կոդ։"),
        "The SKU is already in use." => T("Այդ SKU-ն արդեն օգտագործվում է։"),
        "The inventory writer is busy. Retry with the same requestId." => T("Պահեստային գրանցումն ընթացքի մեջ է։ Կրկին փորձիր նույն հարցման ID-ով։"),
        "The marking mode and GTIN are fixed after units have been received." => T("Միավորների ընդունումից հետո GTIN-ն ու դրոշմավորման ռեժիմը ֆիքսվում են։"),
        "The requested quantity exceeds the remaining returnable quantity." => T("Նշված քանակը գերազանցում է վերադարձման ենթակա մնացորդը։"),
        "This change would exceed the maximum supported stock." => T("Փոփոխությունը կգերազանցի պահեստի թույլատրելի առավելագույն մնացորդը։"),
        "This name or code is already in use." => T("Այս անվանումը կամ կոդն արդեն օգտագործվում է։"),
        "This product is not configured for unit marking." => T("Այս ապրանքի համար միավորային դրոշմավորումը միացված չէ։"),
        "This requestId was already used with different data." => T("Այս հարցման ID-ն արդեն օգտագործվել է այլ տվյալներով։"),
        "Unit already received, unavailable for sale, or not sold on this sale." => T("Միավորը նախկինում ընդունվել է, հասանելի չէ վաճառքի կամ վաճառվել է այլ կտրոնով։"),
        "Unit price must be a positive whole AMD amount up to 1,000,000,000." => T("Միավորի գինը պետք է լինի դրական ամբողջ թիվ՝ առավելագույնը 1 000 000 000 դրամ։"),
        "Unknown unit or category." => T("Նշված չափման միավորը կամ կատեգորիան անհայտ է։"),
        "Unmarked sales are still returnable. Use a new product for marked stock." => T("Առանց դրոշմավորման վաճառված միավորները դեռ ենթակա են վերադարձի։ Դրոշմավորված մնացորդի համար ստեղծիր նոր ապրանք։"),
        "Use 1–16 letters, digits, hyphens or underscores for the unit code." => T("Չափման միավորի կոդում օգտագործիր 1–16 տառ, թիվ, գծիկ կամ ընդգծման նշան։"),
        "Use 1–64 barcode letters, digits, hyphens, underscores or periods." => T("Շտրիխկոդում օգտագործիր 1–64 տառ, թիվ, գծիկ, ընդգծման նշան կամ կետ։"),
        "Use an 8-, 12-, 13- or 14-digit GTIN." => T("Մուտքագրիր 8, 12, 13 կամ 14 նիշանոց GTIN։"),
        _ => detail
    };
}
