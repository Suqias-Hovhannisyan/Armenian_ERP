using System.Reflection;
using DbUp;

namespace Retail.DbMigrator;

public static class MigrationRunner
{
    public static string? Run(string connectionString)
    {
        var result = DeployChanges.To.SqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(Assembly.GetExecutingAssembly())
            .WithTransactionPerScript()
            .JournalToSqlTable("dbo", "SchemaVersions")
            .LogToConsole()
            .Build()
            .PerformUpgrade();

        return result.Successful ? null : result.Error?.ToString() ?? "Database migration failed.";
    }
}
