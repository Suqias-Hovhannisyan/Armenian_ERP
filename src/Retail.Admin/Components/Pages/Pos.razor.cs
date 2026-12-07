using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Retail.Contracts;
using Product = Retail.Contracts.CashierProduct;

namespace Retail.Admin.Components.Pages;

public partial class Pos
{
    [Parameter, EditorRequired] public string SessionId { get; set; } = "";
    [Inject] private EditorSessions Sessions { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;
    private Product[] products = [];
    private ProductPackage[] packages = [];
    private readonly List<CartLine> cart = [];
    private ElementReference scanInput;
    private string selectedId = "", scan = "", codes = "";
    private decimal quantity = 1;
    private Profile? profile;
    private Receipt? receipt;
    private Dictionary<Guid, string> receiptNames = [];
    private ElementReference receiptPrintContent;
    private bool printAfterRender, printing;
    private string? printError;
    private string? error, notice;
    private string manualDiscountReason = "";
    private Guid? pendingId;
    private bool testTerminal;
    [Microsoft.AspNetCore.Components.Inject] private Microsoft.Extensions.Configuration.IConfiguration Configuration { get; set; } = default!;
    private string? pendingRegister;
    private string paymentMethod = "cash";
    private string testCardOutcome = "";
    private bool busy;
    private bool Locked => busy || pendingId.HasValue;

    protected override Task OnInitializedAsync() => RunAsync(async client =>
    {
        products = await client.GetFromJsonAsync<Product[]>("/api/products") ?? [];
        packages = await client.GetFromJsonAsync<ProductPackage[]>("/api/products/packages") ?? [];
        using var response = await client.GetAsync("/api/pos/test-terminal");
        if (response.IsSuccessStatusCode)
            testTerminal = (await response.Content.ReadFromJsonAsync<TestTerminal>())?.Enabled == true;
    });

    private static string ReceiptUnit(Retail.Contracts.SaleLinePricing pricing) => pricing.UnitCode switch
    {
        "KG" => T("կգ"), "L" => T("լ"), "UNIT" => T("հատ"), _ => pricing.UnitName
    };

    private string ProductName(Guid id) =>
        products.FirstOrDefault(item => item.Id == id)?.Name ?? id.ToString();

    private Task SelectAsync()
    {
        profile = null;
        codes = "";
        quantity = 1;
        if (!Guid.TryParse(selectedId, out var id)) return Task.CompletedTask;
        return RunAsync(async client => profile = await GetProfileAsync(client, id));
    }

    private static async Task<Profile> GetProfileAsync(HttpClient client, Guid id) =>
        await client.GetFromJsonAsync<Profile>($"/api/products/{id}/identifiers") ?? throw new JsonException();

    private Task ScanAsync() => RunAsync(async client =>
    {
        if (pendingId.HasValue) return;
        var raw = scan.TrimEnd('\r', '\n');
        var payload = StripScannerPrefix(raw);
        bool isMark = raw.StartsWith("]d2", StringComparison.Ordinal) ||
            (payload.Length >= 19 && payload.StartsWith("01", StringComparison.Ordinal) &&
            payload.AsSpan(16, 2).SequenceEqual("21") && payload.AsSpan(2, 14).ContainsAnyExceptInRange('0', '9') == false);
        if (isMark && payload.Length < 19)
            throw new PosError(T("Ստուգիր Data Matrix կոդը և կրկին սկանավորիր։"));
        var lookup = isMark ? payload.Substring(2, 14) : raw.Trim();
        if (lookup.Length == 0) throw new PosError(T("Մուտքագրիր ապրանքի շտրիխկոդը։"));
        var package = isMark ? null : packages.FirstOrDefault(item => string.Equals(PackageKey(item.Barcode), PackageKey(lookup), StringComparison.OrdinalIgnoreCase));
        Product product;
        if (package is not null)
            product = products.FirstOrDefault(item => item.Id == package.ProductId)
                ?? throw new PosError(T("Թարմացրու ապրանքացանկը։"));
        else
            product = await client.GetFromJsonAsync<Product>($"/api/products/by-barcode/{Uri.EscapeDataString(lookup)}")
                ?? throw new JsonException();
        var setting = await GetProfileAsync(client, product.Id);
        if (setting.RequiresMarking && !isMark)
        {
            if (!products.Any(item => item.Id == product.Id)) products = [.. products, product];
            selectedId = product.Id.ToString();
            profile = setting;
            codes = "";
            quantity = 1;
            notice = T("Սկանավորիր յուրաքանչյուր միավորի Data Matrix կոդը։");
        }
        else
        {
            Add(product, setting, package?.UnitsPerPackage ?? 1, isMark ? [raw] : []);
        }
        scan = "";
        focusScanner = true;
    });

    private static string PackageKey(string barcode) =>
        barcode.Length is 8 or 12 or 13 or 14 && barcode.All(char.IsAsciiDigit) ? barcode.PadLeft(14, '0') : barcode;

    private bool focusScanner;
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (focusScanner)
        {
            focusScanner = false;
            await scanInput.FocusAsync();
        }
        if (printAfterRender)
        {
            printAfterRender = false;
            await PrintReceiptAsync();
        }
    }

    private async Task PrintReceiptAsync()
    {
        if (receipt is null || printing) return;
        printing = true;
        printError = null;
        try
        {
            var opened = await Js.InvokeAsync<bool>("retailPrint.open", receiptPrintContent,
                T("Վաճառքի ապրանքների անվանացանկ"), T("Վաճառքի ID՝ {0}", receipt.Id), Array.Empty<string>());
            if (!opened) printError = T("Չհաջողվեց տպել անվանացանկը։ Վաճառքը գրանցված է։");
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException)
        {
            printError = T("Չհաջողվեց տպել անվանացանկը։ Վաճառքը գրանցված է։");
        }
        finally
        {
            printing = false;
            StateHasChanged();
        }
    }

    private Task AddSelected() => RunAsync(_ =>
    {
        if (pendingId.HasValue) return Task.CompletedTask;
        var product = products.FirstOrDefault(item => item.Id.ToString() == selectedId);
        if (product is null || profile is null) throw new PosError(T("Ընտրիր ապրանք։"));
        var marks = codes.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Add(product, profile, profile.RequiresMarking ? marks.Length : quantity, marks);
        codes = "";
        quantity = 1;
        return Task.CompletedTask;
    });

    private static string StripScannerPrefix(string value) =>
        value.StartsWith("]d2", StringComparison.Ordinal) ? value[3..] : value;
    private static string MarkIdentity(string value) => StripScannerPrefix(value).Split((char)29)[0];

    private void Add(Product product, Profile setting, decimal count, string[] marks)
    {
        if (count <= 0 || decimal.Round(count, 3) != count)
            throw new PosError(T("Մուտքագրիր դրական քանակ՝ առավելագույնը երեք տասնորդական նիշով։"));
        if (setting.RequiresMarking && (marks.Length != count || marks.Any(mark =>
            !StripScannerPrefix(mark).StartsWith($"01{setting.Gtin}21", StringComparison.Ordinal))))
            throw new PosError(T("Յուրաքանչյուր միավորի համար սկանավորիր ընտրված ապրանքի Data Matrix կոդը։"));
        if (!setting.RequiresMarking && marks.Length != 0)
            throw new PosError(T("Ընտրված ապրանքի համար Data Matrix գրանցված չէ։"));
        var identities = cart.SelectMany(line => line.Codes).Select(MarkIdentity).ToHashSet(StringComparer.Ordinal);
        if (marks.Any(mark => !identities.Add(MarkIdentity(mark))))
            throw new PosError(T("Նույն միավորի Data Matrix կոդն արդեն սկանավորվել է։"));
        var index = cart.FindIndex(line => line.Product.Id == product.Id);
        var existing = index < 0 ? null : cart[index];
        if (index < 0 && cart.Count >= 500)
            throw new PosError(T("Մեկ վաճառքում կարող է լինել առավելագույնը 500 տարբեր ապրանք։"));
        var combined = (existing?.Quantity ?? 0) + count;
        if (combined > 1_000_000m)
            throw new PosError(T("Մեկ ապրանքի առավելագույն քանակը 1 000 000 է։"));
        var line = new CartLine(product, combined, [.. existing?.Codes ?? [], .. marks], existing?.DiscountPercent ?? product.DiscountPercent);
        if (index < 0) cart.Add(line);
        else cart[index] = line;
        notice = T("«{0}» ապրանքն ավելացվել է զամբյուղում։", product.Name);
    }

    private void SetDiscount(CartLine line, decimal value)
    {
        if (Locked) return;
        if (value is < 0 or > 100 || decimal.Round(value, 2) != value)
        {
            error = T("Մուտքագրիր 0–100 տոկոս՝ առավելագույնը երկու տասնորդական նիշով։");
            return;
        }
        cart[cart.IndexOf(line)] = line with { DiscountPercent = value };
        error = null;
    }

    private void Remove(CartLine line)
    {
        if (Locked) return;
        cart.Remove(line);
        error = null;
        notice = T("«{0}» ապրանքը հեռացվել է։", line.Product.Name);
    }

    private Task CheckoutAsync() => RunAsync(async client =>
    {
        if (cart.Count == 0) return;
        if (!pendingId.HasValue)
        {
            pendingId = Guid.NewGuid();
            pendingRegister = Configuration["RetailPos:RegisterCode"];
        }
        var body = new
        {
            requestId = pendingId.Value,
            registerCode = pendingRegister,
            manualDiscountReason,
            paymentMethod = testCardOutcome.Length == 0 ? paymentMethod : null,
            testCardOutcome = testCardOutcome.Length == 0 ? null : testCardOutcome,
            lines = cart.Select(line => new { productId = line.Product.Id, line.Quantity, line.DiscountPercent, markingCodes = line.Codes })
        };
        using var response = await client.PostAsJsonAsync("/api/sales/cart", body);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.NotFound)
                pendingId = null;
            var detail = await RetailApiErrors.DetailAsync(response);
            if (detail is not null) throw new PosError(detail);
            response.EnsureSuccessStatusCode();
        }
        var result = await response.Content.ReadFromJsonAsync<Receipt>();
        if (result is null || result.Id == Guid.Empty || result.Lines?.Length != cart.Count)
            throw new JsonException();
        var names = cart.ToDictionary(item => item.Product.Id, item => item.Product.Name);
        if (result.Lines.Any(line => !names.ContainsKey(line.ProductId)))
            throw new JsonException();
        receiptNames = names;
        receipt = result;
        printError = null;
        printAfterRender = true;
        cart.Clear();
        manualDiscountReason = "";
        testCardOutcome = "";
        pendingId = null;
        notice = T("Վաճառքը գրանցվել է։ Ընդամենը՝ {0} ֏։", result.TotalAmd);
        focusScanner = true;
    });

    private async Task RunAsync(Func<HttpClient, Task> action)
    {
        if (busy) return;
        busy = true;
        error = notice = null;
        try
        {
            using var client = await Sessions.CreateClientAsync(SessionId);
            await action(client);
        }
        catch (PosError ex) { error = ex.Message; }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound && !pendingId.HasValue)
        {
            error = T("Ապրանքը չի գտնվել։ Ստուգիր կոդը կամ ընտրիր ցանկից։");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            error = pendingId.HasValue
                ? T("Վաճառքի հաստատումը չի ստացվել։ Սեղմիր «Ստուգել վաճառքի հաստատումը»՝ նույն վաճառքը կրկին ստուգելու համար։")
                : T("Տվյալները չհաջողվեց ստանալ։ Ստուգիր կապը և կրկին փորձիր։");
        }
        finally { busy = false; }
    }

    private sealed class PosError(string message) : Exception(message);
    private sealed record TestTerminal(bool Enabled);
    private sealed record Profile(bool RequiresMarking, string? Gtin);
    private sealed record CartLine(Product Product, decimal Quantity, string[] Codes, decimal DiscountPercent = 0)
    {
        public decimal Total => decimal.Round(Quantity * Product.UnitPriceAmd * (1 - DiscountPercent / 100m), 0, MidpointRounding.AwayFromZero);
    }
    private sealed record Receipt(Guid Id, long TotalAmd, Retail.Contracts.SaleMovement[] Lines, string? TestFiscalReference = null);
}
