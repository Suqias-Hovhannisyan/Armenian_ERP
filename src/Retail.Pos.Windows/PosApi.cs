using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Retail.Pos.Windows;

internal sealed class PosApi : IDisposable
{
    private readonly HttpClient http;
    public LocalState State { get; }
    private IdentityTokens? tokens;

    public PosApi()
    {
        var address = Environment.GetEnvironmentVariable("RetailApi__BaseUrl") ?? "http://localhost:5080";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(uri.IsLoopback && uri.Scheme == "http")) ||
            uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "")
            throw new InvalidOperationException("RetailApi__BaseUrl հասցեն պետք է լինի HTTPS կամ տեղային HTTP հասցե։");
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(8) };
        State = new LocalState(uri);
    }

    public bool Restore() => (tokens = State.Read<IdentityTokens>("session")) is not null;
    public void Logout()
    {
        State.Delete("offline-catalog");
        State.Delete("session");
        tokens = null;
    }

    public async Task Register(string email, string password)
    {
        using var result = await http.PostAsJsonAsync("/api/auth/register", new { email, password });
        await Ensure(result);
    }

    public async Task Login(string email, string password)
    {
        State.Delete("offline-catalog");
        using var result = await http.PostAsJsonAsync("/api/auth/login", new { email, password });
        await Ensure(result);
        await SaveTokens(result);
    }

    public Task<Retail.Contracts.RegisterSession> OpenRegister(string code, string password) =>
        Read<Retail.Contracts.RegisterSession>(HttpMethod.Post, "/api/pos/register-sessions", new Retail.Contracts.OpenRegisterSession(code, password));

    public Task<Retail.Contracts.RegisterSession> CloseRegister(Guid id) =>
        Read<Retail.Contracts.RegisterSession>(HttpMethod.Post, $"/api/pos/register-sessions/{id:D}/close", null);

    public Task<T> Get<T>(string path) => Read<T>(HttpMethod.Get, path, null);
    public Task<SaleReceipt> Sell(Checkout pending) => Read<SaleReceipt>(HttpMethod.Post, "/api/sales/cart", new
    {
        pending.RequestId,
        manualDiscountReason = pending.ManualDiscountReason,
        pending.TestCardOutcome,
        pending.PaymentMethod,
        pending.RegisterCode,
        pending.RegisterSessionId,
        lines = pending.Items.Select(line => new { productId = line.Product.Id, line.Quantity, discountPercent = pending.UseServerDiscount && line.DiscountPercent <= line.Product.DiscountPercent ? 0 : line.DiscountPercent, markingCodes = line.Codes })
    });

    private async Task<T> Read<T>(HttpMethod method, string path, object? body)
    {
        if (tokens is null) throw new SessionExpired();
        using var response = await Send(method, path, body);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return await Result<T>(response);

        using var refreshed = await http.PostAsJsonAsync("/api/auth/refresh", new { tokens.RefreshToken });
        if (refreshed.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SessionExpired();
        await Ensure(refreshed);
        await SaveTokens(refreshed);
        using var retry = await Send(method, path, body);
        if (retry.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpired();
        return await Result<T>(retry);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request);
    }

    private async Task SaveTokens(HttpResponseMessage response)
    {
        var next = await Result<IdentityTokens>(response);
        if (string.IsNullOrEmpty(next.AccessToken) || string.IsNullOrEmpty(next.RefreshToken))
            throw new JsonException("Մուտքի պատասխանը թերի է։");
        State.Save("session", next);
        tokens = next;
    }

    private static async Task<T> Result<T>(HttpResponseMessage response)
    {
        await Ensure(response);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new JsonException("Դատարկ պատասխան։");
    }

    private static async Task Ensure(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = $"API · {(int)response.StatusCode}";
        try
        {
            using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = error.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                detail = string.Join(" ", errors.EnumerateObject().SelectMany(e => e.Value.EnumerateArray()).Select(e => e.GetString()));
            else if (root.TryGetProperty("detail", out var message) && message.ValueKind == JsonValueKind.String)
                detail = message.GetString()!;
        }
        catch (JsonException) { }
        throw new HttpRequestException(detail, null, response.StatusCode);
    }

    public void Dispose() => http.Dispose();
}

internal sealed class SessionExpired() : Exception("Մուտքի ժամկետն ավարտվել է։ Կրկին մուտք գործիր։");
