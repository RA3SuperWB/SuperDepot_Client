# SuperDepot Client

基于 [SuperDepot_SDK_CSharp](https://github.com/RA3SuperWB/SuperDepot_SDK_CSharp) 的跨平台 CLI（Windows / macOS）。

- 开发 / 调试目标框架：**.NET 8**
- **默认发布方式：Native AOT + 自包含**（产物无需预装 .NET 运行时）
- SDK 以 git submodule 放在 `sdk/`（库本身仍为 net6.0）
- 无第三方 NuGet 依赖（R2 走 SDK 内置 SigV4 + HttpClient）

## 准备

```sh
git clone --recurse-submodules https://github.com/RA3SuperWB/SuperDepot_Client.git
cd SuperDepot_Client
# 若已克隆未拉子模块:
git submodule update --init --recursive
```

需要已安装 **.NET 8 SDK ≥ 8.0.427**（或同安全基线的更高补丁，如 8.0.428）。仓库 `global.json` 要求最低 `8.0.427`，并允许 `latestFeature` 向前滚动。

Native AOT 发布还需要本机原生工具链：

- macOS：Xcode Command Line Tools（`clang`）
- Windows：Visual Studio 的「使用 C++ 的桌面开发」工作负载（链接 `native` 时使用）

Native AOT **不能跨操作系统交叉编译**（例如在 macOS 上无法产出可运行的 Windows AOT 二进制）。请在各自平台上执行对应 RID 的 `publish`。

### 安全工具链（GHSA-p3jp-9v83-76w9）

公告：[GHSA-p3jp-9v83-76w9](https://github.com/advisories/GHSA-p3jp-9v83-76w9)（CVE-2026-111497，Brotli 解码越界写）。

| 范围 | 说明 |
| --- | --- |
| 受影响包 | `Microsoft.DotNet.ILCompiler`（以及随其拉取的 Native AOT runtime pack） |
| .NET 8 受影响版本 | `>= 8.0.0` 且 `< 8.0.33`（例如曾在 Windows 还原到的 `8.0.30`） |
| .NET 8 已修复 | **`8.0.33` 起**（本仓库默认钉在 **`8.0.34`**） |
| 本仓库相关性 | CLI 默认 **Native AOT**：解码器会链进产物；仅升级机器上的共享运行时**不够**，必须用已修复工具链重新 `publish` |
| 暴露路径 | 仅当应用解压攻击者可控的 Brotli 数据时；本 CLI 当前只用 ZIP/`JsonDocument`，但构建仍须使用已修复 ILCompiler，避免 NU1903 与过期工具链 |

`Directory.Build.props` 会：

1. 打开 NuGet Audit（`NuGetAudit=true`），**不**屏蔽 `NU1903`
2. 将 `NU1903` 提升为错误（`WarningsAsErrors`）
3. 在还原前把 net8.0 的 `KnownILCompilerPack` / NativeAOT runtime pack 提到 `8.0.34`

发布前自检（应无 NU1903，且解析到的 ILCompiler ≥ 8.0.33）：

```sh
dotnet restore src/SuperDepot.Client.csproj
dotnet list src/SuperDepot.Client.csproj package --vulnerable --include-transitive
# 期望：没有易受攻击的包；assets 中 Microsoft.DotNet.ILCompiler 为 8.0.34+
```

## 构建与发布

日常开发（JIT，不必 AOT）：

```sh
dotnet build SuperDepot.Client.sln -c Release
dotnet run --project src/SuperDepot.Client.csproj -c Release -- --help
```

### macOS（默认：Native AOT 自包含）

```sh
dotnet publish src/SuperDepot.Client.csproj -c Release -r osx-arm64 -o publish/osx-arm64
# Intel Mac:
# dotnet publish src/SuperDepot.Client.csproj -c Release -r osx-x64 -o publish/osx-x64
```

产物：`publish/osx-arm64/superdepot-cli`（Mach-O，无框架依赖）。

### Windows（默认：Native AOT 自包含）

```powershell
dotnet publish src\SuperDepot.Client.csproj -c Release -r win-x64 -o publish\win-x64
```

产物：`publish\win-x64\superdepot-cli.exe`（PE32+，自包含原生二进制）。

> 项目已设置 `<PublishAot>true</PublishAot>` 与 `<SelfContained>true</SelfContained>`，无需再传 `--self-contained`。若临时需要框架依赖发布，可显式覆盖：`-p:PublishAot=false -p:SelfContained=false`。

## 命令

| 命令 | 作用 |
| --- | --- |
| `register <key> --type <type> (--store <dir> \| --config <file>) [--base-url <url>]` | 注册包定义并更新包目录。重复注册不覆盖，也不产生版本 |
| `unregister <key> (--store <dir> \| --config <file>) [--base-url <url>]` | 鉴权注销。默认保留历史版本 |
| `validate <目录\|包文件>` | 本地校验目录、ZIP 或 SDPK |
| `publish <目录\|包文件> --key <key> (--store <dir> \| --config <file>) [--version <ver>] [--base-url <url>]` | 先读注册定义，再写入该版本的完整包并更新版本目录 |
| `list-packages [--store <dir>] [--base-url <url>]` | 匿名列出当前已注册包 |
| `list-versions <key> [--store <dir>] [--base-url <url>]` | 匿名列出某包已发布版本 |
| `registration <key> [--store <dir>] [--base-url <url>]` | 查询注册状态，区分未注册与查询失败 |
| `get <key> <destination> --version <ver> [--store <dir>] [--base-url <url>] [--sha256 <hex>]` | 按版本下载并按包根完整解压 |
| `import <目录\|包文件> <destination> [--sha256 <hex>]` | 本地包只导入 `luaDir` 下的 `.lua` |
| `version` / `help` | 版本与用法 |

- 包根的 `superdepot.json` 必须带 `key`、`version` 和 `type`。`version` 是三段无前导零的数字，例如 `1.2.0`。`--version` 若出现，必须与清单一致。
- `--store`：本地目录，对象键与远程相同。`definitions/<key>.json` 是注册定义，`packages/<key>/<version>` 是固实 LZMA（魔数 `SDPK`），`index/<key>/<version>.sha256` 是这份存储字节的摘要，`catalog/` 下是匿名可读的包目录与版本目录。定义与版本包不会被覆盖；目录可更新。
- `--config`：本机 JSON 写入凭证（**不读环境变量**）。字段见 `examples/r2.config.example.json`。用于 `register`、`publish` 和 `unregister`。
- `--base-url`：替换匿名读取基址，默认 `https://superdepot-files.ra3superwb.com`。`get`、`list-*`、`registration` 不需要 `--config`。不能与 `--store` 同时使用。
- 发布目录时，该目录本身就是包根，隐藏文件和文档都会保留。`get` 按包根完整解压；`import` 只取出 `luaDir` 里的小写 `.lua`。本地 `register` / `unregister` / `registration` / `list-*` 须使用同一 `--store` 路径。
- 旧布局 `packages/<key>` 与 `index/<key>.sha256` 不能当作注册记录或版本索引。

## 验证示例

准备一个合法 `lua-library` 目录（根目录的 `superdepot.json` 含 `key`、`version`、`type` 和 `luaDir`，代码目录内至少有一个 `.lua`），然后直接运行发布产物（**无需** `dotnet` 在 PATH 中）：

```sh
# macOS — 本地存储
./publish/osx-arm64/superdepot-cli version
./publish/osx-arm64/superdepot-cli validate ./score
./publish/osx-arm64/superdepot-cli register demo/score --type lua-library --store ./store
./publish/osx-arm64/superdepot-cli publish ./score --store ./store --key demo/score
./publish/osx-arm64/superdepot-cli list-packages --store ./store
./publish/osx-arm64/superdepot-cli list-versions demo/score --store ./store
./publish/osx-arm64/superdepot-cli registration demo/score --store ./store
./publish/osx-arm64/superdepot-cli get demo/score ./out/from-store --version 1.2.0 --store ./store

# macOS — R2（配置文件只含本机密钥，勿提交）
cp examples/r2.config.example.json ./r2.config.json
# 编辑 r2.config.json 填入真实值后：
./publish/osx-arm64/superdepot-cli register demo/score --type lua-library --config ./r2.config.json
./publish/osx-arm64/superdepot-cli publish ./score --config ./r2.config.json --key demo/score
./publish/osx-arm64/superdepot-cli list-packages
./publish/osx-arm64/superdepot-cli get demo/score ./out/from-r2 --version 1.2.0
```

```powershell
# Windows — 本地存储
.\publish\win-x64\superdepot-cli.exe version
.\publish\win-x64\superdepot-cli.exe validate .\score
.\publish\win-x64\superdepot-cli.exe register demo/score --type lua-library --store .\store
.\publish\win-x64\superdepot-cli.exe publish .\score --store .\store --key demo/score
.\publish\win-x64\superdepot-cli.exe get demo/score .\out\from-store --version 1.2.0 --store .\store

# Windows — R2
Copy-Item .\examples\r2.config.example.json .\r2.config.json
# 编辑 r2.config.json 后：
.\publish\win-x64\superdepot-cli.exe register demo/score --type lua-library --config .\r2.config.json
.\publish\win-x64\superdepot-cli.exe publish .\score --config .\r2.config.json --key demo/score
.\publish\win-x64\superdepot-cli.exe get demo/score .\out\from-r2 --version 1.2.0
```
