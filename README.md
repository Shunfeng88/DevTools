# DevTools

个人开发效率工具集，解决方案 `MyDevTools.sln` 下包含三个项目：

| 项目 | 目录 | 说明 |
|---|---|---|
| **MyDevTools** | `src/MyDevTools` | Windows 桌面小工具集（WinForms，.NET 10，AOT 发布） |
| **GitDiffTool** | `src/GitDiffTool` | 独立版 Git 差异查看 / 提交工具（WinForms + WebView2 + Monaco，AOT 发布） |
| **GitDiffTool.Vsix** | `src/GitDiffTool.Vsix` |  Visual Studio 2026 插件版 Git 差异查看 / 提交工具（与独立版共用前端） |

---

## 1. MyDevTools

一个窗口内切换多个工具页的桌面小工具集，工具页通过 `IToolPage` 接口注册到 `ToolCatalog`，扩展新工具只需在 `Tools\<名称>\` 下实现接口并追加一行。

内置工具页：

- **JSON**：格式化/树形查看，支持节点折叠、Ctrl+F 查找、文本视图与树视图切换
- **Cron**：Cron 表达式解析（支持 5/6/7 段），彩色拆解各字段含义，支持星期/月份英文名
- **时间戳**：Unix 时间戳与日期时间互转
- **URL 编解码**：URL 编码/解码，按行处理、默认解码

其他特性：单实例（再次启动自动唤起已开窗口）、窗口位置/大小记忆、粘贴后自动执行。

## 2. GitDiffTool（独立版）

模拟 VS 2026「Git 更改」体验的独立 Git 差异查看/提交工具，适合不打开 VS 时快速看改动、写提交信息。

主要功能：

- **左侧 Git 更改面板**：暂存 / 更改分组文件树、文件状态标记、悬停暂存/取消暂存、全部提交（Ctrl+Enter）、提交框随内容行数自适应高度
- **AI 写日志**：根据暂存区 diff 与历史提交风格调用 OpenAI 兼容接口生成中文提交信息（填入输入框，不自动提交）
- **右侧 Monaco 差异视图**：并排/行内切换、行级 + 词级高亮、上下处跳转、语法着色、概览标尺
- 打开后自动选中第一个未暂存文件；单实例运行（再次启动把已有窗口拉到前台）；深色界面并避免启动白屏

技术要点：WinForms + `WebView2Aot` 内嵌 WebView2，前端页面与 Monaco DiffEditor 以 `web.zip` 形式内嵌，通过 `gitdiff.internal` 虚拟主机加载。要求系统已安装 Microsoft Edge WebView2 Runtime。

## 3. GitDiffTool.Vsix（Visual Studio 2026 插件）

把同一套 Git 差异查看能力嵌入 Visual Studio 2026：左侧是工具窗口，右侧用编辑器文档标签展示差异。

入口：**工具 → GitDiffTool**，打开「GitDiff 更改」工具窗口（首次可拖到左侧停靠，VS 会记住位置）。

左侧「GitDiff 更改」（真实 git）：

- 自动定位当前解决方案所在 git 仓库（无解决方案时回落到上次仓库），不提供切换仓库
- 暂存 / 更改文件树；文件行悬停图标：未暂存为 **撤回（↩，需确认）+ 加号（＋，暂存）**，已暂存为 **减号（－，取消暂存）**
- 提交框、全部提交、AI 写日志
- 顶部：分支显示、刷新、**拉取 / 推送 / 同步**（同步 = 先 pull 再 push）
- 自动刷新：监听到工作区文件或 `.git/index` `HEAD` `refs` 变化后自动更新列表与差异

右侧「GitDiff 差异 - 文件名」文档标签：

- 始终只使用**一个**差异文档标签，点其他文件直接替换内容
- 工作树侧（索引 ↔ 工作树）可直接编辑、Ctrl+S 保存，保存时保留原文件编码（UTF-8/BOM/GB18030）与换行符；未保存自动标记并前置于暂存/提交等操作
- 摘要块列表 + 逐块「暂存区块 / 丢弃区块（二次确认）/ 取消暂存区块」+ 转到源文件
- 工具栏：全部暂存、全部撤消（整文件丢弃工作区改动，二次确认；未跟踪文件会删除）、并排/行内切换、上一处/下一处
- 文档停靠/切换标签时 WebView 自动重建，不丢内容

技术要点：.NET Framework 4.8 WPF + VSSDK 18；通过自定义编辑器工厂（`IVsEditorFactory`）注册 `.gdt` 虚拟差异文档并用 DTE 打开为编辑器文档标签；前端直接嵌入 `src\GitDiffTool\Assets\web.zip`，与独立版共用同一套 HTML/CSS/JS。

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
- Visual Studio 2026 + .NET Framework 4.8 开发组件（GitDiffTool.Vsix；net48）
- Microsoft Edge WebView2 Runtime（运行时）

```powershell
# 独立 WinForms 工具（AOT 发布）
dotnet publish src\MyDevTools\MyDevTools.csproj -c Release -r win-x64
dotnet publish src\GitDiffTool\GitDiffTool.csproj -c Release -r win-x64

# VS 插件：用 VS 2026 自带的 MSBuild 构建（生成 bin\Debug\net48\GitDiffTool.Vsix.vsix）
& "D:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe" `
  src\GitDiffTool.Vsix\GitDiffTool.Vsix.csproj /t:Build /p:Configuration=Debug

# 安装 VSIX（需先关闭 VS）
& "D:\Program Files\Microsoft Visual Studio\18\Professional\Common7\IDE\VSIXInstaller.exe" `
  src\GitDiffTool.Vsix\bin\Debug\net48\GitDiffTool.Vsix.vsix
```

> 注意：前端源码在 `src\GitDiffTool\Assets\web\`，两个项目都通过内嵌的 `Assets\web.zip` 使用它。
> 修改前端后需重新打包 `web.zip` 再构建对应项目：
> `Compress-Archive -Path src\GitDiffTool\Assets\web\* -DestinationPath src\GitDiffTool\Assets\web.zip -Force`

## 目录结构

```
MyDevTools.sln
src/
  MyDevTools/            # 桌面工具集（JSON / Cron / 时间戳 / URL）
  GitDiffTool/           # 独立版 GitDiffTool
    Assets/web/          # 共用前端（HTML/CSS/JS + Monaco 静态资源）
    Assets/web.zip       # 上述前端的压缩包（内嵌到程序集）
  GitDiffTool.Vsix/      # VS 2026 插件（与独立版共用 Assets/web.zip）
```
