# SuperDepot Client

基于 [SuperDepot_SDK_CSharp](https://github.com/RA3SuperWB/SuperDepot_SDK_CSharp) 的跨平台 CLI（Windows / macOS）。

- 开发 / 调试目标框架：**.NET 8**
- **默认发布方式：Native AOT + 自包含**（产物无需预装 .NET 运行时）
- SDK 以 git submodule 放在 `sdk/`（提交 `6b216e4`，库本身仍为 net6.0）
- 无第三方 NuGet 依赖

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
| `validate <package.zip>` | 本地校验包 |
| `import <package.zip> <destination> [--sha256 <hex>]` | 校验并导入到新目录 |
| `publish <package.zip> --store <dir> --key <key>` | 校验后写入本地存储 |
| `get <key> <destination> --store <dir> [--sha256 <hex>]` | 从本地存储拉取并导入 |
| `version` / `help` | 版本与用法 |

`--store` 使用本地目录布局：`packages/<key>` 存 zip，`index/<key>.sha256` 存摘要。R2 接入待对象布局与鉴权约定后再替换。

## 验证示例

准备一个合法 `lua-library` 包（根目录含 `superdepot.json`，`luaDir` 内至少有一个 `.lua`），然后直接运行发布产物（**无需** `dotnet` 在 PATH 中）：

```sh
# macOS
./publish/osx-arm64/superdepot-cli version
./publish/osx-arm64/superdepot-cli validate ./sample.zip
./publish/osx-arm64/superdepot-cli import ./sample.zip ./out/score
./publish/osx-arm64/superdepot-cli publish ./sample.zip --store ./store --key demo/score
./publish/osx-arm64/superdepot-cli get demo/score ./out/from-store --store ./store
```

```powershell
# Windows
.\publish\win-x64\superdepot-cli.exe version
.\publish\win-x64\superdepot-cli.exe validate .\sample.zip
.\publish\win-x64\superdepot-cli.exe import .\sample.zip .\out\score
.\publish\win-x64\superdepot-cli.exe publish .\sample.zip --store .\store --key demo/score
.\publish\win-x64\superdepot-cli.exe get demo/score .\out\from-store --store .\store
```
