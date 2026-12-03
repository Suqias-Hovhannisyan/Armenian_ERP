using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using ProductDto = Retail.Contracts.CashierProduct;

namespace Retail.Pos.Windows;

public partial class MainWindow : Window
{
    private readonly PosApi api = new();
    private readonly ObservableCollection<CartItem> items = [];
    private UserAccount? account;
    private Checkout? pending;
    private bool busy;

    public MainWindow()
    {
        InitializeComponent();
        Lines.ItemsSource = items;
        UpdateCart();
        Loaded += async (_, _) => await Run(async () =>
        {
            if (api.Restore())
            {
                Resume.Visibility = Visibility.Visible;
                await OpenAccount();
            }
            else Email.Focus();
        });
        Closed += (_, _) => api.Dispose();
    }

    private async Task OpenAccount()
    {
        var current = await api.Get<UserAccount>("/api/auth/me");
        if (string.IsNullOrWhiteSpace(current.Email)) throw new InvalidOperationException("Օգտատիրոջ հաշիվը չի գտնվել։");
        account = current;
        pending = api.State.Read<Checkout>(LocalState.PendingKey(current.Email));
        items.Clear();
        if (pending is not null)
            foreach (var line in pending.Items) items.Add(line);
        LoginPanel.Visibility = Visibility.Collapsed;
        LogoutButton.Visibility = Visibility.Visible;
        PendingPanel.Visibility = Visibility.Visible;
        SalePanel.Visibility = Visibility.Collapsed;
        if (current.Role is not ("Admin" or "Manager" or "Cashier"))
        {
            StatusText.Text = current.Email;
            return;
        }

        ProductList.ItemsSource = (await api.Get<ProductDto[]>("/api/products")).Select(Product.From).ToArray();
        PendingPanel.Visibility = Visibility.Collapsed;
        SalePanel.Visibility = Visibility.Visible;
        StatusText.Text = pending is null ? current.Email : "Կա չհաստատված վաճառք։ Սեղմիր «Կրկին հաստատել»։";
        UpdateCart();
    }

    private async void OnResume(object sender, RoutedEventArgs e) => await Run(OpenAccount);
    private async void OnRefresh(object sender, RoutedEventArgs e) => await Run(OpenAccount);
    private async void OnLogin(object sender, RoutedEventArgs e) => await Run(Login);
    private async void PasswordKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Run(Login);
    }

    private async Task Login()
    {
        await api.Login(Email.Text.Trim(), Password.Password);
        Password.Clear();
        Resume.Visibility = Visibility.Visible;
        await OpenAccount();
    }

    private async void OnRegister(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        await api.Register(Email.Text.Trim(), Password.Password);
        Password.Clear();
        StatusText.Text = "Հաշիվը ստեղծված է։ Մուտք գործիր։ Դրամարկղի համար անհրաժեշտ է ադմինիստրատորի հաստատումը։";
    });

    private void OnLogout(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        ResetLogin();
        StatusText.Text = "Դուրս եկար հաշվից։";
    }

    private void ResetLogin()
    {
        api.Logout();
        account = null;
        pending = null;
        items.Clear();
        ProductList.ItemsSource = null;
        ReceiptText.Clear();
        DiscountReasonInput.Clear();
        ReceiptText.Visibility = Visibility.Collapsed;
        Scanner.Clear();
        Quantity.Text = "1";
        Password.Clear();
        SalePanel.Visibility = PendingPanel.Visibility = LogoutButton.Visibility = Resume.Visibility = Visibility.Collapsed;
        LoginPanel.Visibility = Visibility.Visible;
        Email.Focus();
    }

    private async void ScannerKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemCloseBrackets)
        {
            e.Handled = true;
            var start = Scanner.SelectionStart;
            Scanner.SelectedText = "\u001d";
            Scanner.CaretIndex = start + 1;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Run(Scan);
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await Run(Scan);

    private async Task Scan()
    {
        var raw = Scanner.Text.TrimEnd('\r', '\n');
        if (raw.Length == 0) return;
        var withPrefix = raw.StartsWith("]d2", StringComparison.Ordinal);
        var value = withPrefix ? raw[3..] : raw;
        var marked = value.Length >= 19 && value.StartsWith("01", StringComparison.Ordinal) &&
            value.AsSpan(16, 2).SequenceEqual("21") && !value.AsSpan(2, 14).ContainsAnyExceptInRange('0', '9');
        if (withPrefix && !marked)
            throw new InvalidOperationException("Ստուգիր Data Matrix կոդը։");
        var barcode = marked ? value.Substring(2, 14) : raw.Trim();
        var product = Product.From(await api.Get<ProductDto>($"/api/products/by-barcode/{Uri.EscapeDataString(barcode)}"));
        var profile = await api.Get<Identifiers>($"/api/products/{product.Id}/identifiers");
        if (profile.RequiresMarking && !marked)
        {
            Scanner.Clear();
            throw new InvalidOperationException("Սկանավորիր տվյալ փաթեթի Data Matrix կոդը։");
        }
        if (marked && (!profile.RequiresMarking || profile.Gtin != barcode))
            throw new InvalidOperationException("Դրոշմավորման կոդը չի համապատասխանում ապրանքին։");
        Add(product, 1, marked ? value : null);
        Scanner.Clear();
    }

    private async void OnAdd(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (ProductList.SelectedItem is not Product product) throw new InvalidOperationException("Ընտրիր ապրանք։");
        if (!decimal.TryParse(Quantity.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var count) &&
            !decimal.TryParse(Quantity.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out count))
            throw new InvalidOperationException("Ստուգիր քանակը։");
        if ((await api.Get<Identifiers>($"/api/products/{product.Id}/identifiers")).RequiresMarking)
            throw new InvalidOperationException("Սկանավորիր յուրաքանչյուր փաթեթի Data Matrix կոդը սկաների դաշտում։");
        Add(product, count, null);
        Quantity.Text = "1";
    });

    private void Add(Product product, decimal count, string? mark)
    {
        if (pending is not null) return;
        var existing = items.FirstOrDefault(item => item.Product.Id == product.Id);
        var oldQty = existing?.Quantity ?? 0;
        if (count <= 0 || count > 1_000_000 - oldQty || count != decimal.Round(count, 3))
            throw new InvalidOperationException("Քանակը պետք է լինի մինչև 1 000 000՝ առավելագույնը 3 տասնորդական նիշով։");
        if (mark is not null && items.SelectMany(item => item.Codes).Any(code => code.Split('\u001d')[0] == mark.Split('\u001d')[0]))
            throw new InvalidOperationException("Տվյալ միավորի դրոշմավորման կոդն արդեն սկանավորվել է։");
        if (existing is null && items.Count >= 500)
            throw new InvalidOperationException("Մեկ կտրոնում թույլատրվում է մինչև 500 տարբեր ապրանք։");
        string[] codes = existing?.Codes ?? [];
        var updated = new CartItem(product, oldQty + count, mark is null ? codes : [.. codes, mark], existing?.DiscountPercent ?? product.DiscountPercent);
        if (existing is null) items.Add(updated);
        else items[items.IndexOf(existing)] = updated;
        StatusText.Text = $"Ավելացվել է՝ {product.Name}։";
        UpdateCart();
    }

    private void OnDiscount(object sender, RoutedEventArgs e)
    {
        if (busy || pending is not null) return;
        if (Lines.SelectedItem is not CartItem item) { StatusText.Text = "Ընտրիր զամբյուղի տողը։"; return; }
        if ((!decimal.TryParse(DiscountInput.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value)
            && !decimal.TryParse(DiscountInput.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            || value is < 0 or > 100 || decimal.Round(value, 2) != value)
        {
            StatusText.Text = "Մուտքագրիր 0–100 տոկոս՝ առավելագույնը երկու տասնորդական նիշով։";
            return;
        }
        items[items.IndexOf(item)] = item with { DiscountPercent = value };
        UpdateCart();
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (busy || pending is not null || Lines.SelectedItem is not CartItem item) return;
        items.Remove(item);
        UpdateCart();
    }

    private async void OnCheckout(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (account is null || items.Count == 0) return;
        var key = LocalState.PendingKey(account.Email);
        if (pending is null)
        {
            var checkout = new Checkout(Guid.NewGuid(), items.ToArray(), DiscountReasonInput.Text.Trim());
            api.State.Save(key, checkout);
            pending = checkout;
            UpdateCart();
        }
        SaleReceipt receipt;
        try { receipt = await api.Sell(pending); }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            api.State.Delete(key);
            pending = null;
            UpdateCart();
            throw;
        }
        if (receipt.Id == Guid.Empty || receipt.Lines?.Length != items.Count)
            throw new InvalidOperationException("Թերի հաստատում։ Կրկին հաստատիր նույն վաճառքը։");
        ReceiptText.Text = $"Վաճառք՝ {receipt.Id} · {receipt.TotalAmd} ֏\n" +
            string.Join("\n", receipt.Lines.Select(line =>
                $"{items.First(i => i.Product.Id == line.ProductId).Product.Name} · {line.Quantity:0.###} · {line.TotalAmd} ֏ · {line.Id}"));
        ReceiptText.Visibility = Visibility.Visible;
        api.State.Delete(key);
        pending = null;
        items.Clear();
        DiscountReasonInput.Clear();
        UpdateCart();
        StatusText.Text = "Վաճառքը գրանցվել է։";
    });

    private void UpdateCart()
    {
        CartTotal.Text = $"Ընդամենը՝ {items.Sum(item => item.Total):0} ֏";
        CheckoutButton.Content = pending is null ? "Գրանցել վաճառքը" : "Կրկին հաստատել";
        CheckoutButton.IsEnabled = items.Count > 0;
        ScanItem.IsEnabled = Scanner.IsEnabled = ManualEntry.IsEnabled = RemoveItem.IsEnabled = DiscountControls.IsEnabled = pending is null;
    }

    private async Task Run(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        LoginPanel.IsEnabled = PendingPanel.IsEnabled = SalePanel.IsEnabled = LogoutButton.IsEnabled = false;
        try { await work(); }
        catch (SessionExpired ex) { ResetLogin(); StatusText.Text = ex.Message; }
        catch (Exception ex)
        {
            StatusText.Text = pending is null ? ex.Message : $"{ex.Message} Կրկին հաստատիր նույն վաճառքը։";
        }
        finally
        {
            busy = false;
            LoginPanel.IsEnabled = PendingPanel.IsEnabled = SalePanel.IsEnabled = LogoutButton.IsEnabled = true;
            if (SalePanel.IsVisible && Scanner.IsEnabled)
            {
                Scanner.Focus();
                Scanner.SelectAll();
            }
        }
    }
}
