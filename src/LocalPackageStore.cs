using SuperDepot;

namespace SuperDepot.Client;

/// <summary>
/// Filesystem-backed <see cref="IPackageStore"/> for local/offline use.
/// Layout: {root}/packages/{key} (raw zip bytes), {root}/index/{key}.sha256 (digest text).
/// Key may use '/' segments (e.g. demo/score); '..' and absolute forms are rejected.
/// Remote R2 access uses <see cref="R2PackageStore"/> with an explicit config file instead.
/// </summary>
sealed class LocalPackageStore : IPackageStore
{
    readonly string _root;

    public LocalPackageStore(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(Path.Combine(_root, "packages"));
        Directory.CreateDirectory(Path.Combine(_root, "index"));
    }

    string Resolve(string area, string key, string? suffix = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("存储键不能为空", nameof(key));
        var parts = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("存储键含非法路径段", nameof(key));

        var relative = Path.Combine(parts);
        if (suffix != null) relative += suffix;
        var full = Path.GetFullPath(Path.Combine(_root, area, relative));
        var areaRoot = Path.GetFullPath(Path.Combine(_root, area)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(areaRoot, StringComparison.Ordinal))
            throw new ArgumentException("存储键越界", nameof(key));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    public Task<byte[]> DownloadAsync(string key, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var path = Resolve("packages", key);
        if (!File.Exists(path))
            throw new FileNotFoundException("本地存储中找不到该包", path);
        return File.ReadAllBytesAsync(path, token);
    }

    public async Task UploadAsync(string key, byte[] package, CancellationToken token = default)
    {
        var path = Resolve("packages", key);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp, package, token);
        File.Move(temp, path, overwrite: true);
    }

    public async Task UpdateIndexAsync(string key, string sha256, CancellationToken token = default)
    {
        var path = Resolve("index", key, ".sha256");
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temp, sha256 + Environment.NewLine, token);
        File.Move(temp, path, overwrite: true);
    }

    public string? TryReadDigest(string key)
    {
        var path = Resolve("index", key, ".sha256");
        if (!File.Exists(path)) return null;
        return File.ReadAllText(path).Trim();
    }
}
