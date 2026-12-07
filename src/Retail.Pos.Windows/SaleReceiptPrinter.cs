using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Retail.Pos.Windows;

internal sealed record SalePrintLine(string Name, decimal Quantity, long UnitPriceAmd, long TotalAmd, Retail.Contracts.SaleLinePricing? Pricing);
internal sealed record SalePrintReceipt(Guid Id, long TotalAmd, SalePrintLine[] Lines, string? TestFiscalReference = null);

internal static class SaleReceiptPrinter
{
    internal static string TestFiscalLabel() =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "en" => "Test fiscal receipt:",
            "ru" => "Тестовый фискальный чек:",
            _ => "Թեստային ՀԴՄ կտրոն՝"
        };

    public static Task PrintDefaultAsync(SalePrintReceipt[] sales)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Print(sales, choosePrinter: false);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    public static void Print(SalePrintReceipt[] sales, bool choosePrinter)
    {
        if (sales.Length == 0) return;
        var dialog = new PrintDialog();
        using var queue = choosePrinter ? null : LocalPrintServer.GetDefaultPrintQueue();
        if (choosePrinter)
        {
            if (dialog.ShowDialog() != true) return;
        }
        else
        {
            if (queue is null) throw new InvalidOperationException("A default printer is required.");
            var port = queue.QueuePort?.Name;
            if (string.Equals(port, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(port, "FILE:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The default printer requires manual output selection.");
            dialog.PrintQueue = queue;
        }

        var width = dialog.PrintableAreaWidth;
        var height = dialog.PrintableAreaHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 24 || height <= 24)
            throw new InvalidOperationException("The printer has no usable print area.");

        var document = new FlowDocument
        {
            PageWidth = width,
            PageHeight = height,
            PagePadding = new Thickness(8),
            ColumnWidth = width - 16,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            Foreground = Brushes.Black
        };

        foreach (var sale in sales)
        {
            var section = new Section { Margin = new Thickness(0, 0, 0, 12) };
            section.Blocks.Add(new Paragraph(new Bold(new Run("Վաճառքի ապրանքների անվանացանկ")))
            {
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 4)
            });
            section.Blocks.Add(new Paragraph(new Run($"Վաճառքի ID՝ {sale.Id}")) { Margin = new Thickness(0, 0, 0, 6) });
            if (sale.TestFiscalReference is { } testReference)
                section.Blocks.Add(new Paragraph(new Bold(new Run($"{TestFiscalLabel()} {testReference}"))));
            var table = new Table { CellSpacing = 0 };
            table.Columns.Add(new TableColumn { Width = new GridLength(5, GridUnitType.Star) });
            table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
            table.Columns.Add(new TableColumn { Width = new GridLength(3, GridUnitType.Star) });
            var rows = new TableRowGroup();
            rows.Rows.Add(Row("Ապրանք", "Քանակ", "Վճար, ֏", bold: true));
            foreach (var line in sale.Lines)
            {
                rows.Rows.Add(Row(line.Name, $"{line.Quantity:0.###}", $"{line.TotalAmd:0}", bold: false));
                var unit = line.Pricing?.UnitCode switch
                {
                    "KG" => "կգ", "L" => "լ", "UNIT" => "հատ", _ => line.Pricing?.UnitName
                };
                var details = $"Միավորի գին՝ {line.UnitPriceAmd} ֏" + (unit is null ? "" : $" / {unit}");
                if (line.Pricing is { } pricing)
                    details += $"\nՄինչև զեղչը՝ {pricing.GrossAmd} ֏ · Զեղչ՝ {pricing.DiscountPercent:0.##}% ({pricing.DiscountAmd} ֏)";
                var breakdown = new TableRow();
                breakdown.Cells.Add(new TableCell(new Paragraph(new Run(details))
                {
                    Margin = new Thickness(0, 0, 0, 4),
                    FontSize = 10
                }) { ColumnSpan = 3, Padding = new Thickness(2) });
                rows.Rows.Add(breakdown);
            }
            rows.Rows.Add(Row("Ընդամենը", "", $"{sale.TotalAmd:0}", bold: true));
            table.RowGroups.Add(rows);
            section.Blocks.Add(table);
            document.Blocks.Add(section);
        }

        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, "ArmeniaRetailERP");
    }

    private static TableRow Row(string name, string quantity, string amount, bool bold)
    {
        var row = new TableRow();
        foreach (var text in new[] { name, quantity, amount })
        {
            var paragraph = new Paragraph(new Run(text))
            {
                Margin = new Thickness(0),
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal
            };
            row.Cells.Add(new TableCell(paragraph) { Padding = new Thickness(2) });
        }
        return row;
    }
}
