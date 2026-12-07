using System.Data;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapPosRegisters(WebApplication app)
    {
        var registers = app.MapGroup("/api/pos/registers").WithMetadata(new AdminOnly());
        registers.MapGet("/", (RetailStore store, CancellationToken token) => store.ListPosRegistersAsync(token));
        registers.MapPut("/{code}", async (string code, PosRegister input, RetailStore store, CancellationToken token) =>
        {
            await store.SavePosRegisterAsync(code, input, token);
            return Results.NoContent();
        });
    }

    private async Task<List<PosRegister>> ListPosRegistersAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("SELECT Code,Name,DeviceModel FROM dbo.PosRegisters ORDER BY Code;", connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<PosRegister>();
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetString(0),reader.GetString(1),reader.IsDBNull(2) ? null : reader.GetString(2)));
        return rows;
    }

    private async Task SavePosRegisterAsync(string code, PosRegister input, CancellationToken token)
    {
        var normalized = RegisterCode.Normalize(code)!;
        var name = input.Name?.Trim();
        var model = input.DeviceModel?.Trim();
        if (name is not { Length: > 0 and <= 100 } || model is { Length: > 100 } ||
            RegisterCode.Normalize(input.Code) != normalized)
            throw RetailException.Invalid("Enter a valid register name and device model.");

        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            MERGE dbo.PosRegisters WITH (HOLDLOCK) AS target
            USING (SELECT @code AS Code) AS source ON target.Code=source.Code
            WHEN MATCHED THEN UPDATE SET Name=@name,DeviceModel=@model
            WHEN NOT MATCHED THEN INSERT (Code,Name,DeviceModel) VALUES (@code,@name,@model);
            """, connection);
        command.Parameters.Add("@code",SqlDbType.VarChar,32).Value = normalized;
        command.Parameters.Add("@name",SqlDbType.NVarChar,100).Value = name;
        command.Parameters.Add("@model",SqlDbType.NVarChar,100).Value = string.IsNullOrEmpty(model) ? DBNull.Value : model;
        await command.ExecuteNonQueryAsync(token);
    }
}
