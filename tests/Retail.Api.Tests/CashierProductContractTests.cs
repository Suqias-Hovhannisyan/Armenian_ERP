using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Retail.Contracts;
using Retail.DbMigrator;
using Testcontainers.MsSql;
using Xunit;

namespace Retail.Api.Tests;

public sealed class CashierProductContractTests
{
    private const string AdminToken = "xUnit-admin-token-for-retail-api-tests-012345";
    private const string ManagerToken = "xUnit-manager-token-for-retail-api-tests-012345";
    private const string CashierToken = "xUnit-cashier-token-for-retail-api-tests-012345";

    [Fact]
    public async Task CashierListAndBarcodeLookupDoNotExposeCost()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();
        await container.StartAsync(cancellationToken);

        var masterConnection = new SqlConnectionStringBuilder(container.GetConnectionString())
        {
            InitialCatalog = "master"
        };
        await using (var connection = new SqlConnection(masterConnection.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var createDatabase = new SqlCommand("CREATE DATABASE RetailContractTests;", connection);
            await createDatabase.ExecuteNonQueryAsync(cancellationToken);
        }

        var databaseConnection = new SqlConnectionStringBuilder(container.GetConnectionString())
        {
            InitialCatalog = "RetailContractTests"
        }.ConnectionString;
        Assert.Null(MigrationRunner.Run(databaseConnection));

        using var environment = new TestEnvironment(
            ("ConnectionStrings__Retail", databaseConnection),
            ("RetailAccess__AdminToken", AdminToken),
            ("RetailAccess__ManagerToken", ManagerToken),
            ("RetailAccess__CashierToken", CashierToken));
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var anonymousResponse = await client.GetAsync("/api/products", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using var create = Authorized(HttpMethod.Post, "/api/products", ManagerToken);
        create.Content = JsonContent.Create(new
        {
            requestId = Guid.NewGuid(),
            sku = "CONTRACT-" + Guid.NewGuid().ToString("N"),
            name = "Cost visibility test",
            unitPriceAmd = 250,
            costPriceAmd = 80
        });
        using var createResponse = await client.SendAsync(create, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var product = await createResponse.Content.ReadFromJsonAsync<Product>(cancellationToken);
        Assert.NotNull(product);

        var barcode = "CONTRACT" + Guid.NewGuid().ToString("N");
        using var updateIdentifiers = Authorized(
            HttpMethod.Put, $"/api/products/{product.Id}/identifiers", AdminToken);
        updateIdentifiers.Content = JsonContent.Create(new
        {
            barcode,
            gtin = (string?)null,
            atgCode = (string?)null,
            requiresMarking = false
        });
        using var updateResponse = await client.SendAsync(updateIdentifiers, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, updateResponse.StatusCode);

        using var managerRequest = Authorized(HttpMethod.Get, "/api/products", ManagerToken);
        using var managerResponse = await client.SendAsync(managerRequest, cancellationToken);
        managerResponse.EnsureSuccessStatusCode();
        using var managerJson = JsonDocument.Parse(await managerResponse.Content.ReadAsStringAsync(cancellationToken));
        var managerProduct = managerJson.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == product.Id);
        Assert.Equal(80, managerProduct.GetProperty("costPriceAmd").GetDecimal());

        using var cashierListRequest = Authorized(HttpMethod.Get, "/api/products", CashierToken);
        using var cashierListResponse = await client.SendAsync(cashierListRequest, cancellationToken);
        cashierListResponse.EnsureSuccessStatusCode();
        using var cashierListJson = JsonDocument.Parse(await cashierListResponse.Content.ReadAsStringAsync(cancellationToken));
        var cashierProduct = cashierListJson.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == product.Id);
        Assert.False(cashierProduct.TryGetProperty("costPriceAmd", out _));
        Assert.Equal(250, cashierProduct.GetProperty("unitPriceAmd").GetInt64());

        using var cashierLookupRequest = Authorized(
            HttpMethod.Get, $"/api/products/by-barcode/{barcode}", CashierToken);
        using var cashierLookupResponse = await client.SendAsync(cashierLookupRequest, cancellationToken);
        cashierLookupResponse.EnsureSuccessStatusCode();
        using var cashierLookupJson = JsonDocument.Parse(await cashierLookupResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(cashierLookupJson.RootElement.TryGetProperty("costPriceAmd", out _));
        Assert.Equal(product.Id, cashierLookupJson.RootElement.GetProperty("id").GetGuid());
    }

    private sealed class TestEnvironment : IDisposable
    {
        private readonly Dictionary<string, string?> previousValues = new();

        public TestEnvironment(params (string Key, string Value)[] values)
        {
            foreach (var (key, value) in values)
            {
                previousValues[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, value) in previousValues)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}
