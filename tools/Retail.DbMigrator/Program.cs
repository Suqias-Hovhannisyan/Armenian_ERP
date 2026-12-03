using System.Reflection;
using DbUp;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Retail");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Set ConnectionStrings__Retail before running database migrations.");
    return 2;
}

var upgrader = DeployChanges.To.SqlDatabase(connectionString)
    .WithScriptsEmbeddedInAssembly(Assembly.GetExecutingAssembly())
    .WithTransactionPerScript()
    .JournalToSqlTable("dbo", "SchemaVersions")
    .LogToConsole()
    .Build();

var result = upgrader.PerformUpgrade();
if (!result.Successful)
{
    Console.Error.WriteLine(result.Error);
    return 1;
}

Console.WriteLine("Database migrations are up to date.");
return 0;
