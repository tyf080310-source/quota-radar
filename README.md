# 额度雷达 · Quota Radar

一个独立的 Windows 托盘小程序：不用打开 DeepSeek Harness，也不用打开浏览器扩展，开机后自己刷新额度与重置提醒。

![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4) ![framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4) ![license](https://img.shields.io/badge/license-MIT-green)

## 功能

- **ChatGPT / Codex**：自己的 5 小时与周额度、重置日期与倒计时、重置卡（充值卡）到期日；如果套餐只返回周额度，5 小时一行会明确显示“当前套餐未提供”。
- **OpenCode Go**：5 小时滚动、周、月三档额度，以及各自的刷新时间。
- **Tibo 重置**：Tibo（@thsottiaux）的公开重置公告、预告、暗示、上次重置时间、24h/48h 第三方预测和最近动态。
- **Gemini（Antigravity）**：通过本机 `agy` CLI 读取的 Gemini 额度池与重置时间。
- **提醒**：低额度、即将重置、重置卡到期、Tibo 新公告/确认/暗示时发系统托盘通知；有新提醒时托盘图标可再次打开面板。
- **独立运行**：关闭窗口只收起到托盘；支持开机自启（托盘右键可切换），支持 F5 或右上角按钮手动刷新，每 60 秒自动刷新。
- **本地优先**：程序只在本机读取已登录凭据；状态和日志写入 `%LOCALAPPDATA%\QuotaRadar`。

## 下载

- 直接运行：[dist/QuotaRadar.exe](dist/QuotaRadar.exe)
- 发布包：[dist/QuotaRadar-v1.0.0-win-x64.zip](dist/QuotaRadar-v1.0.0-win-x64.zip)
- 校验值：[dist/SHA256SUMS.txt](dist/SHA256SUMS.txt)

> 仓库内不包含任何账号、Token、API Key、Cookie、余额/额度数据、日志或本机路径。`dist/QuotaRadar.exe` 是通用二进制，不包含个人配置。

### 运行前提

1. **ChatGPT / Codex**：本机已安装 Codex CLI 或 ChatGPT/Codex 桌面端并登录（程序读取 `CODEX_HOME` 或 `%USERPROFILE%\.codex` 下的登录文件；不复制、不上传凭据）。
2. **OpenCode Go**：用户环境变量里已有 `OPENCODE_API_KEY`（或 `OPENCODE_GO_API_KEY`）。程序从环境变量或 Windows 用户环境读取。
3. **Gemini**：已安装并登录 Antigravity 的 `agy` CLI（`agy --output-format json --print /usage`）。
4. 没有配置的来源会在界面对应区域显示“未找到”“未登录”或错误提示，不影响其他来源。

## 数据来源与链接

所有上游地址集中在 [`QuotaLinks.cs`](QuotaLinks.cs)，不散落在逻辑代码里：

| 来源 | 链接 | 说明 |
| --- | --- | --- |
| ChatGPT / Codex 额度 | https://chatgpt.com/backend-api/wham/usage | 使用本机 Codex 登录后的只读接口 |
| ChatGPT 重置卡 | https://chatgpt.com/backend-api/wham/rate-limit-reset-credits | 显示可用重置卡与最近到期日，不消费重置卡 |
| ChatGPT 用量页 | https://chatgpt.com/settings/usage?tab=overview | 面板里的“打开 ChatGPT 用量页” |
| OpenCode Go 用量 | https://opencode.ai/zen/go/v1/usage | 使用 `OPENCODE_API_KEY`，显示已用比例折算后的剩余比例 |
| OpenCode 官网 | https://opencode.ai/ | 面板里的 OpenCode 链接 |
| Tibo 预测 | https://codex-reset.com/api/forecast | 公开数据 |
| Tibo 动态 | https://codex-reset.com/api/feed?locale=zh | 公开数据，含中文机器翻译 |
| Tibo 来源站 | https://codex-reset.com/ | 第三方站点 |
| Tibo 本人 | https://x.com/thsottiaux | 原始公告账号 |
| Gemini（Antigravity） | 本机 `agy` CLI | 由 Antigravity 客户端管理登录，不是 Gemini 网页版用量页 |

## 构建

需要 Windows 10/11、.NET Framework 4.8 自带的 C# 编译器（通常位于 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

产物为 `QuotaRadar.exe`。应用清单已声明 DPI-aware，图标在 `app.ico`。

## 使用

- 双击 `QuotaRadar.exe`；只能运行一个实例。
- 关闭窗口会收起到系统托盘；托盘右键提供“打开额度雷达 / 立即刷新 / 开机自启 / 退出”。
- 首次启动会立即刷新一次；之后每 60 秒刷新。
- 第一次出现的低额度、Tibo 暗示等提醒会按顺序弹出托盘通知；重复的提醒不会重复弹。

关于字段：

- **充值卡 / 重置卡**：界面里的“重置卡（充值卡）”来自 ChatGPT 的 rate-limit reset credits，显示可用数量和最近到期时间；程序不会自动使用。
- **5 小时额度**：不是所有 ChatGPT 套餐都提供 5 小时窗口；如果接口只返回周窗口，界面会显示“当前套餐未提供”，这不是程序没有读取。OpenCode 的 5 小时滚动窗口是独立的一档。
- **Gemini**：读的是 Antigravity / Gemini 额度池，不是 `gemini.google.com/usage` 的网页用量页。
- **Tibo**：公告、预测都来自第三方公开信号；Tibo 宣布重置不等于你的账号已经实际到账。

## 隐私说明

本仓库在整理时特意排除了：

- 任何账号邮箱、用户名、账号 ID、组织 ID、OpenAI 账号信息；
- 任何 API Key、OAuth token、Cookie、重置卡 ID；
- 本机用户名、家目录路径、Codex 登录路径、代理地址；
- 运行日志、`state.json`、测试数据、额度截图。

程序运行时：

- 只读取本机已有的 Codex 登录文件、`OPENCODE_API_KEY` 环境变量和 `agy` 的本机登录态；
- 只把请求发往上面列出的官方或公开数据源；
- 不收集遥测，不上传额度、日志或凭据到任何额外服务器；
- 提醒指纹与状态只写入本机 `%LOCALAPPDATA%\QuotaRadar`。

## 限制

- 非官方项目，与 OpenAI、OpenCode、Google 或 Tibo 无隶属关系。
- 第三方接口和页面结构可能变化；失败时保留上次成功数据并提示。
- 程序没有自动更新；更新请重新下载构建。
- 只在 Windows 运行；不读取浏览器 Cookie，也不代替你登录任何服务。

## License

[MIT](LICENSE)
