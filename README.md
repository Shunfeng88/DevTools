# DevTools

个人开发效率工具集，解决方案 `MyDevTools.sln` 下包含三个项目：

| 项目 | 目录 | 说明 |
|---|---|---|
| **MyDevTools** | `src/MyDevTools` | Windows 桌面小工具集（WinForms，.NET 10，AOT 发布） |
| **GitDiffTool** | `src/GitDiffTool` | 独立版 Git 差异查看 / 提交工具（WinForms + WebView2 + Monaco，AOT 发布） |
| **GitCommitAi.Vsix** | `src/GitCommitAi.Vsix` | Visual Studio 2026 插件：在原生 Git 更改页注入「AI写日志」按钮 |

---

## 1. MyDevTools

一个窗口内切换多个工具页的桌面小工具集，工具页通过 `IToolPage` 接口注册到 `ToolCatalog`，扩展新工具只需在 `Tools\<名称>\` 下实现接口并追加一行。

内置工具页：

- **JSON**：格式化/树形查看，支持节点折叠、Ctrl+F 查找、文本视图与树视图切换
- **Cron**：Cron 表达式解析（支持 5/6/7 段），彩色拆解各字段含义，支持星期/月份英文名
- **时间戳**：Unix 时间戳与日期时间互转
- **URL 编解码**：URL 编码/解码，按行处理、默认解码

其他特性：单实例（再次启动自动唤起已开窗口）、窗口位置/大小记忆、记住上次选中的工具页、粘贴后自动执行。

## 2. GitDiffTool（独立版）

模拟 VS 2026「Git 更改」体验的独立 Git 差异查看/提交工具，适合不打开 VS 时快速看改动、写提交信息。

主要功能：

- **左侧 Git 更改面板**：暂存 / 更改分组文件树、文件状态标记、悬停暂存/取消暂存、全部提交（Ctrl+Enter）、提交框随内容行数自适应高度
- **AI 写日志**：根据暂存区 diff 与历史提交风格调用 OpenAI 兼容接口生成中文提交信息（填入输入框，不自动提交）
- **右侧 Monaco 差异视图**：并排/行内切换、行级 + 词级高亮、上下处跳转、语法着色、概览标尺
- 打开后自动选中第一个未暂存文件；单实例运行（再次启动把已有窗口拉到前台）；深色界面并避免启动白屏

技术要点：WinForms + `WebView2Aot` 内嵌 WebView2，前端页面与 Monaco DiffEditor 以 `web.zip` 形式内嵌，通过 `gitdiff.internal` 虚拟主机加载。要求系统已安装 Microsoft Edge WebView2 Runtime。

## 3. GitCommitAi.Vsix（Visual Studio 2026 插件）

只做一件事：在 Visual Studio 原生「Git 更改」页的「全部提交 / 修改」行最右侧注入一个「AI写日志」按钮。

- 点击后按暂存区 diff 与历史提交风格调用 OpenAI 兼容接口生成中文提交日志，直接填入原生提交消息框（不自动提交），进度/结果显示在 VS 状态栏
- 打开解决方案时后台自动加载，定时检查 Git 更改窗口，窗口/页面重建后自动补注入按钮
- 模型配置与独立版相同（`%APPDATA%\GitDiffTool\ai.json` 或 `~/.qoder/settings.json`）

技术要点：.NET Framework 4.8 WPF + VSSDK 18；`ProvideAutoLoad(SolutionExists)` 后台加载；通过 `IVsWindowFrame` 取原生 Git 工具窗口 `ToolWindowPane.Content`，在 WPF 可视化树中定位 `actionsGrid` 插入按钮并右对齐。

---

## AI 写日志配置

独立版与插件版读取同样的配置（仓库中不保存任何密钥）：

1. 优先读取 `%APPDATA%\GitDiffTool\ai.json`：

```json
{
  "baseUrl": "https://your-openai-compatible-endpoint/v1",
  "apiKey": "sk-...",
  "model": "your-model-name"
}
```

接口按 OpenAI 兼容的 `{baseUrl}/chat/completions` 调用。

2. 未配置时回落读取 `~/.qoder/settings.json` 中的 `providers` 配置。

## 构建

环境要求：

- .NET 10 SDK（MyDevTools、GitDiffTool）
- Visual Studio 2026 + .NET Framework 4.8 开发组件（GitCommitAi.Vsix；net48）
- Microsoft Edge WebView2 Runtime（运行时）

```powershell
# 独立 WinForms 工具（AOT 发布）
dotnet publish src\MyDevTools\MyDevTools.csproj -c Release -r win-x64
dotnet publish src\GitDiffTool\GitDiffTool.csproj -c Release -r win-x64

# VS 插件：用 VS 2026 自带的 MSBuild 构建（生成 bin\Debug\net48\GitCommitAi.Vsix.vsix）
& "D:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe" `
  src\GitCommitAi.Vsix\GitCommitAi.Vsix.csproj /t:Build /p:Configuration=Debug

# 安装 VSIX（需先关闭 VS）
& "D:\Program Files\Microsoft Visual Studio\18\Professional\Common7\IDE\VSIXInstaller.exe" `
  src\GitCommitAi.Vsix\bin\Debug\net48\GitCommitAi.Vsix.vsix
```

> 注意：前端源码在 `src\GitDiffTool\Assets\web\`，独立版 GitDiffTool 通过内嵌的 `Assets\web.zip` 使用它。
> 修改前端后需重新打包 `web.zip` 再构建独立版：
> `Compress-Archive -Path src\GitDiffTool\Assets\web\* -DestinationPath src\GitDiffTool\Assets\web.zip -Force`

## 目录结构

```
MyDevTools.sln
src/
  MyDevTools/            # 桌面工具集（JSON / Cron / 时间戳 / URL）
  GitDiffTool/           # 独立版 GitDiffTool
    Assets/web/          # 共用前端（HTML/CSS/JS + Monaco 静态资源）
    Assets/web.zip       # 上述前端的压缩包（内嵌到程序集）
  GitCommitAi.Vsix/      # VS 2026 插件：原生 Git 更改页「AI写日志」按钮
```
