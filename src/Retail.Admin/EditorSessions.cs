using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace Retail.Admin;

internal sealed record RetailAccount(string? Email, string? Role);
internal sealed record RetailTokens(string AccessToken, string RefreshToken, long ExpiresIn);

internal sealed class EditorSessions(IMemoryCache cache, IHttpClientFactory clients)
{
    private readonly record struct SessionKey(string Id);
    private const string CookieName = "Retail.EditorSession";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private sealed class Credentials(string access, string? refresh, DateTimeOffset expires)
    {
        public string Access = access;
        public string? Refresh = refresh;
        public DateTimeOffset Expires = expires;
        public readonly SemaphoreSlim Gate = new(1);
    }

    public string? Current(HttpContext context)
    {
        var id = context.Request.Cookies[CookieName];
        return id is { Length: 64 } && cache.TryGetValue(new SessionKey(id), out _) ? id : null;
    }

    public async Task<HttpClient> CreateClientAsync(string id)
    {
        var key = new SessionKey(id);
        if (!cache.TryGetValue<Credentials>(key, out var credentials) || credentials is null)
            throw new HttpRequestException("Session expired.", null, HttpStatusCode.Unauthorized);

        await credentials.Gate.WaitAsync();
        try
        {
            if (credentials.Refresh is not null && credentials.Expires <= DateTimeOffset.UtcNow.AddSeconds(30))
            {
                using var api = clients.CreateClient("RetailApi");
                using var response = await api.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = credentials.Refresh });
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    Revoke(id);
                response.EnsureSuccessStatusCode();
                var tokens = await response.Content.ReadFromJsonAsync<RetailTokens>() ?? throw new JsonException();
                credentials.Access = tokens.AccessToken;
                credentials.Refresh = tokens.RefreshToken;
                credentials.Expires = DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn);
            }
            if (!cache.TryGetValue(key, out _))
                throw new HttpRequestException("Session expired.", null, HttpStatusCode.Unauthorized);
            var client = clients.CreateClient("RetailApi");
            client.DefaultRequestHeaders.Authorization = new("Bearer", credentials.Access);
            return client;
        }
        finally { credentials.Gate.Release(); }
    }

    public void Revoke(string id) => cache.Remove(new SessionKey(id));

    public static void MapEndpoints(WebApplication app)
    {
        app.MapPost("/account/register", ([FromForm] string email, [FromForm] string password,
            HttpContext context, EditorSessions sessions) => sessions.RegisterAsync(context, email, password));
        app.MapPost("/account/login", ([FromForm] string email, [FromForm] string password,
            [FromForm] string? returnTo, HttpContext context, EditorSessions sessions) =>
            sessions.LoginAsync(context, email, password, returnTo));
        app.MapPost("/editor-session/login", (HttpContext context, [FromForm] string accessKey,
            [FromForm] Guid? productId, EditorSessions sessions) => sessions.KeyLoginAsync(context, accessKey, productId));
        app.MapPost("/account/role", ([FromForm] string id, [FromForm] string? role,
            HttpContext context, EditorSessions sessions) => sessions.ChangeRoleAsync(context, id, role));
        app.MapPost("/editor-session/logout", async Task<IResult> (HttpContext context, EditorSessions sessions, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest();
            if (sessions.Current(context) is { } id)
                sessions.Revoke(id);
            context.Response.Cookies.Delete(CookieName, CookieSettings(context));
            return Results.LocalRedirect("/model-editor");
        });
    }

    private async Task<IResult> RegisterAsync(HttpContext context, string email, string password)
    {
        using var api = clients.CreateClient("RetailApi");
        try
        {
            using var response = await api.PostAsJsonAsync("/api/auth/register",
                new { email = email.Trim(), password }, context.RequestAborted);
            if (response.IsSuccessStatusCode)
                return Results.LocalRedirect("/login?registered=true");
            return Results.LocalRedirect(response.StatusCode == HttpStatusCode.BadRequest
                ? "/register?error=invalid" : "/register?error=api");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return Results.LocalRedirect("/register?error=api");
        }
    }

    internal static string Destination(string? path)
    {
        if (path is "/" or "/products" or "/products/new" or "/warehouse" or "/warehouse/categories" or "/warehouse/units" or "/returns" or "/pos" or "/sales" or "/sales/discounts" or "/purchase/orders" or "/purchase/suppliers" or "/settings/purchase" or "/settings/catalog" or "/settings/print" or "/settings/field-types" or "/reports/inventory" or "/reports/employee-sales" or "/accounts" or "/model-editor") return path;
        const string systemPrefix = "/system-models/";
        if (path?.StartsWith(systemPrefix, StringComparison.Ordinal) == true &&
            Retail.Contracts.ModelFieldTypes.ValidKey(path[systemPrefix.Length..])) return path;
        const string modelPrefix = "/models/";
        if (path?.StartsWith(modelPrefix, StringComparison.Ordinal) == true &&
            Retail.Contracts.ModelFieldTypes.ValidKey(path[modelPrefix.Length..])) return path;
        var prefix = path?.StartsWith("/products/new?productId=", StringComparison.Ordinal) == true
            ? "/products/new?productId=" : "/model-editor?productId=";
        return path?.StartsWith(prefix, StringComparison.Ordinal) == true &&
            Guid.TryParse(path[prefix.Length..], out var productId) ? prefix + productId.ToString("D") : "/";
    }

    private async Task<IResult> LoginAsync(HttpContext context, string email, string password, string? returnTo)
    {
        var destination = Destination(returnTo);
        IResult Reject(string error) => Results.LocalRedirect(
            $"/login?error={error}&returnTo={Uri.EscapeDataString(destination)}");
        using var api = clients.CreateClient("RetailApi");
        try
        {
            using var response = await api.PostAsJsonAsync("/api/auth/login?useCookies=false",
                new { email = email.Trim(), password }, context.RequestAborted);
            if (!response.IsSuccessStatusCode)
                return Reject(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest ? "invalid" : "api");
            var tokens = await response.Content.ReadFromJsonAsync<RetailTokens>() ?? throw new JsonException();
            Start(context, new(tokens.AccessToken, tokens.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn)));
            return Results.LocalRedirect(destination);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return Reject("api");
        }
    }

    private async Task<IResult> KeyLoginAsync(HttpContext context, string accessKey, Guid? productId)
    {
        var location = productId.HasValue ? $"/model-editor?productId={productId:D}" : "/model-editor";
        IResult Reject(string error) => Results.LocalRedirect(
            Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(location, "loginError", error));

        var token = accessKey.Trim();
        if (token.Length is < 32 or > 512 || token.Any(c => c <= ' ' || c > '~' || c == ','))
            return Reject("key");
        using var api = clients.CreateClient("RetailApi");
        api.DefaultRequestHeaders.Authorization = new("Bearer", token);
        try
        {
            using var response = await api.GetAsync("/api/auth/me", context.RequestAborted);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return Reject("key");
            if (!response.IsSuccessStatusCode) return Reject("api");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return Reject("api"); }

        Start(context, new(token, null, DateTimeOffset.MaxValue));
        return Results.LocalRedirect(location);
    }

    private async Task<IResult> ChangeRoleAsync(HttpContext context, string id, string? role)
    {
        if (Current(context) is not { } sessionId) return Results.LocalRedirect("/login?returnTo=/accounts");
        if (!Guid.TryParse(id, out var userId) || role is not (null or "" or "Admin" or "Manager" or "Cashier"))
            return Results.BadRequest();
        try
        {
            using var api = await CreateClientAsync(sessionId);
            using var response = await api.PutAsJsonAsync($"/api/auth/accounts/{userId:D}/role",
                new { role = string.IsNullOrEmpty(role) ? null : role }, context.RequestAborted);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.LocalRedirect(response.IsSuccessStatusCode ? "/accounts?saved=true" : "/accounts?error=role");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return Results.LocalRedirect("/accounts?error=role");
        }
    }

    private void Start(HttpContext context, Credentials credentials)
    {
        if (Current(context) is { } old) Revoke(old);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        cache.Set(new SessionKey(id), credentials, Lifetime);
        var cookie = CookieSettings(context);
        cookie.MaxAge = Lifetime;
        context.Response.Cookies.Append(CookieName, id, cookie);
    }

    private static CookieOptions CookieSettings(HttpContext context) => new()
    {
        Path = "/", HttpOnly = true, Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Strict, IsEssential = true
    };
}
