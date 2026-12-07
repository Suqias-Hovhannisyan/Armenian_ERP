using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal static class ModelSchemaRevision
{
    internal static void MapModelSchemaRevision(this WebApplication app, string connectionString)
    {
        app.MapGet("/api/model-editor/schema-revision", async (CancellationToken token) =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            using var command = new SqlCommand("""
                SELECT CONVERT(varchar(64), HASHBYTES('SHA2_256', CONCAT(
                    (SELECT ModelKey, Label, ShowInMenu, LabelEn, LabelRu FROM dbo.CustomModels ORDER BY ModelKey FOR JSON PATH),
                    (SELECT ModelKey, FieldKey, Label, FieldType, TypeKey, FormPosition, TargetModelKey
                     FROM dbo.CustomModelFields ORDER BY ModelKey, FieldKey FOR JSON PATH, INCLUDE_NULL_VALUES),
                    (SELECT ModelKey, FieldKey, Label, FieldType, TypeKey, FormPosition, TargetModelKey
                     FROM dbo.BuiltInModelFields ORDER BY ModelKey, FieldKey FOR JSON PATH, INCLUDE_NULL_VALUES),
                    (SELECT FieldKey, Label, FieldType, FieldTypeKey, FormPosition, TargetModelKey, ManagerCanUse
                     FROM dbo.ProductCustomFields ORDER BY FieldKey FOR JSON PATH, INCLUDE_NULL_VALUES),
                    (SELECT TypeKey, Label, BaseType FROM dbo.ModelFieldTypes ORDER BY TypeKey FOR JSON PATH),
                    (SELECT ModelKey, Rules FROM dbo.ListViewSettings ORDER BY ModelKey FOR JSON PATH)
                )), 2);
                """, connection);
            return new { Revision = (string?)await command.ExecuteScalarAsync(token) };
        }).WithMetadata(new InventoryManagement());
    }
}
