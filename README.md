# SuperDepot Client

基于 [SuperDepot_SDK_CSharp](https://github.com/RA3SuperWB/SuperDepot_SDK_CSharp) 的跨平台 CLI（Windows / macOS）。目标框架：**.NET 6**。无第三方 NuGet 依赖。

SDK 以 git submodule 形式放在 `sdk/`（提交 `6b216e4`）。

## 准备

```sh
git clone --recurse-submodules https://github.com/RA3SuperWB/SuperDepot_Client.git
cd SuperDepot_Client
# 若已克隆未拉子模块:
git submodule update --init --recursive
```

需要已安装 .NET 6 SDK（`dotnet --list-sdks` 中有 `6.0.x`）。

## 构建

### macOS

```sh
dotnet build SuperDepot.Client.sln -c Release
dotnet publish src/SuperDepot.Client.csproj -c Release -r osx-arm64 --self-contained false -o publish/osx-arm64
# Intel Mac 可用 -r osx-x64
```

### Windows

```powershell
dotnet build SuperDepot.Client.sln -c Release
dotnet publish src/SuperDepot.Client.csproj -c Release -r win-x64 --self-contained false -o publish/win-x64
```

框架依赖发布产物在对应 `publish/<rid>/` 目录；也可直接 `dotnet run`：

```sh
dotnet run --project src/SuperDepot.Client.csproj -c Release -- --help
```

可执行文件名为 `superdepot-cli`（Windows 为 `superdepot-cli.exe`），避免与 SDK 程序集名 `SuperDepot` 在大小写不敏感文件系统上冲突。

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

准备一个合法 `lua-library` 包（根目录含 `superdepot.json`，`luaDir` 内至少有一个 `.lua`），然后：

```sh
# 校验
dotnet run --project src -c Release -- validate ./sample.zip

# 导入到新目录
dotnet run --project src -c Release -- import ./sample.zip ./out/score

# 发布到本地存储再拉取
dotnet run --project src -c Release -- publish ./sample.zip --store ./store --key demo/score
dotnet run --project src -c Release -- get demo/score ./out/from-store --store ./store
```

发布后的可执行文件：

```sh
# macOS
./publish/osx-arm64/superdepot-cli version
./publish/osx-arm64/superdepot-cli validate ./sample.zip

# Windows
.\publish\win-x64\superdepot-cli.exe version
.\publish\win-x64\superdepot-cli.exe validate .\sample.zip
```
