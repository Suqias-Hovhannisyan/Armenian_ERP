using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Retail.Contracts;

namespace Retail.Admin.Components.Pages;

public partial class ModelEditor
{
    private const string CatalogPath = "/api/model-editor/models";
    private const string BuiltInPrefix = "system:";
    private ConfigurableModel[] catalogModels = [];
    private BuiltInModel[] builtInModels = [];
    private BuiltInModel? SelectedBuiltIn => builtInModels.FirstOrDefault(model => BuiltInPrefix + model.Key == catalogModelKey);
    private ModelRecord[] catalogRecords = [];
    private string catalogModelKey = "";
    private string targetModelKey = "";
    private string modelKey = "";
    private string modelLabel = "";
    private string newLabelEn = "", newLabelRu = "";
    private string editLabelEn = "", editLabelRu = "";
    private string recordName = "";

    private Task CreateModelAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        var key = modelKey.Trim();
        using var response = await client.PostAsJsonAsync(CatalogPath, new { key, label = modelLabel.Trim(), labelEn = newLabelEn, labelRu = newLabelRu });
        response.EnsureSuccessStatusCode();
        catalogModelKey = targetModelKey = key;
        modelKey = modelLabel = recordName = newLabelEn = newLabelRu = "";
        await ReloadCatalogAsync(client);
        LoadTranslationInputs();
        message = T("Մոդելը ստեղծվել է։");
    });

    private async Task ReloadCatalogAsync(HttpClient client)
    {
        catalogModels = await client.GetFromJsonAsync<ConfigurableModel[]>(CatalogPath) ?? [];
        builtInModels = await client.GetFromJsonAsync<BuiltInModel[]>("/api/model-editor/built-in-models") ?? [];
        if (SelectedBuiltIn is null && !catalogModels.Any(model => model.Key == catalogModelKey)) catalogModelKey = "";
        await LoadRecordsAsync(client);
    }

    private Task SelectCatalogAsync(ChangeEventArgs args) => RunAsync(async () =>
    {
        catalogModelKey = args.Value?.ToString() ?? "";
        recordName = "";
        LoadTranslationInputs();
        using var client = await Sessions.CreateClientAsync(SessionId);
        await LoadRecordsAsync(client);
    });

    private void LoadTranslationInputs()
    {
        var selected = catalogModels.FirstOrDefault(model => model.Key == catalogModelKey);
        editLabelEn = selected?.LabelEn ?? "";
        editLabelRu = selected?.LabelRu ?? "";
    }

    private Task SaveTranslationsAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PutAsJsonAsync(
            $"{CatalogPath}/{Uri.EscapeDataString(catalogModelKey)}/translations",
            new { labelEn = editLabelEn, labelRu = editLabelRu });
        response.EnsureSuccessStatusCode();
        await ReloadCatalogAsync(client);
        LoadTranslationInputs();
        message = T("Թարգմանությունները պահպանվել են։");
    });

    private async Task LoadRecordsAsync(HttpClient client)
    {
        catalogRecords = [];
        if (catalogModelKey.Length > 0 && SelectedBuiltIn is null)
        {
            catalogRecords = await client.GetFromJsonAsync<ModelRecord[]>($"{CatalogPath}/{catalogModelKey}/records") ?? [];
        }
    }

    private Task CreateRecordAsync() => RunAsync(async () =>
    {
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PostAsJsonAsync($"{CatalogPath}/{catalogModelKey}/records",
            new { name = recordName.Trim() });
        response.EnsureSuccessStatusCode();
        recordName = "";
        await LoadRecordsAsync(client);
        message = T("Գրառումն ավելացվել է։");
    });

    private Task DeleteCatalogRecordAsync(ModelRecord record) => RunAsync(async () =>
    {
        if (!await Js.InvokeAsync<bool>("confirm", T("Ջնջե՞լ «{0}»-ը։", record.Name))) return;
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.DeleteAsync($"{CatalogPath}/{catalogModelKey}/records/{record.Id:D}");
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            error = T("Ջնջել հնարավոր չէ․ գրառումն օգտագործվում է։");
            return;
        }
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();

        catalogRecords = catalogRecords.Where(item => item.Id != record.Id).ToArray();
        message = T("«{0}»-ը ջնջված է։", record.Name);
    });

    private Task ToggleModelMenuAsync() => RunAsync(async () =>
    {
        var model = catalogModels.Single(item => item.Key == catalogModelKey);
        using var client = await Sessions.CreateClientAsync(SessionId);
        using var response = await client.PutAsJsonAsync($"/api/model-editor/models/{model.Key}/menu",
            new { showInMenu = !model.ShowInMenu });
        response.EnsureSuccessStatusCode();
        // Reload the server-rendered sidebar while retaining the selected model.
        Navigation.NavigateTo($"/model-editor?selectedModel={Uri.EscapeDataString(model.Key)}", forceLoad: true);
    });
}
