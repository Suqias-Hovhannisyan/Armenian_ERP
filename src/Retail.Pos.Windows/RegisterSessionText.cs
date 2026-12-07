using System.Globalization;

namespace Retail.Pos.Windows;

public static class RegisterSessionText
{
    public static string Code => T("Դրամարկղի կոդ", "Register code", "Код кассы");
    public static string Password => T("Դրամարկղի գաղտնաբառ", "Register password", "Пароль кассы");
    public static string Close => T("Փակել դրամարկղը", "Close register", "Закрыть кассу");
    public static string Opened => T("Բացվել է", "Opened", "Открыта");
    public static string Closed => T("Դրամարկղը փակվել է։", "Register closed.", "Касса закрыта.");
    public static string NeedCredentials => T("Մուտքագրիր դրամարկղի կոդն ու գաղտնաբառը։", "Enter the register code and password.", "Введите код и пароль кассы.");
    public static string NetCash => T("Զուտ կանխիկ՝", "Net cash:", "Чистая наличность:");
    public static string Pending => T("Փակումից առաջ ավարտիր զամբյուղը և համաժամացրու վաճառքները։", "Finish the basket and sync sales before closing.", "Завершите корзину и синхронизируйте продажи перед закрытием.");

    private static string T(string hy, string en, string ru) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch { "en" => en, "ru" => ru, _ => hy };
}
