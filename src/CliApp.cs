using System.Reflection;
using SuperDepot;

namespace SuperDepot.Client;

internal sealed class CliHooks
{
    public HttpMessageHandler? Handler { get; init; }
    public TimeSpan? PublicReadTimeout { get; init; }
    public Func<DateTimeOffset>? Clock { get; init; }
    /// <summary>Test-only store injection. Production CLI never sets this.</summary>
    public IObjectStore? Store { get; init; }
}

internal static class CliApp
{
    const string StoreRemoved =
        "--store 已移除。写入请使用 --config <file>；读取请用默认公开基址或 --base-url。";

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
                "list-types" => CmdListTypes(args[1..]),
                "init" => CmdInit(args[1..]),
                "register" => await CmdRegisterAsync(args[1..], hooks),
                "unregister" => await CmdUnregisterAsync(args[1..], hooks),
                "retract" => await CmdRetractAsync(args[1..], hooks),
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

    static int CmdListTypes(string[] args)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 0)
            return FailUsage("用法: superdepot-cli list-types");
        if (RejectStore(options, out var storeError)) return FailUsage(storeError!);
        if (options.Count != 0) return FailUsage("用法: superdepot-cli list-types");
        foreach (var type in PackageIdentity.SupportedTypes)
            Console.WriteLine(type);
        return 0;
    }

    static int CmdInit(string[] args)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1 ||
            !options.TryGetValue("type", out var type))
            return FailUsage("用法: superdepot-cli init <目录> --type <类型>");
        if (RejectStore(options, out var storeError)) return FailUsage(storeError!);
        if (options.Count != 1) return FailUsage("用法: superdepot-cli init <目录> --type <类型>");
        var result = Depot.Init(positional[0], type);
        if (!result.Succeeded)
        {
            var where = string.IsNullOrEmpty(result.Field) ? "" : $" ({result.Field})";
            Console.Error.WriteLine($"{result.Code}{where}: {result.Message}");
            return 1;
        }
        Console.WriteLine(result.Message);
        if (result.ConfirmFields is { Count: > 0 })
            Console.WriteLine("请确认并按需修改以下默认字段: " + string.Join(", ", result.ConfirmFields));
        return 0;
    }

    static int CmdImport(string[] args)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2)
            return FailUsage("用法: superdepot-cli import <目录|包文件> <destination> [--sha256 <hex>]");
        if (RejectStore(options, out var storeError)) return FailUsage(storeError!);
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
            return FailUsage("用法: superdepot-cli register <key> --type <type> --config <file> [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.RegisterAsync(store!, positional[0], type);
            return ReportOperation(result);
        }
    }

    static async Task<int> CmdUnregisterAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli unregister <key> --config <file> [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.UnregisterAsync(store!, positional[0]);
            return ReportOperation(result);
        }
    }

    static async Task<int> CmdRetractAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1 ||
            !options.TryGetValue("version", out var version))
            return FailUsage("用法: superdepot-cli retract <key> --version <ver> --config <file> [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.RetractAsync(store!, positional[0], version);
            return ReportOperation(result);
        }
    }

    static async Task<int> CmdListPackagesAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 0)
            return FailUsage("用法: superdepot-cli list-packages [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var error))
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
            return 0;
        }
    }

    static async Task<int> CmdListVersionsAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli list-versions <key> [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var error))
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
            return 0;
        }
    }

    static async Task<int> CmdRegistrationAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 1)
            return FailUsage("用法: superdepot-cli registration <key> [--base-url <url>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            var result = await Depot.GetRegistrationAsync(store!, positional[0]);
            if (result.Status == RegistrationStatus.Registered)
            {
                Console.WriteLine($"registered\t{result.Type}");
                return 0;
            }
            if (result.Status == RegistrationStatus.NotRegistered)
            {
                Console.WriteLine("not-registered");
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
            return FailUsage("用法: superdepot-cli publish <目录|包文件> --key <key> --config <file> [--version <ver>] [--base-url <url>]");
        if (!TryOpenWriteStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            options.TryGetValue("version", out var version);
            var result = await Depot.PublishPathAsync(store!, key, positional[0], version);
            if (result.Succeeded && result.Digest != null)
            {
                Console.WriteLine($"已发布 key={key} version={result.Version} sha256={result.Digest}");
                return 0;
            }
            return ReportOperation(result);
        }
    }

    static async Task<int> CmdGetAsync(string[] args, CliHooks? hooks)
    {
        if (!TryParseOptions(args, out var positional, out var options) || positional.Count != 2)
            return FailUsage("用法: superdepot-cli get <key> <destination> [--version <ver|latest>] [--base-url <url>] [--sha256 <hex>]");
        if (!TryOpenReadStore(options, hooks, out var store, out var error))
            return FailUsage(error!);
        using (store as IDisposable)
        {
            options.TryGetValue("version", out var version);
            options.TryGetValue("sha256", out var sha);
            EnsureParentDirectory(positional[1]);
            var result = await Depot.DownloadAsync(store!, positional[0], version, positional[1], sha);
            if (!result.IsValid) return Report(result, null);
            Console.WriteLine($"已下载并解压到 {Path.GetFullPath(positional[1])}");
            return 0;
        }
    }

    static bool TryOpenWriteStore(Dictionary<string, string> options, CliHooks? hooks,
        out IObjectStore? store, out string? error)
    {
        store = null;
        error = null;
        if (RejectStore(options, out error)) return false;
        if (hooks?.Store != null)
        {
            store = hooks.Store;
            return true;
        }
        if (!options.TryGetValue("config", out var configPath) || string.IsNullOrWhiteSpace(configPath))
        {
            error = "写入命令必须指定 --config <file>，且须在发出请求前提供有效凭证";
            return false;
        }
        return TryOpenRemote(configPath, options, hooks, out store, out error);
    }

    static bool TryOpenReadStore(Dictionary<string, string> options, CliHooks? hooks,
        out IObjectStore? store, out string? error)
    {
        store = null;
        error = null;
        if (RejectStore(options, out error)) return false;
        if (options.ContainsKey("config"))
        {
            error = "读取不使用写入凭证，请去掉 --config";
            return false;
        }
        if (hooks?.Store != null)
        {
            store = hooks.Store;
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
        return true;
    }

    static bool TryOpenRemote(string configPath, Dictionary<string, string> options, CliHooks? hooks,
        out IObjectStore? store, out string? error)
    {
        store = null;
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
        return true;
    }

    static R2PackageStore OpenRemote(R2Credentials? credentials, string? baseUrl, CliHooks? hooks) =>
        new(credentials, hooks?.Handler, disposeHandler: hooks?.Handler is null, hooks?.Clock, baseUrl,
            hooks?.PublicReadTimeout);

    static bool RejectStore(Dictionary<string, string> options, out string? error)
    {
        if (options.ContainsKey("store"))
        {
            error = StoreRemoved;
            return true;
        }
        error = null;
        return false;
    }

    static void EnsureParentDirectory(string destination)
    {
        var parent = Directory.GetParent(Path.GetFullPath(destination));
        if (parent != null && !parent.Exists)
            Directory.CreateDirectory(parent.FullName);
    }

    static int ReportOperation(OperationResult result)
    {
        if (result.Succeeded || result.AlreadyExists)
        {
            Console.WriteLine(result.Message);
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
  register <key> --type <type> --config <file> [--base-url <url>]
      注册包定义（只有 key 和 type），并更新包目录。重复注册不会覆盖。不产生版本。
      必须提供 --config；缺少时在发出请求前以退出码 2 报错。

  unregister <key> --config <file> [--base-url <url>]
      删除定义并更新包目录。必须提供 --config。注销后不可再下载该包。

  retract <key> --version <ver> --config <file> [--base-url <url>]
      撤回已发布的具体版本：从版本目录移除，并删除索引与版本包。必须提供 --config。

  validate <目录|包文件>
      校验本地目录、ZIP 或 SDPK。不写入存储。

  list-types
      列出 SDK 当前支持的包类型（离线，与校验共用同一清单）。

  init <目录> --type <类型>
      在包根生成 superdepot.json。只需目录与类型；写入默认字段并提示确认。
      未知类型拒绝；已有清单不覆盖。

  publish <目录|包文件> --key <key> --config <file> [--version <ver>] [--base-url <url>]
      先读取已注册定义，再把完整包写成固实 LZMA（SDPK），并更新版本目录。
      目录本身就是包根。版本来自 superdepot.json；--version 必须与清单一致。
      已发布的版本不会被覆盖。必须提供 --config。

  list-packages [--base-url <url>]
      匿名读取当前已注册包列表。不使用 --config。

  list-versions <key> [--base-url <url>]
      匿名读取某包已发布版本列表，含注销后仍保留的历史版本。

  registration <key> [--base-url <url>]
      匿名查询是否已注册。

  get <key> <destination> [--version <ver|latest>] [--base-url <url>] [--sha256 <hex>]
      下载完整包并按包根解压。省略 --version 或传入 latest 时取当前有效最高版本。
      包必须仍已注册。匿名 HTTP，默认基址 https://superdepot-files.ra3superwb.com
      不使用 --config。

  import <目录|包文件> <destination> [--sha256 <hex>]
      校验本地包后，只导入 luaDir 下的小写 .lua 文件。

  version
      显示客户端与运行时版本。

  help
      显示本说明。

退出码:
  0  成功，或目标已存在且未覆盖；registration 在未注册时也返回 0
  1  校验失败、发布未完成、查询失败或 IO 错误
  2  用法错误（含传入已移除的 --store，或写入缺少 --config）

选项:
  --config    本机 JSON 写入凭证（不读环境变量）。用于 register/publish/unregister/retract。
  --base-url  替换匿名读取基址。
  --store     已移除。传入任意命令时都会拒绝，避免误操作远端。
  旧版 packages/{key} 与 index/{key}.sha256 不能当作注册记录或版本索引。
  日志与错误信息会脱敏，不会回显密钥。");
    }
}
