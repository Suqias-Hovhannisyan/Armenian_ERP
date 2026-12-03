using Retail.DbMigrator;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Retail");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Set ConnectionStrings__Retail before running database migrations.");
    return 2;
}

var error = MigrationRunner.Run(connectionString);
if (error is not null)
{
    Console.Error.WriteLine(error);
    return 1;
}

Console.WriteLine("Database migrations are up to date.");
return 0;
