using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace CardControl.Infrastructure.Crypto;

public sealed class BankKeyOptions
{
    public const string SectionName = "Crypto";

    /// <summary>Private keys (PKCS#8 PEM) the partner may encrypt to, looked up by the JWE <c>kid</c> header.</summary>
    public List<BankKeyEntry> Keys { get; set; } = [];
}

public sealed class BankKeyEntry
{
    public string Kid { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
}

public interface IBankKeyProvider
{
    bool TryGetPrivateKey(string kid, out RSA key);
}

/// <summary>Loads the bank's private keys once at start-up. A missing or weak key stops the app, rather than failing per request.</summary>
public sealed class BankKeyProvider : IBankKeyProvider, IDisposable
{
    private readonly Dictionary<string, RSA> _keys = new(StringComparer.Ordinal);

    public BankKeyProvider(IOptions<BankKeyOptions> options)
    {
        foreach (var entry in options.Value.Keys)
        {
            if (string.IsNullOrWhiteSpace(entry.Kid) || string.IsNullOrWhiteSpace(entry.PrivateKeyPath))
                throw new InvalidOperationException("Each Crypto:Keys entry needs a Kid and a PrivateKeyPath.");
            var path = Resolve(entry.PrivateKeyPath);
            if (!File.Exists(path))
                throw new InvalidOperationException(
                    $"Private key file '{entry.PrivateKeyPath}' not found. Create it with: dotnet run tools/jwe-tool.cs -- keygen");

            var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(path));
            if (rsa.KeySize < 2048)
            {
                rsa.Dispose();
                throw new InvalidOperationException($"Key '{entry.Kid}' is smaller than 2048 bits.");
            }
            _keys[entry.Kid] = rsa;
        }

        if (_keys.Count == 0)
            throw new InvalidOperationException("No bank private keys configured (Crypto:Keys).");
    }

    // A relative path is tried against the working directory, then each parent of it and of the app folder, so the
    // default ".dev-keys/..." works whether the API is started from starter/, src/CardControl.Api or bin/.
    private static string Resolve(string path)
    {
        if (Path.IsPathRooted(path)) return path;

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, path);
                if (File.Exists(candidate)) return candidate;
            }

        return path;
    }

    public bool TryGetPrivateKey(string kid, out RSA key) => _keys.TryGetValue(kid, out key!);

    public void Dispose()
    {
        foreach (var key in _keys.Values) key.Dispose();
    }
}
