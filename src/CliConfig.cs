using System.Text.Json;
using SuperDepot;

namespace SuperDepot.Client;

/// <summary>
/// Local CLI configuration file. Credentials are read only from this file (or explicit flags);
/// process environment variables are never used for R2 auth.
/// Parsed with JsonDocument so Native AOT / trimmed builds do not need reflection serializers.
/// </summary>
sealed class CliConfig
{
    public string? AccountId { get; init; }
    public string? AccessKeyId { get; init; }
    public string? SecretAccessKey { get; init; }
    public string? Bucket { get; init; }
    public string? Endpoint { get; init; }
    public string? Region { get; init; }

    public static CliConfig Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("找不到配置文件", full);
        var json = File.ReadAllText(full);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("配置文件根节点必须是 JSON 对象");
            return new CliConfig
            {
                AccountId = ReadString(doc.RootElement, "accountId", "AccountId"),
                AccessKeyId = ReadString(doc.RootElement, "accessKeyId", "AccessKeyId"),
                SecretAccessKey = ReadString(doc.RootElement, "secretAccessKey", "SecretAccessKey"),
                Bucket = ReadString(doc.RootElement, "bucket", "Bucket"),
                Endpoint = ReadString(doc.RootElement, "endpoint", "Endpoint"),
                Region = ReadString(doc.RootElement, "region", "Region")
            };
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("配置文件不是合法 JSON: " +
                SecretRedaction.Redact(ex.Message), ex);
        }
    }

    public R2Credentials ToR2Credentials() =>
        R2Credentials.FromConfig(new R2Config
        {
            AccountId = AccountId,
            AccessKeyId = AccessKeyId,
            SecretAccessKey = SecretAccessKey,
            Bucket = Bucket,
            Endpoint = Endpoint,
            Region = Region
        });

    static string? ReadString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"配置字段 {name} 必须是字符串");
            return value.GetString();
        }
        // Case-insensitive fallback for hand-edited files.
        foreach (var prop in root.EnumerateObject())
        {
            foreach (var name in names)
            {
                if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (prop.Value.ValueKind == JsonValueKind.Null) return null;
                if (prop.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException($"配置字段 {prop.Name} 必须是字符串");
                return prop.Value.GetString();
            }
        }
        return null;
    }
}
