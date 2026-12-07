using System.Globalization;

namespace Retail.Pos.Windows;

public static class PaymentText
{
    public static string Label => Translate("Վճարման եղանակ", "Payment method", "Способ оплаты");
    public static string Cash => Translate("Կանխիկ", "Cash", "Наличные");
    public static string Card => Translate("Քարտով", "Card", "Карта");

    private static string Translate(string hy, string en, string ru) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch { "en" => en, "ru" => ru, _ => hy };
}
