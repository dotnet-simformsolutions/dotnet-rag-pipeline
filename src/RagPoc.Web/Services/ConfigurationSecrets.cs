using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration.Json;

namespace RagPoc.Web.Services;

/// <summary>
/// appsettings*.json files are committed to source control, so they must never hold secrets. This check stops the
/// app at startup if one does, and says where the value belongs instead: user-secrets in development, environment
/// variables or a secrets manager (e.g. Azure Key Vault) in production.
/// </summary>
public static partial class ConfigurationSecrets
{
    /// <summary>Returns the secret-looking settings (by key name) that have a value in an appsettings JSON file.</summary>
    public static IReadOnlyList<string> FindInJsonFiles(IConfigurationRoot configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var found = new List<string>();
        // User-secrets are a JSON file too (secrets.json, outside the repository), so only appsettings files are checked.
        foreach (var provider in configuration.Providers.OfType<JsonConfigurationProvider>())
        {
            var file = Path.GetFileName(provider.Source.Path ?? string.Empty);
            if (!file.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var key in AllKeys(provider, parentPath: null))
            {
                // Any segment counts, so "ConnectionStrings:Main" is caught as well as "AI:Anthropic:ApiKey".
                if (key.Split(':').Any(SecretName().IsMatch) && provider.TryGet(key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    found.Add($"{key} (in {file})");
                }
            }
        }

        return found;
    }

    /// <summary>Throws if any secret is stored in an appsettings JSON file.</summary>
    public static void ThrowIfInJsonFiles(IConfigurationRoot configuration)
    {
        var found = FindInJsonFiles(configuration);
        if (found.Count > 0)
        {
            throw new InvalidOperationException(
                $"Secrets must not be stored in appsettings files, which are committed to source control: {string.Join(", ", found)}. " +
                "Use user-secrets in development (dotnet user-secrets set \"AI:Anthropic:ApiKey\" \"…\" --project src/RagPoc.Web), " +
                "and environment variables or a secrets manager in production.");
        }
    }

    private static IEnumerable<string> AllKeys(IConfigurationProvider provider, string? parentPath)
    {
        foreach (var child in provider.GetChildKeys([], parentPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = parentPath is null ? child : $"{parentPath}:{child}";
            yield return path;
            foreach (var descendant in AllKeys(provider, path))
            {
                yield return descendant;
            }
        }
    }

    // Whole-segment "Key" plus the common key names (ApiKey, AccessKey, PrivateKey, AccountKey, SasKey); not every name
    // ending in "key" (PartitionKey, SortKey are ordinary settings).
    [GeneratedRegex(@"(^key$|(api|access|private|account|sas|signing|encryption)[_-]?key|secret|password|passphrase|pwd|token|credentials?|connection[_-]?strings?)$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();
}
