using System.Globalization;
using System.Text;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using Microsoft.VisualBasic.FileIO;

namespace Retail.Admin.Components.Pages;

public partial class Home
{
    [Inject] private IJSRuntime Js { get; set; } = default!;
    private const string CsvHeader = "Sku,Name,UnitPriceAmd,CategoryId,UnitId,Barcode,DataMatrix,AtgCode,Gtin,RequiresMarking,CostPriceAmd";
    private sealed record ImportRow(string Sku, string Name, long UnitPriceAmd, Guid? CategoryId, Guid? UnitId,
        string Barcode, string DataMatrix, string AtgCode, string Gtin, bool RequiresMarking, decimal? CostPriceAmd);
    private sealed record ImportResult(int Created, int Skipped);

    private Task ExportCsvAsync(bool selectedOnly) => RunAsync(async () =>
    {
        var csv = new StringBuilder(CsvHeader).Append("\r\n");
        foreach (var p in (products ?? []).Where(p => !selectedOnly || selectedIds.Contains(p.Id)))
            csv.AppendJoin(',', QuoteCell(p.Sku), QuoteCell(p.Name), p.UnitPriceAmd.ToString("0", CultureInfo.InvariantCulture),
                p.CategoryId?.ToString() ?? "", p.UnitId?.ToString() ?? "", QuoteCell(p.Barcode ?? ""),
                QuoteCell(p.DataMatrix ?? ""), QuoteCell(p.AtgCode ?? ""), QuoteCell(p.Gtin ?? ""), p.RequiresMarking ? "true" : "",
                p.CostPriceAmd?.ToString(CultureInfo.InvariantCulture) ?? "").Append("\r\n");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("\uFEFF" + csv.ToString()));
        using var reference = new DotNetStreamReference(stream);
        try
        {
            await using var module = await Js.InvokeAsync<IJSObjectReference>("import", "./catalog-download.js");
            await module.InvokeVoidAsync("download", reference);
        }
        catch (JSException) { error = T("CSV արտահանումը ձախողվեց։"); }
    });

    private static bool NeedsPrefix(string value) =>
        value.StartsWith('\'') || (value.TrimStart() is { Length: > 0 } trimmed && "=+-@".Contains(trimmed[0]));

    private static string QuoteCell(string value)
    {
        if (NeedsPrefix(value)) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string ReadCell(string value) =>
        value.StartsWith('\'') && NeedsPrefix(value[1..]) ? value[1..] : value;

    private Task ImportCsvAsync(InputFileChangeEventArgs args) => RunAsync(async () =>
    {
        const int maxBytes = 2 * 1024 * 1024;
        if (args.File.Size > maxBytes) throw new RetailValidationException(T("CSV ֆայլի սահմանաչափը 2 ՄԲ է։"));
        using var buffer = new MemoryStream();
        try
        {
            await using var upload = args.File.OpenReadStream(maxBytes);
            await upload.CopyToAsync(buffer);
        }
        catch (IOException) { throw new RetailValidationException(T("CSV ֆայլը չհաջողվեց կարդալ։")); }
        buffer.Position = 0;
        using var parser = new TextFieldParser(buffer, new UTF8Encoding(false, true)) { TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        var rows = new List<ImportRow>();
        try
        {
            var header = parser.ReadFields();
            var comparer = StringComparer.OrdinalIgnoreCase;
            var known = CsvHeader.Split(',');
            if (header is null || header.Distinct(comparer).Count() != header.Length ||
                header.Except(known, comparer).Any() || known.Take(3).Except(header, comparer).Any())
                throw new RetailValidationException(T("Ստուգիր CSV սյունակների վերնագրերը։"));
            var columns = header.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index, comparer);
            while (!parser.EndOfData)
            {
                var line = parser.LineNumber;
                var fields = parser.ReadFields()!;
                string Cell(string name) => columns.TryGetValue(name, out var i) ? ReadCell(fields[i]) : "";
                bool marked = false;
                decimal cost = 0;
                if (fields.Length != header.Length || !long.TryParse(Cell("UnitPriceAmd"), NumberStyles.None, CultureInfo.InvariantCulture, out var price)
                    || (Cell("CostPriceAmd").Length > 0 && !decimal.TryParse(Cell("CostPriceAmd"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out cost))
                    || !ReadId(Cell("CategoryId"), out var category) || !ReadId(Cell("UnitId"), out var unit)
                    || (!string.IsNullOrWhiteSpace(Cell("RequiresMarking")) && !bool.TryParse(Cell("RequiresMarking"), out marked)))
                    throw new RetailValidationException(T("Ստուգիր CSV ֆայլի {0} տողը։", line));
                rows.Add(new(Cell("Sku"), Cell("Name"), price, category, unit, Cell("Barcode"),
                    Cell("DataMatrix"), Cell("AtgCode"), Cell("Gtin"), marked, Cell("CostPriceAmd").Length == 0 ? null : cost));
                if (rows.Count > 1000) throw new RetailValidationException(T("Ընտրիր 1–1000 ապրանք պարունակող CSV ֆայլ։"));
            }
        }
        catch (MalformedLineException ex) { throw new RetailValidationException(T("Ստուգիր CSV ֆայլի {0} տողը։", ex.LineNumber)); }
        catch (DecoderFallbackException) { throw new RetailValidationException(T("CSV ֆայլը չհաջողվեց կարդալ։")); }
        if (rows.Count == 0) throw new RetailValidationException(T("Ընտրիր 1–1000 ապրանք պարունակող CSV ֆայլ։"));
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PostAsJsonAsync("/api/products/import", new { requestId = Guid.NewGuid(), rows });
        await EnsureSuccessAsync(response);
        var result = await response.Content.ReadFromJsonAsync<ImportResult>() ?? throw new System.Text.Json.JsonException();
        message = T("Ավելացվել է՝ {0}, բաց է թողնվել՝ {1}։", result.Created, result.Skipped);
        await RefreshAfterPostingAsync();
    });

    private static bool ReadId(string value, out Guid? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!Guid.TryParse(value, out var parsed)) return false;
        id = parsed;
        return true;
    }
}
