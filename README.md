<p align="center">
  <strong>简体中文</strong> · <a href="README.en.md">English</a>
</p>

# Backdrop for Codex

[![Latest release](https://img.shields.io/github/v/release/TogawaSakiko-desuwa/backdrop-for-codex?display_name=tag)](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest)
[![CI](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/actions/workflows/ci.yml/badge.svg)](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

给 Windows 版 Codex 换一张壁纸。把自己的视频剪成循环背景，给首页和对话页搭配不同方案，或者让壁纸随时间和主题自动切换。

[**下载 Windows 11 x64 便携版**](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest) · [快速开始](#快速开始) · [壁纸工坊](#壁纸工坊) · [自动切换](#自动切换) · [升级与回退](#升级与回退) · [English](README.en.md)

![在壁纸工坊截取视频并设置三个焦点关键帧](docs/images/v1.7-studio-zh-CN.png)

**从 v1.6.1 升级需要手动安装一次。** 从 v1.7.0 起，可在设置中选择手动检查、每天提醒或自动下载正式版。[查看版本变化](CHANGELOG.md)

## 快速开始

1. 在 Windows 11 x64 上安装官方 Microsoft Store 或 MSIX 版 x64 Codex。
2. 从 [Releases](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest) 下载文件名以 `-win-x64.zip` 结尾的压缩包，在普通用户可写的本机空目录中完整解压。无需另装 .NET。请用普通用户权限运行 `BackdropForCodex.exe`。
3. 将一张图片或一段视频拖进工作台。也可以打开**壁纸工坊**，从模板开始制作。调整预览后，点**应用并启动 Codex**。
4. 首次应用会提示本机调试连接的风险。阅读并确认后，Backdrop 会启动或连接 Codex。若已有 Codex 实例未开启调试，先保存工作，完全退出 Codex 再试。
5. 首次应用成功后，桌面会尝试创建 `Codex（动态背景）.lnk`。以后用它启动即可。双击托盘图标可以重新打开工作台。

**保存**只保存方案，**应用**才改变正在使用的背景。想撤下壁纸时，在工作台或托盘选择**恢复官方背景**，已保存的方案会保留。

> [!CAUTION]
> Backdrop 是独立社区项目，和 OpenAI、Microsoft 没有隶属关系。增强启动会打开本机回环 CDP 调试端口，同一台电脑上的其他进程可能访问它。请勿转发端口或以管理员身份运行。使用完毕后，完全退出 Codex 才会关闭端口。[安全说明](SECURITY.md)

<details>
<summary>验证 ZIP 和构建来源</summary>

便携版没有 Windows Authenticode 签名。把同一正式版的 ZIP 和 `-SHA256SUMS.txt` 放进空目录，在该目录打开 PowerShell，核对输出的 SHA-256 和清单中 ZIP 对应的值。最后一行需要 [GitHub CLI](https://cli.github.com/)，用于核验 GitHub 构建证明。`.spdx.json` 列出软件物料，`-update.json` 供支持更新的正式版校验下载。

```powershell
$zip = Get-Item .\BackdropForCodex-v*-win-x64.zip
Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256
Get-Content .\BackdropForCodex-v*-SHA256SUMS.txt
gh attestation verify $zip.FullName --repo TogawaSakiko-desuwa/backdrop-for-codex
```

</details>

<details>
<summary>查看实际 Codex 窗口中的效果</summary>

![Codex 对话工作区使用本地图片背景](docs/images/codex-backdrop-conversation.png)

| 暖色与半透明面板 | 鲜明色彩与阅读遮罩 | 全窗口背景 |
| --- | --- | --- |
| ![暖色背景](docs/images/codex-backdrop-warm.png) | ![明亮背景](docs/images/codex-backdrop-vivid.png) | ![露营背景](docs/images/codex-backdrop-camp.png) |

以上 Codex 窗口中的示例媒体仅供展示，不随应用分发。

</details>

## 壁纸工坊

从当前方案或图库点**编辑**，或在工坊里按 `Ctrl+O` 打开本地文件。也可以从 8 种图案和 12 套配色开始。静态模板可导出最高 4K 的 PNG，重新打开这张 PNG 就能接着改参数。

| 想做的事 | 操作 |
| --- | --- |
| 调整取景和色彩 | 在**画面**中裁剪、旋转、镜像，在**调色**中调亮暗、饱和度和模糊。图片还可使用滤镜 |
| 让照片动起来 | 在**动态**中选推进、平移或呼吸，切到 **Codex** 预览实际构图。按住对比看原图，`F11` 全屏，`Esc` 返回 |
| 剪出无声循环 | 拖动时间轴两端截取片段，调速范围 0.25× 到 3×。可选重复、首尾淡化或正反播放 |
| 让画面跟随焦点 | 在时间轴点**创建轨迹**，拖动画面上的起止点。移动播放头，再点**添加关键帧**。最多 32 个关键帧，可逐段设停留和缓动 |

用滚轮缩放时间轴，按住 `Shift` 滚动或按中键拖动平移。上排蓝色手柄截取视频，下排菱形调整关键帧时间。在同一次编辑中，切到固定或往返后可以点**恢复轨迹**找回关键帧。

想检查切镜或焦点时，暂停就能看到更清晰的画面。4K 素材高速播放时，预览可能降低清晰度或掉帧。导出仍按选定的分辨率和速度逐帧生成。

**用于当前方案**会生成新文件，放入图库的**工坊作品**，把它选入当前方案并在本机保存工程。**导出…**可单独保存 PNG 或无声 H.264 MP4。视频为 24 fps，成片长度从 1 帧到 20 分钟。编辑视频依赖 Windows 的解码和编码能力。

工坊会在本机暂存未完成的编辑。下次进入时可以继续，或选择**保留并新建**。请保留原素材。文件移动后，用**查找原素材…**选择原文件。无法匹配时，已有作品仍可从成片继续改。

## 本地图库与方案

![图库中的收藏、分组、同步文件夹和轮播入口](docs/images/v1.7-gallery-zh-CN.png)

在左侧点**本地图库**，或把文件夹、多个文件拖到工作台。选中壁纸后，可预览、编辑、收藏、分组，或批量创建方案。**同步文件夹**只跟踪所选本地目录的第一层。文件搬家后，在**失效文件**中重新定位或移除引用。

方案保存壁纸、构图和外观。你可以复制、重命名、删除方案，或在方案库批量调整外观。没有媒体的方案显示官方背景。

## 自动切换

从工作台右上角打开**自动切换**，勾选方案或点**添加壁纸**。如果按钮显示**设为全局并保存**，轮播会从列表首张开始，定时和主题模式会选当前匹配的壁纸。保存后若显示“待应用”，回到工作台点**应用**。

![按每天的本地时间切换晨景、午后、落日和夜景](docs/images/v1.7-schedule-zh-CN.png)

| 方式 | 行为 |
| --- | --- |
| 轮播 | 至少选两张，间隔 1 到 1440 分钟，可排序或每轮随机播放。遇到失效文件会尝试下一项 |
| 定时 | 每天最多 24 个不同的本地开始时间。最后一张延续到次日第一个时段 |
| 跟随主题 | 分别选浅色和深色方案。优先跟随 Codex，无法识别时跟随 Windows 应用主题 |

- 收藏夹、分组和同步文件夹都能创建轮播。想让新文件加入播放，点**更新轮播**，保存后重新应用。
- 在托盘的**切换全局壁纸**中可手选方案、切到下一张或暂停规则。手选结果保留到下个轮播间隔、时段或主题变化。切换不会改动草稿。
- 自动切换默认关闭，只使用这次应用过的图片和静音视频。新增、修改或重新定位后需要重新应用。规则不会启动 Codex，也不会在暂停或恢复官方背景后自行播放。
- 在**设置 → 切换动效**中可以预览淡入淡出和交叉渐变，时长 0.15 到 1.5 秒。动效默认关闭，也用于页面切换。

## 页面与可读性

![工作台中预览对话布局并单独调整侧栏](docs/images/v1.7-workbench-zh-CN.png)

打开**按页面切换**，给首页和对话页分别选图片、静音视频或官方背景。页面专属方案优先于全局轮播。其他页面沿用全局方案。按页面切换默认关闭。

预览下方可以切换深浅主题、画幅和原图对比。完整显示、裁剪填满和拉伸三种模式可选。拖动裁剪焦点，或用方向键微调。

在 6 套可读性预设中选一个起点。侧栏、对话和输入框可以分别调节面板不透明度和背景模糊，也能跟随全局。深浅主题的遮罩可以单独选色。打开全局**智能适配**后，Backdrop 根据图片或视频首帧调整遮罩和玻璃效果，关闭后保留手动参数。

## 升级与回退

**从 v1.6.1 升级**时，在托盘退出旧 Backdrop，解压新包到另一目录，运行后应用一次，使快捷方式指向新版。已启用调试的 Codex 可以保留。新版工作台的**设置 → 新功能**随时可以重新打开。

**正式版内置更新**只跟随本仓库的 GitHub 正式版。保留 `BackdropForCodex.exe` 的原文件名，放在本机可写目录，用普通用户权限运行。从设置或托盘打开**软件更新**。

| 选择 | 联网和安装 |
| --- | --- |
| 仅手动检查（默认） | 点击**检查更新**才联系 GitHub，发现新版后自行选择是否下载 |
| 每天检查并提醒 | 运行期间至多每 24 小时自动检查一次，发现新版后提示 |
| 自动下载 | 按相同频率检查，在后台下载。跨主版本、取消过或启动失败的版本需要手动确认下载 |

显示“更新已就绪”后，从托盘正常退出，下次照常启动。退出前可以取消本次更新。切换检查方式会保留已就绪的下载。启动时会核验签名和摘要，先试运行新版。若新版提前退出或 45 秒内未就绪，会尝试继续使用旧版。此保护仅覆盖启动阶段。内置更新只替换 Backdrop 主程序，完整文档和许可证随 ZIP 分发。[更新签名](docs/UPDATE_SIGNING.md)

**本地预览及 RC 候选版**使用 `%LOCALAPPDATA%\CodexWallpaper\Preview` 和独立预览快捷方式，不接收正式版内置更新。可从**设置 → 本机方案备份 → 从正式版导入**将已有方案带到预览草稿。

**回到 v1.6.1** 前请阅读[配置回退步骤](docs/SETTINGS_ROLLBACK.md#回退到-backdrop-for-codex-v161)。首次改写旧版可读取的 v3 设置前，应用会保留只读的 `settings.v1.6.1.backup.json`。旧版无法读取带 `appearance` 或 `automaticReadability` 的新配置。设置中的 `.backdrop` 备份供同一 Windows 账户导入兼容版本，只含方案和媒体引用。请另外保管原始文件与工程。

## 兼容性与限制

| 来源 | 支持范围 |
| --- | --- |
| 本地文件 | PNG、JPEG、WebP、静音循环 MP4 和 WebM。仅支持普通本机磁盘文件。图片不超过 512 MiB、单边 32,768 像素和约 33.5 MP，视频不超过 8 GiB |
| Wallpaper Engine Image / Video | 从验证过的 Steam 安装中读取已安装的 Workshop、`projects/myprojects` 和 `projects/backup` 项目，直接播放媒体 |
| Wallpaper Engine Scene / Web | 实验性，需手动应用。支持 32 位和 64 位引擎，可选自动、1440p 60 FPS、1080p 60 FPS 或 720p 30 FPS。实际帧率取决于源场景、设备和系统负载 |
| 不支持 | Windows 10、Arm、macOS、Linux、Codex 网页版、CLI 或 Win32 便携版，多窗口独立背景和按单个对话匹配 |

检测到多个 Wallpaper Engine 安装时，可在来源库手动选择本次运行使用的安装。Backdrop 不浏览、订阅或下载在线项目，不执行 Application 或未知类型项目。Scene / Web 只捕获经核验的独立项目窗口，不捕获桌面。项目脚本、输入和音频不会传给 Codex。第三方 Web 项目可能联网，项目本身可能通过 Wallpaper Engine 播放声音。退出时只关闭 Backdrop 创建的独立窗口。

## 常见问题

**关闭窗口后为什么仍在运行？** `×` 和 `Alt+F4` 会把工作台收进托盘。结束背景播放并退出应用，请从托盘选择**退出**。

**Codex 更新后壁纸消失了怎么办？** 若原来正在播放，先保留新窗口。Backdrop 最多用 20 秒查找已启动的新进程并核验工作页。若仍未恢复，等工作区加载完再用增强快捷方式重试。只有未开启调试时才需先保存工作并完全退出 Codex。页面结构变化时，部分玻璃效果可能暂时不可用。设置里可以导出诊断报告。

**怎样重置或卸载？** 先备份需要的设置。选择**设置 → 重置应用**，这会清除当前通道的设置、切换规则、图库记录、工坊草稿、更新偏好、迁移及回退备份和本应用拥有的快捷方式。原始文件、已保存工程和作品保留。再从托盘退出 Backdrop，完全退出 Codex，删除解压目录。正式版数据位于 `%LOCALAPPDATA%\CodexWallpaper`，其中的 `Preview` 属于独立预览版。

## 安全与隐私

Backdrop 核验官方包身份、进程、会话、IPv4 回环端点和目标工作页。核验失败就停止应用。它不修改 Codex 安装包或安全策略，不读取聊天，不收集遥测，不架设媒体 HTTP 服务。图片和视频经本机校验后，通过文件输入和 `blob:` URL 加载。更换、恢复或退出时只移除 Backdrop 创建的页面资源。

[隐私说明](PRIVACY.md) · [威胁模型](THREAT_MODEL.md) · [私下报告安全问题](SECURITY.md) · [反馈问题或建议](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/issues/new/choose)

## 从源码构建

在 Windows 11 x64 上使用 [global.json](global.json) 指定的 .NET SDK 10.0.301 或同一功能带的更高补丁。CI 和发布使用 10.0.303。

```powershell
dotnet restore .\BackdropForCodex.slnx --locked-mode
dotnet build .\BackdropForCodex.slnx --configuration Release --no-restore
dotnet test .\BackdropForCodex.slnx --configuration Release --no-build --filter "Category!=Integration&Category!=BrowserContract"
dotnet run --project .\src\BackdropForCodex.App\BackdropForCodex.App.csproj
```

参与开发前请看[贡献指南](CONTRIBUTING.md)，提交需按 [DCO](DCO.md) 签署。项目采用 [Apache License 2.0](LICENSE)。[致谢](ACKNOWLEDGEMENTS.md) · [第三方声明](THIRD_PARTY_NOTICES.md)

产品名称和商标归各自权利人所有，仅用于说明兼容性。
