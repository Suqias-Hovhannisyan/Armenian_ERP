namespace Retail.Api;

internal sealed class RetailException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public static RetailException Invalid(string message) => new(400, message);
    public static RetailException Missing(string message) => new(404, message);
    public static RetailException Conflict(string message) => new(409, message);
}
