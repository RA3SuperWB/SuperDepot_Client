using System.Reflection;
using SuperDepot;

namespace SuperDepot.Client;

internal sealed class CliHooks
{
    public HttpMessageHandler? Handler { get; init; }
    public TimeSpan? PublicReadTimeout { get; init; }
    public Func<DateTimeOffset>? Clock { get; init; }
}

internal static class CliApp
{
    public static Task<int> RunAsync(string[] args) => RunAsync(args, null);

    public static async Task<int> RunAsync(string[] args, CliHooks? hooks)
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
                "register" => await CmdRegisterAsync(args[1..], hooks),
                "unregister" => await CmdUnregisterAsync(args[1..], hooks),
                "publish" => await CmdPublishAsync(args[1..], hooks),
                "get" => await CmdGetAsync(args[1..], hooks),
                "list-packages" => await CmdListPackagesAsync(args[1..], hooks),
                "list-versions" => await CmdListVersionsAsync(args[1..], hooks),
                "registration" => await CmdRegistrationAsync(args[1..], hooks),
                _ => FailUsage($"未知命令: {args[0]}")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException
            or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine($"错误: {SecretRedaction.SafeMessage(ex)}");
            return 1;
        }
    }

    static int CmdValidate(string[] args)
    {
        if (args.Length != 1) return FailUsage("用法: superdepot-cli validate <目录|包文件>");
        return Report(Depot.ValidatePath(args[0]), "校验通过");
    }

    static int CmdImport(string[] args)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2)
            return FailUsage("用法: superdepot-cli import <目录|包文件> <destination> [--sha256 <hex>]");
        options.TryGetValue("sha256", out var sha);
        var read = PackageInput.Read(positional[0], out var package);
        if (!read.IsValid) return Report(read, null);
        EnsureParentDirectory(positional[1]);
        return Report(Depot.Import(package, positional[1], sha),
            $"已按 luaDir 导入到 {Path.GetFullPath(positional[1])}");
    }

    static async Task<int> CmdRegisterAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1 ||
            !options.TryGetValue("type", out var type))
            return FailUsage("用法: superdepot-cli register <key> --type <type> (--store <dir> | --config <file>) [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.RegisterAsync(store!, positional[0], type);
            return ReportOperation(result, modeLabel);
        }
    }

    static async Task<int> CmdUnregisterAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli unregister <key> (--store <dir> | --config <file>) [--base-url <url>]\n" +
                             "本地注销须使用与 register 相同的 --store；远端注销须使用 --config。省略二者会访问远端且无法注销。");
        if (!TryOpenWriteStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.UnregisterAsync(store!, positional[0]);
            return ReportOperation(result, modeLabel);
        }
    }

    static async Task<int> CmdListPackagesAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 0)
            return FailUsage("用法: superdepot-cli list-packages [--store <dir>] [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.ListPackagesAsync(store!);
            if (result.Status != CatalogQueryStatus.Ok)
            {
                Console.Error.WriteLine($"{result.Code}: {result.Message}");
                return 1;
            }
            foreach (var entry in result.Packages)
                Console.WriteLine($"{entry.Key}\t{entry.Type}");
            Console.WriteLine(modeLabel);
            return 0;
        }
    }

    static async Task<int> CmdListVersionsAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli list-versions <key> [--store <dir>] [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.ListVersionsAsync(store!, positional[0]);
            if (result.Status != CatalogQueryStatus.Ok)
            {
                Console.Error.WriteLine($"{result.Code}: {result.Message}");
                return 1;
            }
            foreach (var version in result.Versions)
                Console.WriteLine(version);
            Console.WriteLine(modeLabel);
            return 0;
        }
    }

    static async Task<int> CmdRegistrationAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli registration <key> [--store <dir>] [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.GetRegistrationAsync(store!, positional[0]);
            if (result.Status == RegistrationStatus.Registered)
            {
                Console.WriteLine($"registered\t{result.Type}");
                Console.WriteLine(modeLabel);
                return 0;
            }
            if (result.Status == RegistrationStatus.NotRegistered)
            {
                Console.WriteLine("not-registered");
                Console.WriteLine(modeLabel);
                return 0;
            }
            Console.Error.WriteLine($"{result.Code}: {result.Message}");
            return 1;
        }
    }

    static async Task<int> CmdPublishAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1 ||
            !options.TryGetValue("key", out var key))
            return FailUsage("用法: superdepot-cli publish <目录|包文件> --key <key> (--store <dir> | --config <file>) [--version <ver>] [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            options.TryGetValue("version", out var version);
            var result = await Depot.PublishPathAsync(store!, key, positional[0], version);
            if (result.Succeeded && result.Digest != null)
            {
                Console.WriteLine($"已发布 key={key} version={result.Version} sha256={result.Digest}");
                Console.WriteLine(modeLabel);
                return 0;
            }
            return ReportOperation(result, modeLabel);
        }
    }

    static async Task<int> CmdGetAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2 ||
            !options.TryGetValue("version", out var version))
            return FailUsage("用法: superdepot-cli get <key> <destination> --version <ver> [--store <dir>] [--base-url <url>] [--sha256 <hex>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var modeLabel, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            options.TryGetValue("sha256", out var sha);
            EnsureParentDirectory(positional[1]);
            var result = await Depot.DownloadAsync(store!, positional[0], version, positional[1], sha);
            if (!result.IsValid) return Report(result, null);
            Console.WriteLine($"已下载并解压到 {Path.GetFullPath(positional[1])}");
            Console.WriteLine(modeLabel);
            return 0;
        }
    }

    static bool TryOpenWriteStore(Dictionary<string, string> options, CliHooks? hooks,
        out IObjectStore? store, out string modeLabel, out string? error)
    {
        store = null;
        modeLabel = "";
        error = null;
        if (!TryStorageSelection(options, write: true, out var storeRoot, out var configPath, out error))
            return false;
        if (storeRoot != null)
        {
            store = new LocalPackageStore(storeRoot);
            modeLabel = $"本地存储: {Path.GetFullPath(storeRoot)}";
            return true;
        }
        return TryOpenRemote(configPath!, options, hooks, write: true, out store, out modeLabel, out error);
    }

    static bool TryOpenReadStore(Dictionary<string, string> options, CliHooks? hooks,
        out IObjectStore? store, out string modeLabel, out string? error)
    {
        store = null;
        modeLabel = "";
        error = null;
        if (options.ContainsKey("config"))
        {
            error = "读取不使用写入凭证，请去掉 --config";
            return false;
        }
        if (!TryStorageSelection(options, write: false, out var storeRoot, out _, out error))
            return false;
        if (storeRoot != null)
        {
            store = new LocalPackageStore(storeRoot);
            modeLabel = $"本地存储: {Path.GetFullPath(storeRoot)}";
            return true;
        }
        options.TryGetValue("base-url", out var baseUrl);
        try
        {
            store = OpenRemote(null, baseUrl, hooks);
        }
        catch (ArgumentException ex)
        {
            error = SecretRedaction.SafeMessage(ex);
            return false;
        }
        modeLabel = "公开读取: " + (string.IsNullOrWhiteSpace(baseUrl)
            ? PackageIdentity.DefaultPublicBaseUrl : baseUrl);
        return true;
    }

    static bool TryOpenRemote(string configPath, Dictionary<string, string> options, CliHooks? hooks,
        bool write, out IObjectStore? store, out string modeLabel, out string? error)
    {
        store = null;
        modeLabel = "";
        error = null;
        R2Credentials credentials;
        try
        {
            credentials = CliConfig.Load(configPath).ToR2Credentials();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException or IOException)
        {
            error = "R2 配置不完整: " + SecretRedaction.SafeMessage(ex);
            return false;
        }
        options.TryGetValue("base-url", out var baseUrl);
        try
        {
            store = OpenRemote(credentials, baseUrl, hooks);
        }
        catch (ArgumentException ex)
        {
            error = SecretRedaction.SafeMessage(ex);
            return false;
        }
        modeLabel = $"R2 桶: {credentials.Bucket} @ {credentials.Endpoint.Authority}";
        if (!write) modeLabel = "公开读取";
        return true;
    }

    static R2PackageStore OpenRemote(R2Credentials? credentials, string? baseUrl, CliHooks? hooks) =>
        new(credentials, hooks?.Handler, disposeHandler: hooks?.Handler is null, hooks?.Clock, baseUrl,
            hooks?.PublicReadTimeout);

    static bool TryStorageSelection(Dictionary<string, string> options, bool write,
        out string? storeRoot, out string? configPath, out string? error)
    {
        storeRoot = null;
        configPath = null;
        error = null;
        bool hasStore = options.TryGetValue("store", out storeRoot);
        bool hasConfig = options.TryGetValue("config", out configPath);
        if (hasStore && options.ContainsKey("base-url"))
        {
            error = "本地存储不能同时使用 --base-url";
            storeRoot = null;
            configPath = null;
            return false;
        }
        if (write)
        {
            if (hasStore == hasConfig)
            {
                error = "必须且只能指定一种写入存储: --store <dir>（本地）或 --config <file>（R2）";
                storeRoot = null;
                configPath = null;
                return false;
            }
            return true;
        }
        if (hasStore && hasConfig)
        {
            error = "读取不能同时使用 --store 与 --config";
            storeRoot = null;
            configPath = null;
            return false;
        }
        if (!hasStore)
        {
            storeRoot = null;
            configPath = null;
        }
        return true;
    }

    static void EnsureParentDirectory(string destination)
    {
        var parent = Directory.GetParent(Path.GetFullPath(destination));
        if (parent != null && !parent.Exists)
            Directory.CreateDirectory(parent.FullName);
    }

    static int ReportOperation(OperationResult result, string? modeLabel)
    {
        if (result.Succeeded || result.AlreadyExists)
        {
            Console.WriteLine(result.Message);
            if (!string.IsNullOrEmpty(modeLabel)) Console.WriteLine(modeLabel);
            return 0;
        }
        var where = string.IsNullOrEmpty(result.Field) ? "" : $" ({result.Field})";
        var code = string.IsNullOrEmpty(result.Code) ? "FAILED" : result.Code;
        Console.Error.WriteLine($"{code}{where}: {result.Message}");
        return 1;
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
  register <key> --type <type> (--store <dir> | --config <file>) [--base-url <url>]
      注册包定义（只有 key 和 type），并更新包目录。重复注册不会覆盖。不产生版本。

  unregister <key> (--store <dir> | --config <file>) [--base-url <url>]
      删除定义并更新包目录。本地须带与注册相同的 --store；远端须带 --config。
      默认保留历史版本包、索引和版本目录。

  validate <目录|包文件>
      校验本地目录、ZIP 或 SDPK。不写入存储。

  publish <目录|包文件> --key <key> (--store <dir> | --config <file>) [--version <ver>] [--base-url <url>]
      先读取已注册定义，再把完整包写成固实 LZMA（SDPK），并更新版本目录。
      目录本身就是包根。版本来自 superdepot.json；--version 必须与清单一致。
      已发布的版本不会被覆盖。

  list-packages [--store <dir>] [--base-url <url>]
      读取当前已注册包列表。省略 --store 时匿名读远端。

  list-versions <key> [--store <dir>] [--base-url <url>]
      读取某包已发布版本列表，含注销后仍保留的历史版本。

  registration <key> [--store <dir>] [--base-url <url>]
      查询是否已注册。本地查询须带与注册相同的 --store。

  get <key> <destination> --version <ver> [--store <dir>] [--base-url <url>] [--sha256 <hex>]
      按版本下载完整包，并按包根解压全部文件（含 superdepot.json、文档等）。
      不使用 --config。远程读取是匿名 HTTP，默认基址
      https://superdepot-files.ra3superwb.com

  import <目录|包文件> <destination> [--sha256 <hex>]
      校验本地包后，只导入 luaDir 下的小写 .lua 文件。

  version
      显示客户端与运行时版本。

  help
      显示本说明。

退出码:
  0  成功，或目标已存在且未覆盖；registration 在未注册时也返回 0
  1  校验失败、发布未完成、查询失败或 IO 错误
  2  用法错误

存储:
  --store     本地仓库目录（相对当前工作目录）。注册、注销、查询、下载请用同一路径。
              省略时 list/get/registration 访问远端公开基址；register/publish/unregister
              则必须改用 --config。
  --config    本机 JSON 写入凭证（不读环境变量）。用于远端 register/publish/unregister。
  --base-url  替换匿名读取基址。不能与 --store 同时使用。
  同一写入命令不能同时使用 --store 与 --config。
  旧版 packages/{key} 与 index/{key}.sha256 不能当作注册记录或版本索引。
  日志与错误信息会脱敏，不会回显密钥。");
    }
}
