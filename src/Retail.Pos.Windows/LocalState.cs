using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Retail.Pos.Windows;

internal sealed class LocalState(Uri server)
{
    private readonly string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ArmeniaRetailERP", "Pos", Hash(server.AbsoluteUri));

    public static string QueueKey(string email) => "sales-" + Hash(email.ToUpperInvariant());

    public static string PendingKey(string email) => "checkout-" + Hash(email.ToUpperInvariant());

    public T? Read<T>(string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path)) return default;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("Տեղային տվյալները վնասված են։"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save<T>(string name, T value)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            using (var output = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                output.Write(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                output.Flush(flushToDisk: true);
            }
            File.Move(path + ".tmp", path, true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Delete(string name)
    {
        var path = Path.Combine(directory, name);
        if (Directory.Exists(directory)) File.Delete(path);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
