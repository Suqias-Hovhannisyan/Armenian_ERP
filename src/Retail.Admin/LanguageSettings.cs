using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;

namespace Retail.Admin;

internal static class LanguageSettings
{
    private static readonly string[] Languages = ["hy", "en", "ru"];

    public static void UseUiLanguages(this WebApplication app)
    {
        var options = new RequestLocalizationOptions()
            .SetDefaultCulture("hy")
            .AddSupportedCultures(Languages)
            .AddSupportedUICultures(Languages);
        options.RequestCultureProviders = [new CookieRequestCultureProvider()];
        options.ApplyCurrentCultureToResponseHeaders = true;
        app.UseRequestLocalization(options);
        app.MapPost("/language", (HttpContext context, [FromForm] string culture, [FromForm] string? returnUrl) =>
        {
            if (!Languages.Contains(culture, StringComparer.Ordinal))
                return Results.BadRequest();

            context.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                new CookieOptions
                {
                    Path = "/",
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = context.Request.IsHttps,
                    MaxAge = TimeSpan.FromDays(365)
                });
            return Results.LocalRedirect(RedirectHttpResult.IsLocalUrl(returnUrl) ? returnUrl! : "/");
        });
    }
}
