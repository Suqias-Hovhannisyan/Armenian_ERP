using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed partial class RetailStore
{
    internal static void MapPosRegisters(WebApplication app)
    {
        var registers = app.MapGroup("/api/pos/registers").WithMetadata(new AdminOnly());
        registers.MapGet("/", (RetailStore store, CancellationToken token) => store.ListPosRegistersAsync(token));
        registers.MapPut("/{code}", async (string code, SavePosRegister input, RetailStore store, CancellationToken token) =>
        {
            await store.SavePosRegisterAsync(code, input, token);
            return Results.NoContent();
        });

        app.MapPost("/api/pos/register-sessions", (OpenRegisterSession input, RetailStore store, HttpContext context, CancellationToken token) =>
            store.OpenRegisterAsync(input, AccountInfo.Current(context), token));
        app.MapPost("/api/pos/register-sessions/{id:guid}/close", (Guid id, RetailStore store, HttpContext context, CancellationToken token) =>
            store.CloseRegisterAsync(id, AccountInfo.Current(context), token));
    }

    private static readonly PasswordHasher<string> RegisterPasswords = new();

    private async Task<List<PosRegister>> ListPosRegistersAsync(CancellationToken token)
    {
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("SELECT r.Code,r.Name,r.DeviceModel,s.OpenedAtUtc FROM dbo.PosRegisters r LEFT JOIN dbo.PosRegisterSessions s ON s.RegisterCode=r.Code AND s.ClosedAtUtc IS NULL ORDER BY r.Code;", connection);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<PosRegister>();
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetString(0),reader.GetString(1),reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetDateTimeOffset(3)));
        return rows;
    }

    private async Task SavePosRegisterAsync(string code, SavePosRegister input, CancellationToken token)
    {
        var normalized = RegisterCode.Normalize(code)!;
        var name = input.Name?.Trim();
        var model = input.DeviceModel?.Trim();
        if (name is not { Length: > 0 and <= 100 } || model is { Length: > 100 } ||
            RegisterCode.Normalize(input.Code) != normalized || input.Password is { Length: > 0 and (< 12 or > 128) })
            throw RetailException.Invalid("Enter a valid register name and device model.");

        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            MERGE dbo.PosRegisters WITH (HOLDLOCK) AS target
            USING (SELECT @code AS Code) AS source ON target.Code=source.Code
            WHEN MATCHED THEN UPDATE SET Name=@name,DeviceModel=@model,AccessPasswordHash=COALESCE(@hash,target.AccessPasswordHash)
            WHEN NOT MATCHED THEN INSERT (Code,Name,DeviceModel,AccessPasswordHash) VALUES (@code,@name,@model,@hash);
            """, connection);
        command.Parameters.Add("@code",SqlDbType.VarChar,32).Value = normalized;
        command.Parameters.Add("@name",SqlDbType.NVarChar,100).Value = name;
        command.Parameters.Add("@model",SqlDbType.NVarChar,100).Value = string.IsNullOrEmpty(model) ? DBNull.Value : model;
        command.Parameters.Add("@hash",SqlDbType.NVarChar,500).Value = input.Password is { Length: > 0 }
            ? RegisterPasswords.HashPassword(normalized,input.Password) : DBNull.Value;
        await command.ExecuteNonQueryAsync(token);
    }

    private async Task<RegisterSession> OpenRegisterAsync(OpenRegisterSession input, AccountInfo actor, CancellationToken token)
    {
        var code = RegisterCode.Normalize(input.Code) ?? throw RetailException.Invalid("Enter a register code.");
        if (actor.UserId is not { } userId || input.Password is not { Length: >= 12 and <= 128 })
            throw new RetailException(403, "Register credentials are invalid.");
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var credential = new SqlCommand("SELECT AccessPasswordHash FROM dbo.PosRegisters WHERE Code=@code;", connection);
        credential.Parameters.Add("@code", SqlDbType.VarChar, 32).Value = code;
        if (await credential.ExecuteScalarAsync(token) is not string hash ||
            RegisterPasswords.VerifyHashedPassword(code, hash, input.Password) == PasswordVerificationResult.Failed)
            throw new RetailException(403, "Register credentials are invalid.");

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
        using var current = new SqlCommand("""
            SELECT Id,UserId,OpenedAtUtc FROM dbo.PosRegisterSessions WITH (UPDLOCK,HOLDLOCK)
            WHERE RegisterCode=@code AND ClosedAtUtc IS NULL;
            """, connection, transaction);
        current.Parameters.Add("@code", SqlDbType.VarChar, 32).Value = code;
        RegisterSession? existing = null;
        await using (var reader = await current.ExecuteReaderAsync(token))
        {
            if (await reader.ReadAsync(token))
            {
                if (reader.GetString(1) != userId)
                    throw RetailException.Conflict("This register is already open by another employee.");
                existing = new(reader.GetGuid(0), code, reader.GetDateTimeOffset(2), null);
            }
        }

        if (existing is null)
        {
            var id = Guid.NewGuid();
            using var insert = new SqlCommand("""
                INSERT dbo.PosRegisterSessions(Id,RegisterCode,UserId)
                OUTPUT INSERTED.OpenedAtUtc VALUES (@id,@code,@user);
                """, connection, transaction);
            AddId(insert, "@id", id);
            insert.Parameters.Add("@code", SqlDbType.VarChar, 32).Value = code;
            insert.Parameters.Add("@user", SqlDbType.NVarChar, 450).Value = userId;
            try { existing = new(id, code, (DateTimeOffset)(await insert.ExecuteScalarAsync(token))!, null); }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            { throw RetailException.Conflict("This register is already open."); }
        }

        await transaction.CommitAsync(token);
        return existing;
    }

    private async Task<RegisterSession> CloseRegisterAsync(Guid id, AccountInfo actor, CancellationToken token)
    {
        if (actor.UserId is not { } userId) throw new RetailException(403, "Employee login is required.");
        using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(token);
        using var command = new SqlCommand("""
            DECLARE @now datetimeoffset=SYSUTCDATETIME();
            UPDATE session WITH (UPDLOCK,HOLDLOCK)
            SET ClosedAtUtc=COALESCE(session.ClosedAtUtc,@now),
                NetCashAmd=COALESCE(session.NetCashAmd,(
                    SELECT COALESCE(SUM(CASE WHEN m.Kind='sale' AND r.PaymentMethod='cash' THEN CAST(m.TotalAmd AS decimal(28,0))
                        WHEN m.Kind='return' AND m.RefundPaymentMethod='cash'
                            AND (r.PaymentMethod IS NULL OR r.PaymentMethod<>'test_card')
                            THEN -CAST(m.TotalAmd AS decimal(28,0)) ELSE 0 END),0)
                    FROM dbo.PosReceipts r JOIN dbo.PosReceiptLines l ON l.ReceiptId=r.Id
                    JOIN dbo.StockMovements m ON m.SaleId=l.SaleId
                    WHERE r.RegisterSessionId=session.Id AND m.OccurredAtUtc<=@now
                ))
            OUTPUT INSERTED.RegisterCode,INSERTED.OpenedAtUtc,INSERTED.ClosedAtUtc,INSERTED.NetCashAmd
            FROM dbo.PosRegisterSessions session
            WHERE session.Id=@id AND session.UserId=@user;
            """, connection);
        AddId(command, "@id", id);
        command.Parameters.Add("@user", SqlDbType.NVarChar, 450).Value = userId;
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw RetailException.Missing("Register session not found.");
        return new(id, reader.GetString(0), reader.GetDateTimeOffset(1), reader.GetDateTimeOffset(2), reader.GetDecimal(3));
    }
}
