using SuperDepot;

namespace SuperDepot.Client;

/// <summary>
/// Filesystem store with the same object keys as R2:
/// definitions/{key}.json, packages/{key}/{version}, index/{key}/{version}.sha256,
/// catalog/packages.json, catalog/versions/{key}.json,
/// history/packages/{key}/{version}, history/index/{key}/{version}.sha256.
/// Creates are exclusive. Catalog and history puts may replace.
/// </summary>
sealed class LocalPackageStore : IObjectStore
{
    readonly string _root;

    public LocalPackageStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("存储目录不能为空", nameof(root));
        _root = Path.GetFullPath(root);
    }

    public Task<ObjectRead> ReadAsync(string objectKey, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path;
        try { path = Map(objectKey); }
        catch (ArgumentException ex)
        {
            return Task.FromResult(new ObjectRead(ObjectReadStatus.Failed, null, ex.Message));
        }
        if (!File.Exists(path))
            return Task.FromResult(new ObjectRead(ObjectReadStatus.Missing, null, null));
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return Task.FromResult(new ObjectRead(ObjectReadStatus.Failed, null, "禁止链接"));
            return Task.FromResult(new ObjectRead(ObjectReadStatus.Found, File.ReadAllBytes(path), null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new ObjectRead(ObjectReadStatus.Failed, null, ex.Message));
        }
    }

    public Task<ObjectWrite> CreateAsync(string objectKey, byte[] content, string mediaType,
        CancellationToken token = default) =>
        WriteFileAsync(objectKey, content, overwrite: false, token);

    public Task<ObjectWrite> PutAsync(string objectKey, byte[] content, string mediaType,
        CancellationToken token = default) =>
        WriteFileAsync(objectKey, content, overwrite: true, token);

    public Task<ObjectDelete> DeleteAsync(string objectKey, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path;
        try { path = Map(objectKey); }
        catch (ArgumentException ex)
        {
            return Task.FromResult(new ObjectDelete(ObjectDeleteStatus.Failed, ex.Message));
        }
        if (!File.Exists(path))
            return Task.FromResult(new ObjectDelete(ObjectDeleteStatus.Missing, null));
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return Task.FromResult(new ObjectDelete(ObjectDeleteStatus.Failed, "禁止链接"));
            File.Delete(path);
            return Task.FromResult(new ObjectDelete(ObjectDeleteStatus.Deleted, null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new ObjectDelete(ObjectDeleteStatus.Failed, ex.Message));
        }
    }

    async Task<ObjectWrite> WriteFileAsync(string objectKey, byte[] content, bool overwrite,
        CancellationToken token)
    {
        if (content is null) throw new ArgumentNullException(nameof(content));
        string path;
        try { path = Map(objectKey); }
        catch (ArgumentException ex)
        {
            return new ObjectWrite(ObjectWriteStatus.Failed, ex.Message);
        }
        if (!overwrite && File.Exists(path))
            return new ObjectWrite(ObjectWriteStatus.Exists, null);

        var parent = Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ObjectWrite(ObjectWriteStatus.Failed, "无法创建对象目录：" + ex.Message);
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, content, token).ConfigureAwait(false);
            if (overwrite)
                File.Move(temp, path, overwrite: true);
            else
                File.Move(temp, path, overwrite: false);
            return new ObjectWrite(ObjectWriteStatus.Created, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            if (!overwrite && File.Exists(path))
                return new ObjectWrite(ObjectWriteStatus.Exists, null);
            var blocked = ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
                          Directory.Exists(path);
            var detail = blocked
                ? "路径被已有文件占用。旧版无版本对象不能当作版本包或索引：" + ex.Message
                : ex.Message;
            return new ObjectWrite(ObjectWriteStatus.Failed, detail);
        }
    }

    string Map(string objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey) || objectKey.IndexOf('\\') >= 0)
            throw new ArgumentException("对象键不合法", nameof(objectKey));
        var parts = objectKey.Split('/');
        if (parts.Length == 0 || parts.Any(p => p.Length == 0 || p is "." or ".." ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("对象键不合法", nameof(objectKey));

        var full = Path.GetFullPath(Path.Combine(_root, Path.Combine(parts)));
        var root = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.Ordinal))
            throw new ArgumentException("对象键越界", nameof(objectKey));
        return full;
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
