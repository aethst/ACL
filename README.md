# ACL — Material You Minecraft Launcher

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![Build](https://github.com/aethst/ACL/actions/workflows/build.yml/badge.svg)](https://github.com/aethst/ACL/actions/workflows/build.yml)

> 开源仓库：<https://github.com/aethst/ACL> ｜ 许可证：GNU GPL v3.0（GPL-3.0-only）

ACL 是一个 Windows 上的 Minecraft 启动器，使用 **.NET 11 + WPF** 实现，界面是自绘的 **Material 3 (Material You)** 风格：动态配色、圆角卡片、侧边导航、悬浮态、页面淡入，支持离线 / 微软 / 外置（Authlib）账户与完整安装/启动闭环。

> 本项目按 HMCL 的功能流程与 Mojang 公开 manifest 格式重新实现，没有复制 HMCL 源码。

![主界面](screenshots/main.png)

![账户页](screenshots/accounts.png)

## 1. 运行环境

- Windows 10/11 x64（测试机：Windows Server 2022，build 20348，1024×768 @150%）
- 已安装 **Java 17 或更高版本**（测试机：Oracle Java 25.0.2）
- 发布包为 **self-contained win-x64**：目标机不需要 .NET SDK / VS / .NET Runtime
- 源码构建需要 .NET SDK 11（本机 11.0.100）与 Windows Desktop SDK

## 2. 直接运行

```
ACL\ACL.exe
```

- 不要只移动 `ACL.exe`：`publish-folder` 中的 253 个文件要放在同一目录（自包含运行时）。
- 第一次启动会自动探测 Java 并写入 `%APPDATA%\ACL\config.json`；如果探测失败，到「设置 → Java 运行时」手动选择 `java.exe`。
- 默认游戏目录：`%APPDATA%\.minecraft`（测试机实际链接到 `H:\C_Drive_Moved\Roaming\.minecraft`）。

> 单文件发布说明：本环境尝试 `PublishSingleFile=true` 时 WPF 的 `DirectWriteForwarder.dll` 报 `BadImageFormatException`，因此交付采用“自包含文件夹”形式。详见「已知问题」。

## 3. 已实现功能

### 3.1 版本列表
- 扫描 `<游戏目录>\versions\<版本>\<版本>.json`（或目录内任意 json）。
- 显示版本名、类型（release / snapshot / 其他）、JSON 最后修改时间、releaseTime、路径。
- 支持刷新、打开版本目录、版本详情、选中高亮、空列表提示。

### 3.2 下载安装（官方 API / BMCLAPI）
- 下载页右上角可切换「官方 API」（Mojang `piston-meta`）与「BMCLAPI」，选择保存到 `config.json` 的 `DownloadSource`（`official` / `bmclapi`，默认 `bmclapi`）。
- 官方版本清单：`https://piston-meta.mojang.com/mc/game/version_manifest_v2.json`；BMCLAPI 清单：`https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json`。
- 版本 JSON、客户端、依赖库、资源与日志配置均以所选源为主源，另一个源自动回退；每个请求带超时（镜像 15s / 官方 180s），避免源挂起导致安装卡死。
- 版本 JSON：`/version/{id}/json`；客户端 jar、libraries、natives、assetIndex、assets objects、log4j 配置。
- Mojang 域名自动改写为 BMCLAPI（piston-meta / launchermeta / launcher / piston-data / resources / libraries）。
- 每个文件保留官方 URL 作为回退；BMCLAPI Maven 不可用时自动回退 `libraries.minecraft.net`。
- 已存在且大小一致的文件跳过；临时 `.part` + 原子替换；16 并发；失败重试。
- 每个请求带超时（镜像 15s / 官方 180s），避免镜像挂起导致整个安装卡死。
- 进度条、阶段、文件计数、总大小、实时速度、当前文件、日志、取消。
- 安装完成后自动解压 natives 并刷新版本列表。

### 3.3 启动游戏
- Java 自动探测：注册表（JavaSoft JDK/JRE、Adoptium、Microsoft、Zulu、Corretto、Liberica 等，只读）、`JAVA_HOME`、`PATH`、常见安装目录、`.minecraft\runtime`。
- 支持手动指定 `java.exe` / `javaw.exe`（自动改为同目录 `java.exe` 便于抓日志）。
- 解析 manifest 的 `arguments.jvm` / `arguments.game` 与 rules：
  - Windows / 非 Windows 规则、feature 规则、架构过滤；
  - 修正了 macOS 专用参数（如 `-XstartOnFirstThread`）被错误带进 Windows 的问题。
- 生成：`-Xmx/-Xms`、`-cp`（libraries + client jar）、`-Djava.library.path`、`-Dminecraft.api.*`、log4j 配置、`--username`、`--version`、`--gameDir`、`--assetsDir`、`--assetIndex`、`--uuid`、`--accessToken`、`--userType`、`--versionType`。认证字段按账户类型填写：离线 `0/legacy`，微软真 token/`msa`，外置真 token/`mojang` 并附加 `-javaagent`。
- natives：同时支持旧版 `natives` 映射和 1.20.1 的独立 `…:natives-windows` 库条目，并跳过 arm64/x86 变体。
- Java 兼容模式（默认开）：Java ≥22 时追加 `--enable-native-access=ALL-UNNAMED` 等参数。
- 捕获 Java stdout/stderr 到界面日志和 `acl-launcher.log`；显示退出码。

### 3.4 账户系统（离线 / 微软 / 外置）
- 侧边栏「账户」入口 + 独立账户页：当前账户卡片（首字母头像占位、名字、类型、状态）、账户列表、添加/切换/删除。
- 三种类型：
  - **离线 Offline**：输入用户名，生成 v3 离线 UUID（与 Java `UUID.nameUUIDFromBytes("OfflinePlayer:" + name)` 一致，version 3 + IETF variant），启动参数 `accessToken=0`、`userType=legacy`。
  - **微软 Microsoft**：OAuth 2.0 **设备码流程**（`login.microsoftonline.com/consumers/oauth2/v2.0/devicecode`）。界面显示真实 `user_code` 与 `https://www.microsoft.com/link`，支持复制/打开浏览器；轮询 `/token` 拿到 Microsoft access token 后依次走 **XBL**（`user.auth.xboxlive.com`）→ **XSTS**（`xsts.auth.xboxlive.com`）→ **`login_with_xbox`**（`api.minecraftservices.com`）→ **`/minecraft/profile`**，保存 MC 的 accessToken / uuid / name / refresh_token。
  - **外置 Authlib / Yggdrasil**：填服务器地址（默认 `https://littleskin.cn/api/yggdrasil`）+ 用户名密码，走 `/authserver/authenticate` 拿 token 与 profile；启动时加 `-javaagent:authlib-injector.jar=<服务器地址>`。
- 微软 `client_id`：默认 `54fd49e4-2103-4044-9603-2b028c814ec3`（开源启动器使用的公开公共客户端，无密钥），可在 `config.json` 的 `MicrosoftClientId` 覆盖。**注意**：`00000000402b5328`（官方 Minecraft Launcher 的 Live 客户端 ID）在当前 `consumers` 设备码端点会返回 `AADSTS700016`（实测），因此没有作为默认值。
- `refresh_token` / `access_token` 以**明文**保存在 `%APPDATA%\ACL\config.json`（没有 DPAPI 加密）。这是本机文件，风险等同于浏览器保存的登录令牌；共享电脑上请勿保留微软账户，建议用后删除。
- 登录成功后自动设为当前账户；微软令牌过期时，启动前会用 refresh_token 自动刷新一次；也可在账户页手动「刷新令牌」。

![微软设备码登录](screenshots/account-microsoft.png)

![外置登录填写页](screenshots/account-authlib.png)

### 3.5 Material You 配色
- 6 套种子色：紫 / 青 / 绿 / 橙 / 粉 / 灰。
- 由种子色实时生成 M3 风格角色：primary / on-primary / primary-container / secondary / tertiary / surface / surface-container-* / outline / error 等。
- 浅色 / 深色独立调色板；侧边栏与设置页均可切换，点击立即生效并写入 `config.json`。
- 界面全部使用 `DynamicResource`，切换无需重启。

![设置页](screenshots/settings.png)

![深色 + 橙色主题](screenshots/settings-dark.png)

### 3.6 设置页
- **账户**：当前账户卡片 + 「管理账户」跳转到账户页。
- **启动前检查**：Java / 内存 / 版本完整性三个开关 + 「立即检查」；检查结果逐条列出（Java 版本是否满足版本要求、内存是否超过物理内存、client jar / libraries / asset index 是否齐全）。启动时按开关执行，未通过会阻止启动并给出具体缺项。
- Java 路径：自动探测、浏览、探测结果芯片、Java 兼容模式。
- 最大内存：512 MB – 16 GB 滑杆。
- **JVM 参数**：自定义附加 JVM flags（如 `-XX:+UseG1GC`）。
- **游戏参数**：追加 Minecraft 启动参数（如 `--fullscreen`）。
- **游戏窗口分辨率**：宽 × 高，启动时以 `--width / --height` 传入。
- **显示日志窗口**：控制启动后是否自动打开日志面板。
- 游戏目录：浏览 / 打开。
- 语言：中文 / English，切换即时生效（运行时本地化）。
- 主题、深浅色。
- 设置保存；配置写入 `%APPDATA%\ACL\config.json`。

![设置：账户与启动检查](screenshots/settings-checks.png)

![设置：JVM / 游戏参数与分辨率](screenshots/settings-launch.png)

### 3.7 界面
- 六页：版本 / 账户 / 下载安装 / Mod / 插件 / 设置；左侧 Material 3 导航栏（选中指示条、图标、状态层），账户卡片固定显示当前账户。
- 自定义无边框窗口、圆角、最小化/最大化/关闭。
- 卡片分层 surface / surface-container、chip、圆角按钮、M3 滑杆、开关、进度条、细滚动条。
- 页面切换淡入 + 位移；按钮 hover 变色 / 按下缩放；Snackbar；可展开日志抽屉。
- 中英双语截图：`screenshots/main-en.png`。

![下载安装](screenshots/download.png)

### 3.8 插件系统（.acpl / tar.xz）
- 侧边栏「插件」页：添加多个插件服务器（`index.json` 地址、站点根目录、`file://` 或本地目录），聚合展示全部插件，支持搜索、刷新、移除服务器、安装 / 卸载、启用 / 禁用、README 展示；也支持「本地安装」直接选择 `.acpl` 文件安装（无需服务器）。
- 内置「ACL 官方」插件源：`https://aclp.aeth.top/api/plugins/index.json`（Cloudflare Tunnel 转发到本机 `localhost:57902`；若公网地址不可用会自动回退 `http://localhost:57902/api/plugins/index.json`）。服务端脚本 `ACL_plugins\server.mjs`，零依赖 Node，监听 `0.0.0.0:57902`；`start-server.cmd` 可启动；接口：`GET /health`、`/api/plugins`、`/api/plugins/index.json`、`/api/plugins/<file>`。官方源固定显示、不可移除，插件来自官方 API 下载通道。
- 谨慎安装第三方插件：页面顶部常驻安全提示；每次安装（无论来自服务器还是本地文件）都会弹出确认框，说明第三方插件可能修改启动器数据或运行任意代码，确认后才继续。
- 插件包后缀 `.acpl`，实际是 **tar.xz** 归档（不是 npm 包）：先校验 XZ 魔数，配置了 `sha256` 时校验 SHA-256，再解压读取 `plugin.json`，安全校验后安装到 `%APPDATA%\ACL\plugins\<id>\`。
- 插件 ID 只允许字母、数字、`.`、`-`、`_`（首字符为字母或数字，最长 64）。
- 安全：只接受普通文件条目，拒绝绝对路径、`..`、盘符冒号以及符号链接/硬链接等特殊条目；解压上限 512 MB、最多 5000 个文件；覆盖安装采用临时目录 + 原子替换。
- 服务器 `index.json`（`schemaVersion` 可选，也接受顶层数组）：

```json
{
  "schemaVersion": 1,
  "plugins": [
    {
      "id": "demo.plugin",
      "name": "示例插件",
      "version": "1.0.0",
      "author": "ACL",
      "description": "一句话介绍",
      "homepage": "https://example.com",
      "readme": "可选的 README 内联文本",
      "readmeUrl": "可选的 README 相对/绝对地址",
      "download": "plugins/demo.plugin-1.0.0.acpl",
      "sha256": "可选的 64 位十六进制 SHA-256",
      "size": 12345
    }
  ]
}
```
- `.acpl` 解压后根目录（或唯一的顶层子目录）需含 `plugin.json` 与 `README.md`（README 文件名不区分大小写，可选）：

```json
{
  "schemaVersion": 1,
  "id": "demo.plugin",
  "name": "示例插件",
  "version": "1.0.0",
  "author": "ACL",
  "description": "一句话介绍",
  "entry": "main.js",
  "homepage": "https://example.com"
}
```
- 安装时校验 `plugin.json` 的 `id` / `version` 与 `index.json` 一致，防止挂羊头卖狗肉。
- **调色盘扩展（palettes.json）**：已启用插件的根目录可放 `palettes.json`，其中的颜色会加入 ACL 的主题种子（左侧色板与设置页配色主题），示例：

```json
{
  "palettes": [
    { "id": "pal.sakura", "name": "樱粉", "color": "#E0668C" }
  ]
}
```
  `id` 只允许字母/数字/`.`/`-`/`_`，`color` 为 `#RRGGBB`；可随时编辑该文件增删自定义颜色（重开启动器生效）。示例插件见 `ACL_plugins\acl.palette-1.0.0.acpl`（8 个自定义颜色）。
- 禁用插件后其调色盘会立即从色板移除；如果正在使用被禁用/卸载插件的颜色，会自动切回默认紫色。
- 命令行（便于自测 / 脚本化）：`ACL.exe --plugin-add-server "名称" "URL"`、`--plugin-list`、`--plugin-install <id>`、`--plugin-install-local <path.acpl>`、`--plugin-uninstall <id>`、`--plugin-readme <id>`。
- 通用插件运行接口（宿主 API）尚未定义；当前提供完整的插件仓库 / 安装 / 卸载 / README 管理闭环，并通过 `palettes.json` 提供调色盘宿主扩展。

![插件页](screenshots/plugins.png)

### 3.9 Mod / 资源包管理与版本隔离（对标 HMCL）
- 「Mod」页：左侧选择已安装版本，右侧列出该版本 `mods` 目录下的 `.jar` / `.zip` / `.litemod`；顶部可切到「资源包」标签管理 `resourcepacks` 下的 `.zip`。
- 支持启用 / 禁用（HMCL 风格：`.jar` ↔ `.jar.disabled` 改名，不丢文件）、删除（确认框）、批量导入本地 Mod、打开 Mods 目录、刷新。
- **版本隔离**（设置页开关，`config.VersionIsolation`）：开启后启动游戏使用 `versions\<版本>\` 作为运行目录（`--gameDir` / 工作目录 / `game_directory` 占位符），mods、saves、配置按版本隔离；关闭时沿用全局 `.minecraft`。库与资源仍在全局目录共享。
- 对照 HMCL 源码（`ui/instances/ModListPage`、`game/`、`ui/download` 等）后已补齐：Mod 管理、版本隔离、官方 API 下载源。仍待补齐的 HMCL 能力见第 8 节。

![Mod 管理](screenshots/mods.png)

### 3.10 安装器与 Java 自动下载（对标 HMCL）
- **安装时选加载器**：下载页点「安装」会先弹出「选择加载器」——原版 Vanilla / Fabric / Forge / NeoForge / Quilt（OptiFine 暂未接入）；选了加载器会先装完原版再装加载器。
- **后期补装与版本管理**：版本详情页提供 Fabric / Forge / NeoForge / Quilt 按钮，已安装版本可随时补装加载器；另有「删除」按钮（确认后删除整个 versions\<id> 目录）。
- **Fabric 安装器**：版本页点「安装 Fabric」，调用 `meta.fabricmc.net/v2` 取最新 loader，保存 `fabric-loader-<loader>-<mc>` 版本 JSON，并从 maven.fabricmc.net 下载缺失依赖库。
- **Forge 安装器**：版本页点「安装 Forge」，查 `promotions_slim.json` 取推荐/最新 Forge 版本，从 `maven.minecraftforge.net` 下载官方 installer jar，调用 `java -jar forge-*-installer.jar --installClient <游戏目录>` 完成安装。
- **NeoForge 安装器**：读取 `maven.neoforged.net` 的 maven-metadata.xml 选版本（1.20.1 走 legacy `forge` 产物），下载官方 installer jar 以 `--installClient` 安装。
- **Quilt 安装器**：调用 `meta.quiltmc.org/v3` 取最新 loader 与 profile JSON，保存版本并从 maven.quiltmc.org 下载依赖库。
- **Java 自动下载**：设置页 Java 区域提供 Java 8 / 17 / 21 下载按钮，走 Adoptium Temurin JRE API（Windows x64），SHA-256 校验后解压到 `%APPDATA%\ACL\java\jre-<版本>`，自动填入 Java 路径。
- **资源包**：`Mod` 页顶部切换「资源包」，支持列出、导入 `.zip`、启用/禁用（`.zip.disabled`）、删除、打开目录。

## 4. 测试记录

测试环境：

| 项目 | 值 |
| --- | --- |
| OS | Windows Server 2022 (10.0.20348) |
| .NET SDK | 11.0.100 |
| WindowsDesktop Runtime | 11.0.0 |
| Java | Oracle Java 25.0.2 (build 25.0.2+10-LTS-69) |
| 屏幕 | 1024×768 @150%（WPF 可用 683×512 DIP） |

安装 1.20.1：

- 版本 JSON 88 个 library 条目。
- 客户端 jar：23,028,853 bytes。
- 资源索引 `5`：3577 个 object，总计约 590.4 MB。
- 下载日志：`DownloadingLibraries 66/66` → `DownloadingAssets 3577/3577` → `INSTALL OK`。
- 安装完成时间 13:35:08；natives 解压 18 个文件。

真实启动（命令行 `--launch 1.20.1 --seconds 60`）：

```
Setting user: Steve
Backend library: LWJGL version 3.3.1 build 7
Reloading ResourceManager: vanilla
Created: 1024x512x4 minecraft:textures/atlas/blocks.png-atlas
```

- 游戏窗口标题：`Minecraft 1.20.1`，已截图为 `screenshots/minecraft-window.png`。
- 测试机没有音频设备，OpenAL 初始化失败，游戏自动静音继续运行（非致命）。
- 离线模式访问用户属性接口返回 401，属于预期，不影响进入游戏。
- 测试用的进程在 60 秒后被启动器测试逻辑主动结束（退出码 -1）。

账户 / 认证测试（2026-12-05 14:20–14:25）：

- 离线 UUID：`Steve` → `5627dd98-e6be-3c21-b8a8-e92344183641`（version 3 + IETF variant）。
- 微软设备码：真实请求 `POST /consumers/oauth2/v2.0/devicecode` 成功，返回 `user_code`、`verification_uri=https://www.microsoft.com/link`、`expires_in=900`（见 `account-microsoft.png`；截图中的码已过期）。默认公共 `client_id` 可用；`00000000402b5328` 实测被拒（AADSTS700016）。
- authlib-injector：`--download-injector` 从 `authlib-injector.yushi.moe` 下载 1.2.8（349,681 bytes）到 `%APPDATA%\.minecraft\libs\authlib-injector.jar`，SHA-256 校验通过；用 `java -javaagent:...=https://littleskin.cn/api/yggdrasil -version` 验证 agent 可加载并识别服务器。
- 回归启动：`--launch 1.20.1 --seconds 25` 成功，日志确认 `账户: Steve [离线]`、`userType=legacy, accessToken=0`、`Setting user: Steve`，进入主界面后测试逻辑结束进程。
- **未做端到端验证**：没有可用的微软账号与 LittleSkin 账号，因此 XBL→XSTS→Minecraft 与 `/authserver/authenticate` 的真实登录未实际完成；代码路径、错误提示与参数拼装已按公开协议实现。

![Minecraft 1.20.1 实际启动](screenshots/minecraft-window.png)

## 5. 构建

```powershell
cd ACL

# 开发构建
dotnet build

# 运行
dotnet run

# 命令行自测
dotnet run -- --scan
dotnet run -- --install 1.20.1
dotnet run -- --launch 1.20.1 --seconds 30
dotnet run -- --download-injector

# 自包含发布（推荐，交付使用）
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false `
  -o publish-folder
```

截图/演示参数（开发用）：

```powershell
ACL.exe --page accounts --seed-demo --screenshot accounts.png --delay 2000 --exit
ACL.exe --page accounts --account-dialog microsoft --screenshot ms.png --delay 2000 --exit
ACL.exe --page accounts --account-dialog authlib --screenshot authlib.png --delay 1600 --exit
ACL.exe --page settings --scroll-offset 130 --screenshot settings-checks.png --delay 1600 --exit
ACL.exe --page settings --theme orange --dark --screenshot shot.png --exit
ACL.exe --page plugins --plugin-select demo.plugin --screenshot plugins.png --delay 3600 --exit
```

## 6. 目录结构

```
ACL/
├─ App.xaml / App.xaml.cs          应用启动、CLI、截图、异常处理
├─ MainWindow.xaml / .cs           侧边栏、主题、导航、日志抽屉、Snackbar
├─ Models/
│  ├─ LauncherConfig.cs            配置模型（账户列表、检查开关、JVM/游戏参数等）
│  ├─ Account.cs                   账户模型（offline / microsoft / authlib）
│  ├─ MinecraftVersion.cs          manifest 反序列化模型
│  └─ PluginModels.cs              插件服务器 / index.json / plugin.json 模型
├─ Services/
│  ├─ ConfigService.cs             config.json 读写
│  ├─ Loc.cs                       中英文本地化
│  ├─ ThemeService.cs              M3 调色板生成
│  ├─ VersionService.cs            版本扫描
│  ├─ VersionRules.cs              rules / Maven / natives 规则
│  ├─ DownloadService.cs           BMCLAPI 下载安装
│  ├─ JavaService.cs               Java 探测
│  ├─ LaunchService.cs             启动参数拼装与进程启动
│  ├─ OfflineAccount.cs            离线 UUID
│  ├─ AccountService.cs            账户增删改查 / 当前账户
│  ├─ MicrosoftAuthService.cs      设备码 / XBL / XSTS / Minecraft 登录
│  ├─ AuthlibService.cs            Yggdrasil 登录 + authlib-injector 下载
│  ├─ LaunchCheckService.cs        Java / 内存 / 版本完整性检查
│  ├─ PluginService.cs             .acpl (tar.xz) 安装/卸载、仓库加载、README
│  ├─ ModService.cs                mods 列表、启用/禁用、导入、删除
│  ├─ ResourcePackService.cs       resourcepacks 列表/启用/导入/删除
│  ├─ FabricService.cs             Fabric 安装器（meta.fabricmc.net）
│  ├─ ForgeService.cs              Forge 安装器（官方 installer jar）
│  ├─ NeoForgeService.cs           NeoForge 安装器（maven installer jar）
│  ├─ QuiltService.cs              Quilt 安装器（meta.quiltmc.org）
│  ├─ JavaDownloadService.cs       Adoptium JRE 下载与解压
│  └─ LogService.cs                全局日志
├─ Views/
│  ├─ VersionsView.xaml / .cs      版本列表 + 当前账户 + 启动
│  ├─ AccountView.xaml / .cs       账户列表 / 详情 / 添加账户
│  ├─ DownloadView.xaml / .cs      下载安装
│  ├─ ModsView.xaml / .cs          Mod 管理（按版本）
│  ├─ PluginsView.xaml / .cs       插件仓库 / 安装卸载 / README
│  └─ SettingsView.xaml / .cs      设置
├─ Themes/Styles.xaml              Material 3 控件样式
├─ Assets/acl.ico                 图标
├─ screenshots/                    截图
├─ task.log                        实施过程日志
└─ README.md
```

## 7. 配置 / 日志

- 配置：`%APPDATA%\ACL\config.json`（含账户列表与令牌；微软 refresh_token 为明文，见 3.4 风险说明）
- 插件：`%APPDATA%\ACL\plugins\<id>\`（`plugin.json`、`README.md` 及插件文件）
- 插件服务器列表：`config.json` 的 `PluginServers`；禁用记录：`DisabledPlugins`
- authlib-injector：`<游戏目录>\libs\authlib-injector.jar`（首次外置启动自动下载，也可在账户页手动下载）
- 启动器日志：`<ACL.exe 所在目录>\acl-launcher.log`
- 游戏日志：`<游戏目录>\logs\latest.log`
- 未修改系统 PATH、未写注册表；注册表仅用于**读取** Java 路径。

## 8. 未实现 / 已知问题

**未实现**
- 微软完整登录的端到端实测（无账号）；微软/外置账户的头像与皮肤渲染（目前用首字母占位）。
- 外置账户 refresh_token 刷新（Yggdrasil `/authserver/refresh`）与服务器元数据/皮肤站展示。
- 正版账户的 XUID 上报（`auth_xuid` 留空，不影响进入服务器）。
- Forge / Fabric / Quilt / NeoForge 安装器与整合包导入。
- 光影包（shaderpacks）管理、世界备份与导出、截图 / 服务器列表、Mod 更新检查、OptiFine 安装器、主题包（Mod / 资源包管理、版本隔离、Fabric / Forge / NeoForge / Quilt 安装器、Java 自动下载已补齐）。
- 旧版本（≤1.6）的 virtual assets / map_to_resources 实体化。
- 断点续传（完整文件会跳过，`.part` 会重新下载）。
- 安装队列/多任务并发（一次只允许一个安装任务）。

**已知问题**
1. **单文件发布不可用**：本环境 `PublishSingleFile=true` 启动时报 `BadImageFormatException: DirectWriteForwarder.dll`；交付改为自包含文件夹（253 个文件，约 137.7 MB），必须整体保留。
2. **测试机 DPI/分辨率**：1024×768 @150%，WPF 可用区只有 683×512 DIP，主窗口被压到 920×660；截图即该尺寸。正常 1080p/100% 缩放下窗口为 1000×720。
3. **Java 25**：`-Djava.version=17` 无法覆盖 JVM 内置属性（实测无效），因此兼容模式采用 `--enable-native-access=ALL-UNNAMED` 等参数；1.20.1 实测可进入主界面。LWJGL 会打印 `Unsupported JNI version` 警告，但未崩溃。
4. **无音频设备**：测试 VM 上 OpenAL 打开失败，游戏自动关闭声音；真实带声卡机器不受影响。
5. **BMCLAPI 局部不可用**：测试网络下 `bmclapi2.bangbang93.com/maven` 返回 403，库文件回退官方源；两个音乐资源镜像超时，回退官方源后成功。
6. **离线 401**：authlib 拉取 user properties 返回 401，属离线模式预期。
7. **复杂 inheritsFrom**：只做基础合并（libraries/arguments/mainClass 等），复杂整合包可能仍需专门的 loader 处理。
8. **进度按文件数**：进度百分比按文件数计算；总字节数单独显示。
9. 未签名，首次运行可能出现 SmartScreen 提示。
10. 界面在 150% 缩放的小屏上内容需要滚动；已通过紧凑布局和滚动条保证可访问。

## 9. 交付位置

- 源码：`ACL\`
- 最终产物：`ACL\`
  - `ACL.exe` + 自包含运行时（保持目录完整）
  - `screenshots/`（主界面、账户页、微软设备码、外置登录、设置、深色主题、下载页、英文界面、Minecraft 实际启动）
  - `README.md`
  - `task.log`
- 过程日志：`ACL\task.log`

## 10. 截图一览

| 文件 | 内容 |
| --- | --- |
| `screenshots/main.png` | 主界面（中文 / 紫色 / 浅色，已扫描到 1.20.1） |
| `screenshots/settings.png` | 设置页（内存 / 语言 / 账户入口 / 启动检查 / JVM 参数） |
| `screenshots/settings-bottom.png` | 设置页滚动区域（主题 / 游戏目录 / 关于） |
| `screenshots/settings-dark.png` | 深色 + 橙色主题 |
| `screenshots/download.png` | 下载安装页（BMCLAPI 版本列表，深色橙） |
| `screenshots/main-en.png` | 英文界面 |
| `screenshots/accounts.png` | 账户页（浅色，离线账户列表 + 当前账户详情） |
| `screenshots/accounts-dark.png` | 账户页（深色） |
| `screenshots/accounts-en.png` | 账户页（English） |
| `screenshots/account-microsoft.png` | 微软设备码登录（真实 user_code + microsoft.com/link） |
| `screenshots/account-authlib.png` | 外置 Authlib 登录填写页（LittleSkin 地址） |
| `screenshots/settings-accounts.png` | 设置页顶部（Java / 内存 / 语言 / 账户） |
| `screenshots/settings-checks.png` | 设置：账户入口 + 启动前检查 |
| `screenshots/settings-launch.png` | 设置：JVM/游戏参数、分辨率、日志窗口 |
| `screenshots/minecraft-window.png` | ACL 启动的 Minecraft 1.20.1 窗口 |

## 11. 许可证

本项目采用 **GNU General Public License v3.0**（SPDX：`GPL-3.0-only`）开源，完整条款见 [LICENSE](LICENSE)。

Copyright (C) 2026 aethst
