# AI Creation Desk · AI 创作台

**一款给 Windows 用户的 ComfyUI 工作台。** 集中管理已有工作流、素材和模型，填写参数后提交任务，在同一个窗口里查看进度和预览生成结果。

[下载 Windows 安装包](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Setup-1.7.1.exe) · [下载便携版](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Portable-1.7.1.exe) · [观看 30 秒实机演示](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Demo-1080p.mp4) · [报告问题](https://github.com/tpos8/ai-creation-desk/issues)

[![AI 创作台实机界面，点击查看 30 秒演示](docs/workbench.jpg)](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Demo-1080p.mp4)

- **运行已有工作流** · 导入画布或 API JSON，输入素材、修改参数并保存预设。
- **追踪任务与结果** · 查看队列、当前节点和失败详情，选择输出目录并预览生成的图片与视频。
- **管理本机资源** · 查找工作流、素材和模型，使用本地 MCP 接口提交任务和查询状态。

需要 64 位 Windows 和可用的 ComfyUI 实例。首次运行可自动识别常见 ComfyUI 安装，便携版需要 WebView2。实机演示使用已有的猫耳 MacBook 垫高架短片作为输入，展示从调节帧率到本地导出和预览的过程。

如果创作台帮你省下了找工作流的时间，欢迎给仓库点个 Star。也欢迎在 Issues 分享你的使用场景。

### English quick start

AI Creation Desk is a Windows x64 workbench for your existing ComfyUI setup. Browse workflows, set inputs and parameters, submit jobs, follow their status, and preview the resulting media. The app also provides a local MCP interface for workflow and job controls.

1. Start ComfyUI and open AI Creation Desk.
2. Select or import a workflow and set its inputs and parameters.
3. Run the workflow and open the result in the job history.

[Windows installer](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Setup-1.7.1.exe) · [Portable EXE](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Portable-1.7.1.exe) · [Demo video](https://github.com/tpos8/ai-creation-desk/releases/download/v1.7.1/AI-Creation-Desk-Demo-1080p.mp4)

## 下载与安装

从 [GitHub Releases](https://github.com/tpos8/ai-creation-desk/releases) 获取最新版。发行版提供 Windows 安装包、便携 EXE 和源码 ZIP。

运行 **AI-Creation-Desk-Setup 文件**。安装包默认安装到当前用户的 `%LOCALAPPDATA%\Programs\WorkflowDesk`，创建开始菜单入口，并可选创建桌面快捷方式。第一次打开会自动识别本机内容。Windows 的「已安装的应用」支持卸载，原有的 ComfyUI 文件、模型和AI 创作台用户数据会保留。

自动识别读取 ComfyUI Desktop 配置和正在运行的本机实例，也会在已挂载的本地磁盘的常见安装层级，以及桌面、文档、下载目录搜索便携版和工作流目录。它加入安装的工作流目录、输入、输出以及通过额外模型路径配置声明的模型目录，并验证运行中的本机地址。更深的项目目录可以在相应页面手动添加。从「连接与 MCP → 本机自动识别」可以重新扫描。索引通过原位置引用文件。

安装包自带 .NET 运行时。如果机器没有 WebView2，安装程序会用随附的微软引导程序联网安装。已有 WebView2 时可离线安装。使用旧便携版的用户可以先从托盘退出旧窗口，再打开已安装的AI 创作台，收藏、中文名、预设和运行记录会继续从原用户资料读取。

## 使用

1. 双击 **AI-Creation-Desk-Portable 文件**。默认连接本机 8188 端口，并索引已发现的 ComfyUI 工作流目录。
2. 从「工作流库」按名称搜索或用图片、视频、音频筛选。可添加本机目录，或导入画布 JSON、API JSON。
3. 在右侧填写提示词、选择素材、调整常用和高级参数。保存的预设仅用于该工作流。点「运行工作流」将任务交给 ComfyUI。
4. 在「运行记录」查看状态和产物。选择工作流时可打开「原生画布」编辑连线、动态控件和子图。

现有工作流的中文显示名称按生成方式命名。功能相同的版本以分辨率、采样步数、版本号或来源区分。名称和原文件名都可搜索。点击列表或详情里的工作流名称即可重命名，点列表中的图标或来源可以查看该工作流的参数。改名继续使用原文件和工作流 ID。

## 运行进度和输出保存

- 「运行记录」显示由工作台或其 MCP 接口提交的任务。排队时显示位置，运行时显示当前节点。节点通过 ComfyUI 提供步数时，进度条显示该节点的百分比。提交或执行失败时，工作台会打开失败详情弹窗。
- 通过「运行记录 → 输出设置」或「连接与 MCP → 输出保存」选择默认目录。提交前可以在工作流参数里选择「本次输出目录」。目录设置在提交时确定。
- ComfyUI 先把文件写到自己的输出目录。工作台在成功后，把任务返回的正式产物另存到所选目录下的独立任务文件夹。保存目录会加入「生成产物」索引。另存出错时，可以在任务详情重试保存。

## 托盘和后台提醒

- 点击主窗口的 × 后，AI 创作台收起到 Windows 通知区域。任务监控、输出保存和 MCP 服务会继续运行。
- 双击托盘里的AI 创作台图标可以还原窗口。右键菜单可打开AI 创作台、查看运行记录或退出AI 创作台。
- 收起期间，任务开始、完成、执行失败、取消以及另存失败会发出 Windows 通知。点击通知可打开对应任务。

## 生成产物和素材库

- 「生成产物」扫描本机 ComfyUI 输出目录和本次工作区成品。可以按图片、视频或音频筛选、预览、打开原文件、定位或另存。新文件可以用「刷新」立即查找。
- 「素材库」扫描本机 ComfyUI 输入目录，也可以添加自己的目录。导入文件或从生成产物、运行记录加入素材时，副本保存在 `%LOCALAPPDATA%\WorkflowDesk\Assets`。取消索引只移除目录关联。
- 两个页面都可按名称、标签、备注搜索，也可以收藏。名称、标签、备注和收藏保存在 `%LOCALAPPDATA%\WorkflowDesk\media.json`。当系统缺少某个媒体格式的解码能力时，可以用「打开」交给系统播放器处理。
- 工作流的媒体参数可从「素材库」选取。工作台会把素材上传至当前 ComfyUI，并填入它返回的文件名。重用时沿用 ComfyUI 上传限制，工作台单文件上限为 192 MB。

## 本地模型

- 「本地模型」索引这台电脑发现的 ComfyUI 安装及共享模型目录。可自行添加其他模型目录，按目录或类型筛选、按名称或路径查找，并按大小排序。
- 每个模型文件右侧都有「删除」。确认框会显示文件名、类型、大小和完整路径。点「确认删除」后，AI 创作台会将该文件移入 Windows 回收站。
- 「管理目录」中的「取消索引」只适用于手动添加的目录，模型文件会保留。MCP 的模型查询接口为只读。

「连接与 MCP」可以切换本机实例和管理索引目录。可先启动自己的 ComfyUI，再在此页设置连接地址。运行时需要 Windows 的 Edge WebView2 Runtime。64 位 Windows 便携版自带 .NET 运行时。

工作台会按当前 ComfyUI 实例显示缺失节点和提交错误。自定义节点、模型以及第三方付费 API 的可用性由该实例决定。部分动态控件和连线需要用原生画布操作。工作流库保存路径索引，预设和历史记录保存在 %LOCALAPPDATA%\WorkflowDesk。单独导入 JSON 时会复制到该目录的 Imports 文件夹。

## MCP

「连接与 MCP」中的「复制 MCP 连接配置」会将带有本机令牌的配置复制到剪贴板。使用支持 Streamable HTTP 的 MCP 客户端连接，地址为 http://127.0.0.1:8765/mcp。请求携带 Authorization Bearer 令牌，客户端配置字段按所用客户端填写。工作台打开时服务可用。

| 工具 | 用途 |
| --- | --- |
| list_workflows | 按名称、类型或收藏查询 |
| inspect_workflow | 返回可改参数、默认值、预设和缺失节点 |
| run_workflow | 按工作流 ID 提交任务，可传参数覆盖值 |
| get_job / list_jobs | 查询任务、队列位置、实时节点进度、错误、产物和保存状态 |
| retry_job_output | 重试把任务产物保存到原选的目录 |
| upload_input | 上传 Base64 媒体，单文件至多 16 MB |
| cancel_queued_job | 取消本工作台尚在队列中的任务 |
| stop_running_job | 对支持定向停止的 ComfyUI 实例请求停止本工作台任务 |
| get_comfy_status | 查询本机引擎连接状态 |
| list_media / get_media | 按 `output` 或 `asset` 分页检索，返回索引 ID 和文件信息 |
| edit_media | 保存媒体名称、标签和备注 |
| save_media_as_asset | 把已索引的生成产物复制到素材库 |
| save_job_media_as_asset | 用任务 ID 和文件索引收录工作台任务的产物 |
| prepare_media_input | 把已索引媒体上传给 ComfyUI，返回可写入参数的 `filename` |
| list_local_models | 只读查询本地模型名称、类型、大小及路径 |

调用顺序为 list_workflows → inspect_workflow → run_workflow → get_job。参数覆盖值使用 inspect_workflow 返回的 key，如 315.prompt 或 104.width。参数键会随工作流变化。上传素材后可把返回的 filename 写入相应媒体参数。任务状态为异步结果，已提交表示 ComfyUI 已接受任务。

## 从源码构建

在安装 .NET 9 SDK 的 Windows x64 电脑上，于源码目录运行

~~~powershell
dotnet publish WorkflowDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
~~~

安装包脚本在 `installer/WorkflowDesk.nsi`。用 NSIS 3.12 的 `makensis` 编译，可通过 `/DAppBinary`、`/DWebViewBootstrapper` 和 `/DSetupOutput` 指定程序、微软 WebView2 Evergreen 引导程序和输出文件的路径。

## 品牌资源

AI 创作台的青绿与琥珀快门标志由内置 ImageGen 生成。`Ui/Guangxu.png` 用于工作台，`Guangxu.ico` 用于 Windows 图标。

<details>
<summary>标志生成提示词</summary>

```text
Use case: logo-brand. Create a distinctly new mark for a Windows creative workflow app named 光序台. One original abstract camera-aperture emblem: four large wide geometric blades turn around one clean square or softly diamond-shaped dark opening, with clear deliberate gaps. Three blades are rich vivid jade teal (#52BC92) and one blade at upper right is warm amber (#E39A43). The blades have slightly softened corners with simple solid silhouettes. The aperture should be compact, dynamic, distinctive and extremely clear at 16 pixels, occupying about 70 percent of the square. Background is perfectly uniform dark pine (#11332C) full-bleed flush to all four edges and corners. Output a single flat square graphic, fully opaque. Use only these three saturated colors; zero white, cream, pale highlights, gradients, textures, borders, transparent pixels, letters, text, shadows, steps, play symbols, three-dimensional rendering, or mockup. A clean professional product icon.
```

</details>

界面设计使用 Finesse UI 的产品工作台原则，实现为 WebView2 中的 HTML、CSS 和 JavaScript。图转换使用连接实例的 ComfyUI 前端，MCP 主机使用官方 C# SDK。
