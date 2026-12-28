# 发布带自动更新的正式版

面向 Backdrop for Codex 维护者。更新检查的时机、隐私和回退设计见[公开讨论 #62](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/issues/62)。已有 v1.6.1 用户需要手动安装一次支持更新的正式版。

## 首次配置

1. 在可信环境生成一对专用于此项目的 ECDSA P-256 密钥，并将私钥备份到受控密钥库。每个后续正式版都要沿用这对密钥。
2. 在 GitHub 仓库的 **Settings → Secrets and variables → Actions** 中按下表配置。两个值均为单行标准 Base64，使用 DER 原始字节编码，省略 PEM 头尾和换行。
3. 限制工作流、发布分支和版本标签的写入权限。发布前检查将要打标签的提交，尤其是工作流和签名脚本。能改写这些代码并触发具有密钥访问权的工作流的人也能影响签名安全。

| 类型 | 名称 | 内容 |
|---|---|---|
| Repository variable | `BACKDROP_UPDATE_PUBLIC_KEY` | 公钥的 SubjectPublicKeyInfo，可由 .NET `ExportSubjectPublicKeyInfo()` 导出 |
| Repository secret | `BACKDROP_UPDATE_PRIVATE_KEY` | 同一密钥对的 PKCS#8 私钥，可由 .NET `ExportPkcs8PrivateKey()` 导出 |

请勿将私钥写入仓库、项目属性、命令行参数、构建日志或发布附件。[GitHub Secrets 使用说明](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/use-secrets)介绍了设置方式和传递密钥时的注意事项。

### 在原仓库的 Windows 维护机上核对

以原仓库所有者身份登录带有效数字签名的 GitHub CLI，使用原 Windows 账号运行下列命令。无需管理员权限。

```powershell
pwsh -NoProfile -File .\tools\Initialize-UpdateSigning.ps1
```

默认只核对本机 Windows CNG 密钥、仓库公钥和 Actions Secret 条目。脚本使用随机数据验证本地签名，输出公钥的 SHA-256 指纹。GitHub 不提供私钥回读，远端密钥对能否配合使用由正式发布工作流验证。

仅当原仓库和本机从未设置过更新密钥时，才在首次初始化时加上 `-Configure`。这将创建当前 Windows 用户的签名密钥，并通过 GitHub CLI 配置仓库变量及 Secret。后续发布不需要重新初始化。脚本核对原仓库 ID 和所有者，分支仓库需自行配置独立的信任来源。请在更换电脑或重装系统前验证独立的加密备份。

## 本地验证

在仓库根目录用 PowerShell 7.4 或更高版本执行以下命令。测试只使用内存中的一次性密钥和临时模拟 ZIP，无需 GitHub 凭据。请在没有上述两个环境变量的终端中运行。

```powershell
pwsh -NoProfile -File .\tools\Test-UpdateManifest.ps1
```

测试会用独立的公钥对象验证签名和负载格式，并确认签名工具能拒绝密钥不匹配、预发布版本、包内程序与构建产物不一致、多个 EXE，且修改过的负载无法通过验签。

将同一版本的 ZIP、SPDX 和 SHA256SUMS 放在一个目录，可以独立核对两个文件的摘要及包内每个文件的名称和内容。若还保留了 `publish\BackdropForCodex.exe`，脚本也会对照它的产品名、版本号和摘要。校验时请使用实际版本号，省略开头的 `v`。

```powershell
pwsh -NoProfile -File .\tools\Test-PortablePackage.ps1 -Version 1.7.0-rc.1 -ArtifactsDirectory .\artifacts
```

这项检查用于发现打包差异。首次安装还应按 [README 的说明](../README.md#快速开始)核对来源证明。

## 发布与验证

[发布工作流](../.github/workflows/release.yml)沿用原来的分支、标签和项目版本校验。只有形如 `v1.2.3` 的正式标签会将公钥通过 `BackdropUpdatePublicKey` 写入应用。带 `-` 或 `+` 后缀的标签均标为预发布，跳过更新签名。普通本地构建无需密钥。

发布前核对 `Directory.Build.props` 中的 `VersionPrefix`、变更日志和版本说明。例如，`v1.7.0` 必须指向远端 `release-1.7.0` 分支顶端的同一提交，说明取自 [docs/releases/v1.7.0.md](releases/v1.7.0.md)。若另行公开发布 `v1.7.0-rc.1`，分支名也必须带上后缀。推送标签会触发公开发布，日常验收只需在本地生成候选包。

正式版打包后，独立步骤通过环境变量向 [New-UpdateManifest.ps1](../tools/New-UpdateManifest.ps1) 提供私钥。脚本核对公私钥，要求 ZIP 不超过 256 MiB，且其中唯一的 EXE 位于根目录、名为 `BackdropForCodex.exe`、不超过 512 MiB 并与发布目录中的文件一致。密钥缺失、校验或签名失败都会阻止发布。

例如，`v1.2.3` 的 Release 在原有 ZIP、SHA256SUMS 和 SPDX 之外还应有 **`BackdropForCodex-v1.2.3-update.json`**。检查此文件及 ZIP 均可下载，并在隔离的上一个正式版中检查更新。首次上线时可在隔离测试环境使用一次性测试密钥演练，避免将测试密钥配置到正式仓库。

清单包含 `payload` 和 `signature` 两个 Base64 字段。`payload` 解码后是 UTF-8 无 BOM 的紧凑 JSON，依次记录 `version`（无 `v` 前缀）、`size`（ZIP 字节数）、`sha256`（ZIP）和 `exeSha256`（EXE）。两个摘要均为小写十六进制。签名覆盖解码后的原始字节，使用 ECDSA P-256、SHA-256 和 IEEE P1363 格式的 64 字节签名。更新清单签名与 Windows Authenticode 相互独立。

## 更换或遗失密钥

已发布客户端只信任内置公钥。直接替换密钥会导致现有客户端拒绝自动更新。计划换钥时先设计兼容过渡版本，或明确通知用户手动安装包含新公钥的可信版本。怀疑私钥泄露时立即停用相关发布流程，移除受影响的 Secret，按[安全策略](../SECURITY.md)处理，并通过独立可信渠道告知用户暂停自动更新。删除 Secret 无法撤销已泄露密钥的签名能力。
