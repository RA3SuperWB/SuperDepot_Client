using System.Reflection;
using SuperDepot;
using SuperDepot.Client;

return await RunAsync(args);

static async Task<int> RunAsync(string[] args)
{
    if (args.Length == 0 || IsHelp(args[0]))
    {
        PrintHelp();
        return args.Length == 0 ? 2 : 0;
    }

    if (args[0] is "version" or "--version" or "-V")
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        Console.WriteLine($"superdepot-cli {version}");
        Console.WriteLine($"runtime {Environment.Version} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription})");
        return 0;
    }

    try
    {
        return args[0] switch
        {
            "validate" => CmdValidate(args[1..]),
            "import" => CmdImport(args[1..]),
            "publish" => await CmdPublishAsync(args[1..]),
            "get" => await CmdGetAsync(args[1..]),
            _ => FailUsage($"未知命令: {args[0]}")
        };
    }
    catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException
        or UnauthorizedAccessException or IOException or InvalidOperationException)
    {
        Console.Error.WriteLine($"错误: {ex.Message}");
        return 1;
    }
}

static int CmdValidate(string[] args)
{
    if (args.Length != 1) return FailUsage("用法: superdepot-cli validate <package.zip>");
    var package = ReadPackage(args[0]);
    return Report(Depot.Validate(package), "校验通过");
}

static int CmdImport(string[] args)
{
    if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2)
        return FailUsage("用法: superdepot-cli import <package.zip> <destination> [--sha256 <hex>]");
    options.TryGetValue("sha256", out var sha);
    var package = ReadPackage(positional[0]);
    EnsureParentDirectory(positional[1]);
    return Report(Depot.Import(package, positional[1], sha), $"已导入到 {Path.GetFullPath(positional[1])}");
}

static async Task<int> CmdPublishAsync(string[] args)
{
    if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1 ||
        !options.TryGetValue("store", out var storeRoot) || !options.TryGetValue("key", out var key))
        return FailUsage("用法: superdepot-cli publish <package.zip> --store <dir> --key <key>");
    var package = ReadPackage(positional[0]);
    var store = new LocalPackageStore(storeRoot);
    var result = await Depot.PublishAsync(store, key, package);
    if (!result.IsValid) return Report(result, null);
    var digest = store.TryReadDigest(key);
    Console.WriteLine($"已发布 key={key}" + (digest is null ? "" : $" sha256={digest}"));
    Console.WriteLine($"本地存储: {Path.GetFullPath(storeRoot)}");
    return 0;
}

static async Task<int> CmdGetAsync(string[] args)
{
    if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2 ||
        !options.TryGetValue("store", out var storeRoot))
        return FailUsage("用法: superdepot-cli get <key> <destination> --store <dir> [--sha256 <hex>]");
    options.TryGetValue("sha256", out var sha);
    var store = new LocalPackageStore(storeRoot);
    sha ??= store.TryReadDigest(positional[0]);
    EnsureParentDirectory(positional[1]);
    var result = await Depot.DownloadAndImportAsync(store, positional[0], positional[1], sha);
    return Report(result, $"已拉取并导入到 {Path.GetFullPath(positional[1])}");
}

static void EnsureParentDirectory(string destination)
{
    var parent = Directory.GetParent(Path.GetFullPath(destination));
    if (parent != null && !parent.Exists)
        Directory.CreateDirectory(parent.FullName);
}

static byte[] ReadPackage(string path)
{
    var full = Path.GetFullPath(path);
    if (!File.Exists(full)) throw new FileNotFoundException("找不到包文件", full);
    return File.ReadAllBytes(full);
}

static int Report(ValidationResult result, string? success)
{
    if (result.IsValid)
    {
        if (success != null) Console.WriteLine(success);
        return 0;
    }
    foreach (var error in result.Errors)
    {
        var where = string.IsNullOrEmpty(error.Path) ? "" : $" ({error.Path})";
        Console.Error.WriteLine($"{error.Code}{where}: {error.Reason}");
    }
    return 1;
}

static bool TryParseOptions(string[] args, out List<string> positional,
    out Dictionary<string, string> options)
{
    positional = new List<string>();
    options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Length; i++)
    {
        var arg = args[i];
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            var name = arg[2..];
            if (name.Length == 0 || i + 1 >= args.Length)
            {
                FailUsage($"选项 {arg} 需要一个参数");
                return false;
            }
            options[name] = args[++i];
            continue;
        }
        if (arg.StartsWith('-'))
        {
            FailUsage($"不支持的短选项: {arg}");
            return false;
        }
        positional.Add(arg);
    }
    return true;
}

static bool IsHelp(string value) =>
    value is "help" or "-h" or "--help" or "/?";

static int FailUsage(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine("运行 superdepot-cli --help 查看用法。");
    return 2;
}

static void PrintHelp()
{
    Console.WriteLine(
@"SuperDepot CLI — 基于 SuperDepot C# SDK 的跨平台客户端（Windows / macOS）

用法:
  superdepot-cli <command> [options]

命令:
  validate <package.zip>
      校验本地包（不写入磁盘、不上传）。

  import <package.zip> <destination> [--sha256 <hex>]
      校验并导入到目标新目录（仅解压 luaDir 内的 .lua）。

  publish <package.zip> --store <dir> --key <key>
      校验后写入本地文件系统存储（离线 / 开发用）。

  get <key> <destination> --store <dir> [--sha256 <hex>]
      从本地存储下载、校验并导入。省略 --sha256 时使用索引中的摘要。

  version
      显示客户端与运行时版本。

  help
      显示本说明。

退出码:
  0  成功
  1  校验失败或 IO 错误
  2  用法错误

说明:
  --store 指向本地目录；包保存在 packages/，摘要保存在 index/。
  R2 对象存储接入待索引与鉴权约定落地后替换 LocalPackageStore。");
}
