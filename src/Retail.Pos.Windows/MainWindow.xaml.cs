using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ProductDto = Retail.Contracts.CashierProduct;

namespace Retail.Pos.Windows;

public partial class MainWindow : Window
{
    private readonly PosApi api = new();
    private readonly ObservableCollection<CartItem> items = [];
    private UserAccount? account;
    private OfflineCatalog? catalog;
    private sealed record TestTerminal(bool Enabled);
    private SaleQueue? queue;
    private bool connected;
    private bool busy;
    private SalePrintReceipt[] lastPrintBatch = [];
    private Task automaticPrint = Task.CompletedTask;
    private readonly DispatcherTimer syncTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    private SavedRegisterSession? registerSession;
    private const string RegisterSessionKey = "register-session";

    public MainWindow()
    {
        InitializeComponent();
        registerSession = api.State.Read<SavedRegisterSession>(RegisterSessionKey);
        RegisterLoginCode.Text = registerSession?.Session.RegisterCode ?? "";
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
        syncTimer.Tick += async (_, _) =>
        {
            if (account is not null)
                await Run(OpenAccount, focusScanner: false);
        };
        syncTimer.Start();
        Closed += (_, _) => { syncTimer.Stop(); api.Dispose(); };
    }

    private async Task OpenAccount()
    {
        OfflineCatalog? next;
        try
        {
            var current = await api.Get<UserAccount>("/api/auth/me");
            if (string.IsNullOrWhiteSpace(current.Email))
                throw new InvalidOperationException("Օգտատիրոջ հաշիվը չի գտնվել։");

            if (current.Role is not ("Admin" or "Manager" or "Cashier"))
            {
                api.State.Delete("offline-catalog");
                account = null;
                catalog = null;
                queue = null;
                items.Clear();
                LoginPanel.Visibility = SalePanel.Visibility = Visibility.Collapsed;
                LogoutButton.Visibility = PendingPanel.Visibility = Visibility.Visible;
                StatusText.Text = current.Email;
                return;
            }

            try
            {
                var terminal = await api.Get<TestTerminal>("/api/pos/test-terminal");
                TestTerminalOptions.Visibility = terminal.Enabled ? Visibility.Visible : Visibility.Collapsed;
                if (!terminal.Enabled) TestTerminalOptions.SelectedIndex = 0;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                TestTerminalOptions.SelectedIndex = 0;
                TestTerminalOptions.Visibility = Visibility.Collapsed;
            }
            var products = (await api.Get<ProductDto[]>("/api/products")).Select(Product.From).ToArray();
            var packages = await api.Get<Retail.Contracts.ProductPackage[]>("/api/products/packages");
            next = new OfflineCatalog(current, DateTimeOffset.UtcNow, products, packages);
            api.State.Save("offline-catalog", next);
            connected = true;
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            connected = false;
            next = catalog ?? api.State.Read<OfflineCatalog>("offline-catalog");
            if (next is null)
                throw new InvalidOperationException("Առանց կապի սկսելու համար նախ մեկ անգամ մուտք գործիր և ներբեռնիր ապրանքների ցանկը։");
        }

        if (account?.Email != next.Account.Email || queue is null)
        {
            var restoredQueue = new SaleQueue(api, next.Account.Email);
            restoredQueue.RestoreLegacy();
            queue = restoredQueue;
            items.Clear();
        }
        account = next.Account;
        catalog = next;
        var selected = (ProductList.SelectedItem as Product)?.Id;
        ProductList.ItemsSource = next.Products;
        if (selected.HasValue)
            ProductList.SelectedItem = next.Products.FirstOrDefault(product => product.Id == selected);

        LoginPanel.Visibility = PendingPanel.Visibility = Visibility.Collapsed;
        LogoutButton.Visibility = SalePanel.Visibility = Visibility.Visible;
        await SyncQueue();
    }

    private static bool IsConnectionFailure(Exception ex) =>
        ex is TaskCanceledException ||
        ex is HttpRequestException request && (request.StatusCode is null || (int)request.StatusCode >= 500);

    private async Task SyncQueue()
    {
        if (queue is null) return;
        if (connected)
        {
            var confirmed = new List<SalePrintReceipt>();
            try { await queue.SyncAsync((checkout, receipt) => confirmed.Add(ShowReceipt(checkout, receipt))); }
            catch (Exception ex) when (IsConnectionFailure(ex)) { connected = false; }
            finally
            {
                if (confirmed.Count > 0)
                {
                    lastPrintBatch = [.. confirmed];
                    PrintReceiptButton.Visibility = Visibility.Visible;
                    automaticPrint = PrintAutomaticallyAsync(automaticPrint, lastPrintBatch);
                }
            }
        }
        UpdateCart();
        var reviews = queue.Reviews.ToArray();
        ConnectionText.Text = connected ? "Կապ կա" :
            catalog?.CanSell == true ? "Անցանց · տեղային կատալոգ" : "Անցանց մուտքի ժամկետն ավարտվել է";
        var shift = ActiveRegister;
        CloseRegisterButton.Visibility = shift is null ? Visibility.Collapsed : Visibility.Visible;
        if (shift is not null)
            ConnectionText.Text += $" · {shift.RegisterCode} · {RegisterSessionText.Opened} {shift.OpenedAtUtc.ToOffset(TimeSpan.FromHours(4)):HH:mm}";
        ConnectionText.Text += $" · Սպասող՝ {queue.PendingCount} · Ստուգման ենթակա՝ {reviews.Length}";
        QueueIssues.Text = string.Join("\n", reviews);
        QueueIssues.Visibility = reviews.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private SalePrintReceipt ShowReceipt(Checkout checkout, SaleReceipt receipt)
    {
        var names = checkout.Items.ToDictionary(item => item.Product.Id, item => item.Product.Name);
        var lines = receipt.Lines.Select(line => new SalePrintLine(names[line.ProductId], line.Quantity, line.UnitPriceAmd, line.TotalAmd, line.Pricing)).ToArray();
        ReceiptText.Text = $"Վաճառք՝ {receipt.Id} · {receipt.TotalAmd} ֏\n" +
            string.Join("\n", receipt.Lines.Select(line =>
                $"{names[line.ProductId]} · {line.Quantity:0.###} · {line.TotalAmd} ֏ · {line.Id}"));
        if (receipt.TestFiscalReference is { } testReference)
            ReceiptText.Text += $"\n{SaleReceiptPrinter.TestFiscalLabel()} {testReference}";
        ReceiptText.Visibility = Visibility.Visible;
        return new SalePrintReceipt(receipt.Id, receipt.TotalAmd, lines, receipt.TestFiscalReference);
    }

    private async void OnPrintReceipt(object sender, RoutedEventArgs e) => await Run(() =>
    {
        PrintConfirmedSales();
        return Task.CompletedTask;
    });

    private void PrintConfirmedSales()
    {
        try
        {
            SaleReceiptPrinter.Print(lastPrintBatch, choosePrinter: true);
            PrintStatus.Text = "";
        }
        catch (Exception ex) when (ex is System.Printing.PrintSystemException or System.ComponentModel.Win32Exception
            or InvalidOperationException or System.IO.IOException or System.UnauthorizedAccessException or ArgumentException)
        {
            PrintStatus.Text = "Չհաջողվեց տպել անվանացանկը։ Վաճառքը գրանցված է։ Կարող ես կրկին տպել։";
        }
    }

    private async Task PrintAutomaticallyAsync(Task previous, SalePrintReceipt[] batch)
    {
        await previous;
        try
        {
            await SaleReceiptPrinter.PrintDefaultAsync(batch);
            if (ReferenceEquals(lastPrintBatch, batch)) PrintStatus.Text = "";
        }
        catch (Exception ex) when (ex is System.Printing.PrintSystemException or System.ComponentModel.Win32Exception
            or InvalidOperationException or System.IO.IOException or System.UnauthorizedAccessException or ArgumentException)
        {
            if (ReferenceEquals(lastPrintBatch, batch))
                PrintStatus.Text = "Ավտոմատ տպումը հասանելի չէ։ Վաճառքը գրանցված է։ Ընտրիր տպիչը կրկին տպելու համար։";
        }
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
        var email = Email.Text.Trim();
        var registerCode = RegisterLoginCode.Text.Trim();
        var registerPassword = RegisterLoginPassword.Password;
        if ((registerCode.Length == 0) != (registerPassword.Length == 0))
            throw new InvalidOperationException(RegisterSessionText.NeedCredentials);

        await api.Login(email, Password.Password);
        if (registerCode.Length > 0)
        {
            var session = await api.OpenRegister(registerCode, registerPassword);
            registerSession = new(email, session);
            api.State.Save(RegisterSessionKey, registerSession);
            RegisterLoginPassword.Clear();
        }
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

    private Retail.Contracts.RegisterSession? ActiveRegister =>
        account is not null && string.Equals(account.Email, registerSession?.Employee, StringComparison.OrdinalIgnoreCase)
            ? registerSession?.Session : null;

    private async void OnCloseRegister(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (ActiveRegister is not { } session || queue is null) return;
        await SyncQueue();
        if (!connected || items.Count != 0 || queue.PendingCount != 0 || queue.Reviews.Any())
            throw new InvalidOperationException(RegisterSessionText.Pending);
        var closed = await api.CloseRegister(session.Id);
        api.State.Delete(RegisterSessionKey);
        registerSession = null;
        ResetLogin();
        StatusText.Text = $"{RegisterSessionText.Closed} {RegisterSessionText.NetCash} {closed.NetCashAmd:N0} ֏";
    });

    private void OnLogout(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (ActiveRegister is not null) { OnCloseRegister(sender, e); return; }
        ResetLogin();
        StatusText.Text = "Դուրս եկար հաշվից։";
    }

    private void ResetLogin()
    {
        api.Logout();
        CloseRegisterButton.Visibility = Visibility.Collapsed;
        account = null;
        catalog = null;
        queue = null;
        connected = false;
        items.Clear();
        ProductList.ItemsSource = null;
        ConnectionText.Text = "";
        QueueIssues.Clear();
        QueueIssues.Visibility = Visibility.Collapsed;
        ReceiptText.Clear();
        lastPrintBatch = [];
        PrintReceiptButton.Visibility = Visibility.Collapsed;
        PrintStatus.Text = "";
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

    private Task Scan()
    {
        var raw = Scanner.Text.TrimEnd('\r', '\n');
        if (raw.Length == 0) return Task.CompletedTask;
        var withPrefix = raw.StartsWith("]d2", StringComparison.Ordinal);
        var value = withPrefix ? raw[3..] : raw;
        var marked = value.Length >= 19 && value.StartsWith("01", StringComparison.Ordinal) &&
            value.AsSpan(16, 2).SequenceEqual("21") && !value.AsSpan(2, 14).ContainsAnyExceptInRange('0', '9');
        if (withPrefix && !marked)
            throw new InvalidOperationException("Ստուգիր Data Matrix կոդը։");
        var barcode = marked ? value.Substring(2, 14) : raw.Trim();
        if (barcode.Length == 0) return Task.CompletedTask;
        var key = BarcodeKey(barcode);
        var package = marked ? null : catalog?.Packages?.FirstOrDefault(item =>
            string.Equals(BarcodeKey(item.Barcode), key, StringComparison.OrdinalIgnoreCase));
        var product = catalog?.Products.FirstOrDefault(item => package is not null ? item.Id == package.ProductId :
            string.Equals(BarcodeKey(item.Barcode), key, StringComparison.OrdinalIgnoreCase) || item.Gtin == key)
            ?? throw new InvalidOperationException("Կոդը չի գտնվել ապրանքների տեղային ցանկում։ Թարմացրու ցանկը, երբ կապը վերականգնվի։");
        if (product.RequiresMarking && !marked)
        {
            Scanner.Clear();
            throw new InvalidOperationException("Սկանավորիր տվյալ փաթեթի Data Matrix կոդը։");
        }
        if (marked && (!product.RequiresMarking || product.Gtin != barcode))
            throw new InvalidOperationException("Դրոշմավորման կոդը չի համապատասխանում ապրանքին։");
        Add(product, package?.UnitsPerPackage ?? 1, marked ? value : null);
        Scanner.Clear();
        return Task.CompletedTask;
    }

    private static string? BarcodeKey(string? barcode) =>
        barcode is { Length: 8 or 12 or 13 or 14 } && barcode.All(char.IsAsciiDigit)
            ? barcode.PadLeft(14, '0') : barcode;

    private async void OnAdd(object sender, RoutedEventArgs e) => await Run(() =>
    {
        if (ProductList.SelectedItem is not Product product) throw new InvalidOperationException("Ընտրիր ապրանք։");
        if (!decimal.TryParse(Quantity.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var count) &&
            !decimal.TryParse(Quantity.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out count))
            throw new InvalidOperationException("Ստուգիր քանակը։");
        if (product.RequiresMarking)
            throw new InvalidOperationException("Սկանավորիր յուրաքանչյուր փաթեթի Data Matrix կոդը սկաների դաշտում։");
        Add(product, count, null);
        Quantity.Text = "1";
        return Task.CompletedTask;
    });

    private void Add(Product product, decimal count, string? mark)
    {
        if (!CanSell) throw new InvalidOperationException("Վաճառքի համար վերականգնիր կապը և թարմացրու մուտքը։");
        var existing = items.FirstOrDefault(item => item.Product.Id == product.Id);
        var oldQty = existing?.Quantity ?? 0;
        if (count <= 0 || count > 1_000_000 - oldQty || count != decimal.Round(count, 3))
            throw new InvalidOperationException("Քանակը պետք է լինի մինչև 1 000 000՝ առավելագույնը 3 տասնորդական նիշով։");
        if (mark is not null && (queue?.ContainsMark(mark) == true ||
            items.SelectMany(item => item.Codes).Any(code => code.Split('\u001d')[0] == mark.Split('\u001d')[0])))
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
        if (busy || !connected || account?.Role is not ("Admin" or "Manager")) return;
        if (Lines.SelectedItem is not CartItem item) { StatusText.Text = "Ընտրիր զամբյուղի տողը։"; return; }
        if ((!decimal.TryParse(DiscountInput.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value)
            && !decimal.TryParse(DiscountInput.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            || value is < 0 or > 100 || decimal.Round(value, 2) != value)
        {
            StatusText.Text = "Մուտքագրիր 0–100 տոկոս՝ առավելագույնը երկու տասնորդական նիշով։";
            return;
        }
        if (value < item.Product.DiscountPercent)
        {
            StatusText.Text = "Ձեռքով զեղչը չի կարող փոքր լինել ապրանքի գործող զեղչից։";
            return;
        }
        items[items.IndexOf(item)] = item with { DiscountPercent = value };
        UpdateCart();
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (busy || Lines.SelectedItem is not CartItem item) return;
        items.Remove(item);
        UpdateCart();
    }

    private async void OnCheckout(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (queue is null || items.Count == 0) return;
        if (!CanSell) throw new InvalidOperationException("Վաճառքի համար վերականգնիր կապը և թարմացրու մուտքը։");

        var reason = DiscountReasonInput.Text.Trim();
        if (items.Any(item => item.DiscountPercent > item.Product.DiscountPercent))
        {
            if (!connected || account?.Role is not ("Admin" or "Manager"))
                throw new InvalidOperationException("Ձեռքով զեղչի համար անհրաժեշտ է կապ և ղեկավարի իրավունք։ Հեռացրու այդ տողը և կրկին ավելացրու ապրանքը։");
            if (reason.Length == 0)
                throw new InvalidOperationException("Նշիր ձեռքով զեղչի պատճառը։");
        }

        var outcome = (TestTerminalOptions.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string;
        if (outcome?.Length == 0) outcome = null;
        if (outcome is not null && !connected)
            throw new InvalidOperationException("Թեստային քարտային վճարման համար անհրաժեշտ է սերվերի կապ։");
        var tender = (PaymentMethodOptions.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string;
        var checkout = new Checkout(Guid.NewGuid(), items.ToArray(), reason, UseServerDiscount: true,
            TestCardOutcome: outcome, PaymentMethod: outcome is null ? tender : null,
            RegisterCode: ActiveRegister?.RegisterCode ?? Environment.GetEnvironmentVariable("RetailPos__RegisterCode"),
            RegisterSessionId: ActiveRegister?.Id);
        if (outcome == "declined")
        {
            await api.Sell(checkout);
            throw new InvalidOperationException("Թեստային տերմինալից ստացվել է անսպասելի պատասխան։");
        }
        TestTerminalOptions.SelectedIndex = 0;
        queue.Enqueue(checkout);
        ReceiptText.Text = $"Պահպանվել է տեղում՝ {checkout.RequestId} · {items.Sum(item => item.Total):0} ֏";
        ReceiptText.Visibility = Visibility.Visible;
        items.Clear();
        DiscountReasonInput.Clear();
        UpdateCart();
        await SyncQueue();
        StatusText.Text = ConnectionText.Text;
    });

    private bool CanSell => connected || catalog?.CanSell == true;

    private void UpdateCart()
    {
        CartTotal.Text = $"Ընդամենը՝ {items.Sum(item => item.Total):0} ֏";
        CheckoutButton.Content = connected ? "Գրանցել վաճառքը" : "Պահպանել անցանց վաճառքը";
        CheckoutButton.IsEnabled = CanSell && items.Count > 0;
        ScanItem.IsEnabled = Scanner.IsEnabled = ManualEntry.IsEnabled = CanSell;
        RemoveItem.IsEnabled = items.Count > 0;
        DiscountControls.IsEnabled = connected && account?.Role is ("Admin" or "Manager");
    }

    private async Task Run(Func<Task> work, bool focusScanner = true)
    {
        if (busy) return;
        busy = true;
        LoginPanel.IsEnabled = PendingPanel.IsEnabled = SalePanel.IsEnabled = LogoutButton.IsEnabled = false;
        try { await work(); }
        catch (SessionExpired ex) { ResetLogin(); StatusText.Text = ex.Message; }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            busy = false;
            LoginPanel.IsEnabled = PendingPanel.IsEnabled = SalePanel.IsEnabled = LogoutButton.IsEnabled = true;
            if (focusScanner && SalePanel.IsVisible && Scanner.IsEnabled)
            {
                Scanner.Focus();
                Scanner.SelectAll();
            }
        }
    }
}
