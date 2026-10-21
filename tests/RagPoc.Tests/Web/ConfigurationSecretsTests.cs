using System.Text;
using Microsoft.Extensions.Configuration;
using RagPoc.Web.Services;

namespace RagPoc.Tests.Web;

public sealed class ConfigurationSecretsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ragpoc-config-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private IConfigurationRoot Load(string fileName, string json)
    {
        File.WriteAllText(Path.Combine(_directory, fileName), json, Encoding.UTF8);
        return new ConfigurationBuilder().SetBasePath(_directory).AddJsonFile(fileName).Build();
    }

    [Fact]
    public void An_api_key_in_appsettings_stops_the_app()
    {
        var configuration = Load("appsettings.json", """{ "AI": { "Anthropic": { "Model": "claude-opus-5-5", "ApiKey": "sk-ant-123" } } }""");

        var error = Assert.Throws<InvalidOperationException>(() => ConfigurationSecrets.ThrowIfInJsonFiles(configuration));

        Assert.Contains("AI:Anthropic:ApiKey (in appsettings.json)", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-ant-123", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "ConnectionStrings": { "Db": "x" }, "Db": { "Password": "p" } }""", 2)]
    [InlineData("""{ "AI": { "Anthropic": { "ApiKey": "" } }, "MaxOutputTokens": 2048 }""", 0)]
    public void Only_settings_named_like_secrets_with_a_value_are_reported(string json, int expected) =>
        Assert.Equal(expected, ConfigurationSecrets.FindInJsonFiles(Load("appsettings.Production.json", json)).Count);

    [Fact]
    public void User_secrets_are_allowed_to_hold_keys()
    {
        var configuration = Load("secrets.json", """{ "AI": { "Anthropic": { "ApiKey": "sk-ant-123" } } }""");

        ConfigurationSecrets.ThrowIfInJsonFiles(configuration);
    }

    [Fact]
    public void The_committed_appsettings_files_hold_no_secrets()
    {
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "RagPoc.Web");
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.GetFullPath(web))
            .AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.Development.json", optional: true)
            .Build();

        Assert.Empty(ConfigurationSecrets.FindInJsonFiles(configuration));
    }
}
