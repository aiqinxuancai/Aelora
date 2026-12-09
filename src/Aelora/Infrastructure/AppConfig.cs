namespace Aelora.Infrastructure;

public static class AppConfig
{
    public static string? Get(IConfiguration config, string key, string legacyKey)
    {
        var value = config[key];
        return !string.IsNullOrWhiteSpace(value) ? value : config[legacyKey];
    }

    public static string? GetEnvironmentVariable(string key, string legacyKey)
    {
        var value = Environment.GetEnvironmentVariable(key);
        return !string.IsNullOrWhiteSpace(value) ? value : Environment.GetEnvironmentVariable(legacyKey);
    }

    public static (string? Value, string? SourceKey) GetWithSource(IConfiguration config, string key, string legacyKey)
    {
        var value = config[key];
        if (!string.IsNullOrWhiteSpace(value)) return (value, key);
        var legacyValue = config[legacyKey];
        return (legacyValue, string.IsNullOrWhiteSpace(legacyValue) ? null : legacyKey);
    }
}
