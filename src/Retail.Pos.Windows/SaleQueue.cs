using System.Net;
using System.Net.Http;

namespace Retail.Pos.Windows;

internal sealed record OfflineCatalog(UserAccount Account, DateTimeOffset VerifiedAt, Product[] Products, Retail.Contracts.ProductPackage[]? Packages = null)
{
    public bool CanSell => Account.Role is "Admin" or "Manager" or "Cashier"
        && DateTimeOffset.UtcNow < VerifiedAt.AddHours(24);
}

internal sealed record QueuedSale(Checkout Checkout, string? Review = null);

internal sealed class SaleQueue(PosApi api, string email)
{
    private readonly string key = LocalState.QueueKey(email);
    private QueuedSale[] entries = api.State.Read<QueuedSale[]>(LocalState.QueueKey(email)) ?? [];

    public int PendingCount => entries.Count(entry => entry.Review is null);

    public IEnumerable<string> Reviews => entries
        .Where(entry => entry.Review is not null)
        .Select(entry => $"{entry.Checkout.RequestId} · {entry.Review}");

    public bool ContainsMark(string mark) => entries.Where(entry => entry.Review is null)
        .SelectMany(entry => entry.Checkout.Items).SelectMany(item => item.Codes)
        .Any(code => code.Split('\u001d')[0] == mark.Split('\u001d')[0]);

    public void RestoreLegacy()
    {
        var legacyKey = LocalState.PendingKey(email);
        var checkout = api.State.Read<Checkout>(legacyKey);
        if (checkout is null) return;
        if (!entries.Any(entry => entry.Checkout.RequestId == checkout.RequestId))
            Save([new QueuedSale(checkout), .. entries]);
        api.State.Delete(legacyKey);
    }

    public void Enqueue(Checkout checkout) => Save([.. entries, new QueuedSale(checkout)]);

    public async Task SyncAsync(Action<Checkout, SaleReceipt> confirmed)
    {
        foreach (var entry in entries.Where(entry => entry.Review is null).ToArray())
        {
            SaleReceipt receipt;
            try { receipt = await api.Sell(entry.Checkout); }
            catch (HttpRequestException ex) when (ex.StatusCode is
                HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                Review(entry, ex.Message);
                continue;
            }

            var items = entry.Checkout.Items;
            if (receipt.Id == Guid.Empty || receipt.Lines?.Length != items.Length ||
                items.Any(item => !receipt.Lines.Any(line => line.ProductId == item.Product.Id && line.Quantity == item.Quantity)))
                throw new InvalidOperationException("Սերվերի հաստատումը թերի է։ Վաճառքը մնացել է հերթում։");

            var localTotal = items.Sum(item => item.Total);
            if (receipt.TotalAmd != localTotal)
                Review(entry, $"Վաճառք {receipt.Id} · տեղային գումար՝ {localTotal:0} ֏, սերվերի գումար՝ {receipt.TotalAmd} ֏։");
            else
                Save(entries.Where(candidate => candidate != entry).ToArray());

            confirmed(entry.Checkout, receipt);
        }
    }

    private void Review(QueuedSale entry, string message) =>
        Save(entries.Select(candidate => candidate == entry ? entry with { Review = message } : candidate).ToArray());

    private void Save(QueuedSale[] next)
    {
        api.State.Save(key, next);
        entries = next;
    }
}
