using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace Retail.Api;

internal sealed class RetailUser : IdentityUser
{
    public RetailRole? Role { get; set; }
}

internal sealed class AccountDatabase(DbContextOptions<AccountDatabase> options)
    : IdentityUserContext<RetailUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("dbo");
        builder.Entity<RetailUser>().Property(user => user.Role).HasConversion<string>().HasMaxLength(16);
    }
}

internal sealed class InventoryManagement;
internal sealed class IdentityEndpoint;
internal sealed class SessionInfo;
internal sealed class AdminOnly;
internal sealed class RetailOperationalRequirement : IAuthorizationRequirement;

internal sealed class RetailOperationalHandler(IHttpContextAccessor httpContextAccessor)
    : AuthorizationHandler<RetailOperationalRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        RetailOperationalRequirement requirement)
    {
        var http = httpContextAccessor.HttpContext;
        if (http is null || !http.Request.Path.StartsWithSegments("/api")
            || http.GetEndpoint()?.Metadata.GetMetadata<IdentityEndpoint>() is not null\n            || http.GetEndpoint()?.Metadata.GetMetadata<SessionInfo>() is not null)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        if (http.Items[typeof(RetailRole)] is not RetailRole role)
            return Task.CompletedTask;

        var endpoint = http.GetEndpoint();
        var allowed = endpoint?.Metadata.GetMetadata<AdminOnly>() is not null
            ? role == RetailRole.Admin
            : endpoint?.Metadata.GetMetadata<InventoryManagement>() is not null
                ? role is RetailRole.Manager or RetailRole.Admin
                : role is RetailRole.Cashier or RetailRole.Manager or RetailRole.Admin;

        if (allowed) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
internal sealed record RoleUpdate([property: JsonRequired] string? Role);
internal sealed record AccountInfo(string? Email, string? Role, [property: JsonIgnore] string? UserId)
{
    public static AccountInfo Current(HttpContext context) => (AccountInfo)context.Items[typeof(AccountInfo)]!;
}

internal static class RetailAccounts
{
    public static void AddRetailAccounts(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<AccountDatabase>(options => options.UseSqlServer(connectionString));
        services.AddIdentityApiEndpoints<RetailUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Stores.MaxLengthForKeys = 128;
            options.Password.RequiredLength = 8;
        }).AddEntityFrameworkStores<AccountDatabase>();
        // The web frontend owns its antiforgery-protected cookie. The API accepts bearer credentials.
        services.Configure<AuthenticationOptions>(options =>
        {
            options.DefaultAuthenticateScheme = IdentityConstants.BearerScheme;
            options.DefaultChallengeScheme = IdentityConstants.BearerScheme;
        });
        services.AddHttpContextAccessor();
        services.AddSingleton<IAuthorizationHandler, RetailOperationalHandler>();
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .AddRequirements(new RetailOperationalRequirement())
                .Build();
        });
    }

    public static void MapRetailAccounts(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");
        auth.MapGroup("").WithMetadata(new IdentityEndpoint()).MapIdentityApi<RetailUser>();
        auth.MapGet("/me", (HttpContext context) => context.Items[typeof(AccountInfo)])
            .WithMetadata(new SessionInfo());
        var admin = auth.MapGroup("/accounts").WithMetadata(new AdminOnly());
        admin.MapGet("/", async (AccountDatabase database, CancellationToken token) =>
        {
            var users = await database.Users.AsNoTracking().OrderBy(user => user.Email)
                .Select(user => new { user.Id, user.Email, user.Role }).ToListAsync(token);
            return users.Select(user => new { user.Id, user.Email, Role = user.Role?.ToString() });
        });
        admin.MapPut("/{id}/role", async (string id, RoleUpdate input, UserManager<RetailUser> users, HttpContext context) =>
        {
            RetailRole? role = input.Role switch
            {
                null => null,
                "Cashier" => RetailRole.Cashier,
                "Manager" => RetailRole.Manager,
                "Admin" => RetailRole.Admin,
                _ => throw RetailException.Invalid("Unknown account role.")
            };
            var user = await users.FindByIdAsync(id) ?? throw RetailException.Missing("Account not found.");
            if (id == users.GetUserId(context.User) && role != RetailRole.Admin)
                throw RetailException.Conflict("Use a different administrator account to change your own role.");
            user.Role = role;
            var result = await users.UpdateAsync(user);
            if (!result.Succeeded)
                throw RetailException.Conflict("Account update failed. Reload the account and try again.");
            return Results.NoContent();
        });
    }

    public static async Task AuthorizeOperationalRequest(HttpContext context, RequestDelegate next)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null || !context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        if (endpoint.Metadata.GetMetadata<IdentityEndpoint>() is not null)
        {
            if (IsTrue("useCookies") || IsTrue("useSessionCookies"))
                throw RetailException.Invalid("Sign in with an API bearer token.");
            await next(context);
            return;
        }

        RetailRole? role;
        string? email = null;
        string? userId = null;
        var users = context.RequestServices.GetRequiredService<UserManager<RetailUser>>();
        if (context.User.Identity?.IsAuthenticated == true &&
            await users.GetUserAsync(context.User) is { } user &&
            await users.GetSecurityStampAsync(user) == context.User.FindFirst(
                users.Options.ClaimsIdentity.SecurityStampClaimType)?.Value)
        {
            // Role grants and revocations take effect for tokens already issued.
            role = user.Role;
            email = user.Email;
            userId = user.Id;
        }
        else
        {
            role = context.RequestServices.GetRequiredService<ModelEditorAccess>().LegacyRole(context);
            if (role is null)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                throw new RetailException(401, "Sign in to use the retail API.");
            }
        }
        if (endpoint.Metadata.GetMetadata<SessionInfo>() is null)
        {
            if (role is null)
                throw new RetailException(403, "An administrator must assign this account a role.");
            if (endpoint.Metadata.GetMetadata<AdminOnly>() is not null && role != RetailRole.Admin)
                throw new RetailException(403, "Administrator access is required.");
            if (endpoint.Metadata.GetMetadata<InventoryManagement>() is not null && role == RetailRole.Cashier)
                throw new RetailException(403, "Inventory management requires Manager or Admin access.");
        }
        context.Items[typeof(AccountInfo)] = new AccountInfo(email, role?.ToString(), userId);
        context.Items[typeof(RetailRole)] = role;
        await next(context);

        bool IsTrue(string key) => bool.TryParse(context.Request.Query[key], out var value) && value;
    }
}
