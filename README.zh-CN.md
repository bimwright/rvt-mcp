<!-- mcp-name: io.github.bimwright/rvt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/rvt-mcp.png" alt="rvt-mcp" width="160" />
</p>

<h1 align="center">rvt-mcp</h1>

<p align="center">
  面向 Autodesk Revit 2022-2027 的本地 Model Context Protocol (MCP) 网关。
</p>

<p align="center">
  <a href="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#支持的版本"><img src="https://img.shields.io/badge/Revit-2022--2027-186BFF" alt="Revit 2022-2027" /></a>
  <a href="#工具目录"><img src="https://img.shields.io/badge/MCP-266%20tools-6C47FF" alt="MCP 266 tools" /></a>
  <a href="https://github.com/bimwright/rvt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/rvt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | 简体中文 | <a href="README.ja.md">日本語</a>
</p>

## 概览

`rvt-mcp` 将支持 MCP 的 AI 客户端（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 及其他 stdio MCP 客户端）通过原生 .NET API 直接连接到本地 Autodesk Revit 2022-2027 会话。可在本地查询 BIM 构件、视图和明细表、创建与编辑模型、协同 MEP 与结构、管理图纸和导出并运行 C# 脚本，无需云端中转。

| 维度 | 说明 |
|---|---|
| 宿主应用 | Autodesk Revit 2022-2027（Windows 桌面版；工具边界单位为毫米） |
| 架构 | .NET 10 MCP stdio 服务器 + 按 Revit 年份划分的进程内插件 |
| 本地传输 | Loopback TCP (2022-2024) 与 Named Pipe (2025-2027)，会话令牌认证 |
| 工具范围 | 24 个工具集共 266 个类型化工具（默认裸启动 68） |
| 安全控制 | `--read-only`（107 个只读工具）、PID/文档绑定、警告回滚、原子批处理 |
| MCP 协议 | MCP 2026-07-28 stdio（Tools、Tasks、Skills、Prompts、Resources、权限提示、响应体积预算） |
| 许可证 | Apache-2.0 |

## 核心能力

| 领域 | 功能 |
|---|---|
| 查询与模型审计 | 筛选 BIM 构件、检查参数与关联、评估变更影响、审计族、汇总警告与视图命名检查。 |
| 建模与编辑 | 创建标高、轴网、房间、墙体、结构与 MEP 构件；移动、旋转、切换类型、分配工作集或执行 `revit_batch_execute`。 |
| 视图、图纸与标注 | 创建与截取视图、管理视图样板和过滤器、排布图纸与视口、标注构件、创建尺寸和注释记号。 |
| 明细表、材质与参数 | 读取和创建明细表字段与公式、管理项目/共享参数、分配材质并统计工程量。 |
| 几何、房间与链接 | 计算包围盒、体积、碰撞检测和射线投射；管理房间/面积/空间、Revit/CAD 链接与共享坐标。 |
| 导出与检查点 | 导出 PDF、DWG、DGN、DWF、IFC、NWC、FBX、gbXML、图像和 CSV 明细表；支持可选本地保存与检查点。 |
| C# 脚本与 ToolBaker | 运行同步 Roslyn C# (`revit_send_code_to_revit`)，支持结构化 JSON `data`、可复用模块与个人烘焙工具。 |
| 宿主界面与报告 | 实时活动通知卡片、History 与 Issues 检索、带可点击 `revit:` 链接的 Reports 窗口与 15 种界面语言。 |

## 实景展示

https://github.com/user-attachments/assets/5ac2f567-cb60-42e7-8483-bc20f4621f53

*动画演示：agent 为门添加标记并发送报告，点击报告中的链接即可在 Revit 中选中该门。*

<img src="docs/images/agent-reports-demo.gif" alt="AI agent 通过 rvt-mcp 在 Revit 中标注门并发送可点击报告到 Reports 窗口" width="720" />

*Revit 2026 与 Autodesk 示例模型：agent 通过 `rvt-mcp` 批量标注门并向 Revit Reports 窗口发送报告，点击链接即可在 Revit 中直接定位构件。*

详见[工具描述基准](docs/benchmarks/2026-10-18-tool-descriptors.md)和[验证记录](docs/testing/2026-10-18-v1.2.0-validation.md)。

可直接尝试的示例提示词：

- "检查当前活动视图，列出 Level 1 上缺少 Mark 值的门，并发送带可点击链接的报告。"
- "先对墙体 ID `412890` 和 `412891` 做变更影响评估，将类型改为 `Generic - 200mm`，再回读验证结果。"
- "读取 Door Schedule 的字段和数据行，标记重复的 Mark，并将明细表导出为 CSV。"
- "先以 dry-run 模式对齐图纸 `A101` 上的视口，展示移动方案，待我确认后再执行。"

## 快速开始

### 方式一：由 AI Agent 自动安装

将以下提示词粘贴到具备本地终端执行权限的 AI Agent（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 等）：

```text
Check the current version of Revit in this PC and install the BIMwright rvt-mcp latest release for me
```

https://github.com/user-attachments/assets/6e7e817a-4a1d-4bc0-9fe8-05a7da0ca5c4

*动画演示 agent 辅助安装：agent 检查发行版本并给出安装计划，经你确认后安装，再验证结果。*

### 方式二：手动安装（Windows 安装程序或 PowerShell ZIP）

**Windows 安装程序（.exe，自 v2.6.1 起）：** 从 [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest) 下载 `RvtMcp.Setup-<tag>-win-x64.exe`，关闭 Revit 后运行，然后选择 Revit 版本和要连接的 AI 应用。无需管理员权限。该文件尚未进行代码签名，如果 Windows 在运行前提示确认，请先与 `.sha256` 文件核对。如需卸载，请打开 **Windows 设置 -> 应用 -> 安装的应用 -> rvt-mcp**。

**PowerShell Setup ZIP：**

1. **下载最新版本：** 打开 [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest)，下载 `RvtMcp.Setup-<tag>-win-x64.zip` 并解压。
2. **运行安装脚本：** 关闭 Revit，在解压目录打开 PowerShell，先用 `-WhatIf` 预览再安装：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf -Client <name>
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client <name>
```

将 `<name>` 替换为要配置的 MCP 客户端（例如 `claude,codex`；Claude Desktop 请使用 `.mcpb` 扩展）；不传 `-Client` 时不会修改任何客户端配置。

3. **或从源码构建安装：** 关闭 Revit，克隆仓库并构建解决方案（自动部署对应年份插件）：

```powershell
git clone https://github.com/bimwright/rvt-mcp.git
cd rvt-mcp
dotnet build src/RvtMcp.sln -c Debug
```

**验证：** 重启 AI 客户端，在 Revit 中打开模型，确认 **Add-Ins -> RvtMcp** 已开启，然后让 agent 调用 `revit_get_current_view_info`。

完整说明（升级、卸载、NuGet、Claude Desktop MCPB、各客户端配置）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## 架构

```text
AI 客户端 (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
RvtMcp.Server (.NET 10 控制台网关)
  |  Loopback TCP (2022-2024) 或 Named Pipe (2025-2027) + 会话令牌
  v
RvtMcp.Plugin (Revit 2022-2027 分年份插件)
  |  通过 ExternalEvent 调度至 Revit UI 主线程
  v
Autodesk Revit .NET API (2022-2027)
```

- 双进程本地设计：服务器端无 Revit SDK 依赖，无需安装 Revit 即可构建与测试。
- 主线程安全：所有请求均通过 `ExternalEvent` 在 Revit UI 线程串行执行，并带受控警告/错误处理。
- 线程模型、实例发现、Roslyn 隔离与协议细则：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 支持的版本

| 版本 | 插件 TFM | 传输方式 | 说明 |
|---|---|---|---|
| Revit 2022-2024 | `net48` | Loopback TCP | 共用核心源码按年份编译 |
| Revit 2025-2026 | `net8.0-windows7.0` | Named Pipe | 避免 Windows 回环防火墙弹窗 |
| Revit 2027 | `net10.0-windows7.0` | Named Pipe | 原生 .NET 10 宿主目标 |

仅支持完整版 Revit 桌面端（不支持 Revit Viewer）。发布版 Setup ZIP 预打包全部 6 个年份（`2022-2027`）插件。

## 工具目录

| 工具集 | 默认 | 只读 | 总数 | 示例 |
|---|---:|---:|---:|---|
| `query` | 是 | 17 | 17 | `revit_get_current_view_info`, `revit_ai_element_filter`, `revit_survey_change_impact` |
| `create` | 是 | 0 | 8 | `revit_create_level`, `revit_create_grid`, `revit_create_line_based_element` |
| `view` | 是 | 3 | 11 | `revit_create_view`, `revit_capture_view_image`, `revit_set_view_crop` |
| `meta` | 是 | 19 | 32 | `revit_health`, `revit_switch_target`, `revit_batch_execute`, `revit_send_code_to_revit` |
| `documents` | 可选 | 0 | 3 | `revit_save_sync`, `revit_save_checkpoint`, `revit_manage_checkpoints` |
| `modify` | 可选 | 0 | 9 | `revit_move_elements`, `revit_rotate_elements`, `revit_set_element_parameter_values` |
| `delete` | 可选 | 0 | 1 | `revit_delete_element` |
| `schedule` | 可选 | 6 | 11 | `revit_list_schedules`, `revit_get_schedule_data`, `revit_create_schedule` |
| `families` | 可选 | 4 | 10 | `revit_list_loaded_families`, `revit_load_family_from_path`, `revit_audit_families` |
| `graphics` | 可选 | 3 | 12 | `revit_create_view_filter`, `revit_override_element_graphics`, `revit_list_phases` |
| `export` | 可选 | 2 | 16 | `revit_export_pdf`, `revit_export_dwg`, `revit_export_ifc`, `revit_batch_export_sheets` |
| `annotation` | 可选 | 3 | 14 | `revit_tag_elements`, `revit_create_dimensions`, `revit_find_untagged_elements` |
| `mep` | 可选 | 7 | 16 | `revit_create_duct`, `revit_create_pipe`, `revit_connect_mep_elements`, `revit_analyze_mep_network` |
| `sheets` | 可选 | 5 | 14 | `revit_create_sheet`, `revit_list_sheets`, `revit_align_viewports`, `revit_renumber_sheets` |
| `materials` | 可选 | 2 | 10 | `revit_list_materials`, `revit_assign_material_to_element`, `revit_get_material_takeoff` |
| `geometry` | 可选 | 12 | 13 | `revit_clash_detection`, `revit_measure_distance_between_elements`, `revit_create_mesh_shapes` |
| `rooms` | 可选 | 4 | 10 | `revit_list_rooms`, `revit_get_room_boundaries`, `revit_compute_room_finishes` |
| `links` | 可选 | 5 | 12 | `revit_list_linked_models`, `revit_link_revit_model`, `revit_acquire_coordinates_from_link` |
| `parameters` | 可选 | 2 | 8 | `revit_list_shared_parameters`, `revit_create_shared_parameter`, `revit_bind_shared_parameter` |
| `organization` | 可选 | 4 | 10 | `revit_list_view_templates`, `revit_apply_view_template`, `revit_save_selection` |
| `workflows` | 可选 | 1 | 8 | `revit_workflow_clash_review`, `revit_workflow_model_audit`, `revit_workflow_sheet_set` |
| `lint` | 可选 | 4 | 4 | `revit_analyze_view_naming_patterns`, `revit_detect_firm_profile`, `revit_get_model_warnings_summary` |
| `structural` | 可选 | 3 | 12 | `revit_create_structural_column`, `revit_create_structural_beam`, `revit_create_rebar_set` |
| `toolbaker` | 可选 | 1 | 5 | `revit_list_baked_tools`, `revit_run_baked_tool`, `revit_list_bake_suggestions` |
| `modify`（实验性） | 关闭 | 0 | 1 | `revit_preview_changes`，仅在使用 `--enable-preview-changes` 或在 Settings 中开启后列出，见 [docs/tools.md](docs/tools.md#modify-optional---9-tools-0-read-only) |

裸启动注册 **68** 个工具（39 个只读）。`install.ps1` 预设 `"toolsets": ["all"]` 提供 **266** 个工具（107 个只读），含 3 个烘焙建议工具；启用 `--enable-adaptive-bake` 之前建议列表为空。完整目录：[docs/tools.md](docs/tools.md) | 提示词与流程：[docs/workflows.md](docs/workflows.md)。

## 安全与权限

- 仅限本地回环传输，使用每会话随机令牌认证。
- 写入前必须显式确认目标 PID 与当前活动文档（`revit_switch_target`）。
- 未经批准的 Revit 警告和错误默认回滚并记录到本地故障账本（[docs/controlled-failures.md](docs/controlled-failures.md)）。
- `--read-only` 在注册阶段即移除所有写入、文件导出和代码执行工具（全工具集共 107 个只读工具）。
- `revit_send_code_to_revit` 在 Revit 进程内以完全信任模式执行 C#；不需要时请启用 `--disable-send-code` 或 `--read-only`。
- 切勿批准宽泛的 `mcp__rvt-mcp__*` 通配符；请使用 [docs/safety.md](docs/safety.md) 中经测试校验的 107 个只读白名单。
- 安全策略、多实例绑定、响应预算和可选日志：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md)。

## 详细文档

| 文档 | 主题 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | 进程模型、ExternalEvent 线程调度、实例发现、通信协议 |
| [AGENTS.md](AGENTS.md) | AI Agent 安装与操作协议 |
| [docs/install.md](docs/install.md) | Setup ZIP、升级、卸载、NuGet、Claude Desktop MCPB、源码构建 |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 配置 |
| [docs/tools.md](docs/tools.md) | 24 个工具集全部 266 个内置 MCP 工具参考 |
| [docs/configuration.md](docs/configuration.md) | CLI 参数、环境变量、JSON 配置、响应预算与日志保留 |
| [docs/safety.md](docs/safety.md) | 目标/文档绑定、107 个只读白名单、权限、C# 脚本与健康检查 |
| [PRIVACY.md](PRIVACY.md) | 无遥测说明、关闭 GitHub 更新检查、本地数据清单与 AI 客户端边界 |
| [docs/host-ui.md](docs/host-ui.md) | 功能区按钮、活动通知卡片、History、Issues、Reports 窗口与 15 种语言 |
| [docs/workflows.md](docs/workflows.md) | 内置 MCP 提示词、安全修改流程、专业指南与冒烟检查 |
| [docs/controlled-failures.md](docs/controlled-failures.md) | 警告策略、参考 Issues、原生对话框决策与挂起操作恢复 |
| [docs/send-code.md](docs/send-code.md) | `revit_send_code_to_revit` 结构化参数、辅助模块与错误处理 |
| [CHANGELOG.md](CHANGELOG.md) | 版本历史与发布说明 |

## 反馈

问题或反馈：<https://bimwright.dev/feedback>

## bimwright 家族

| 仓库 | 范围 | 许可证 |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP 网关（当前仓库） | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP 网关 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP 网关 | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP 网关 | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | 双语 BIM 知识库（ISO 19650 与越南 BIM 法规） | CC-BY-SA 4.0 |

## 许可证

[Apache License 2.0](LICENSE)。Autodesk 与 Revit 为 Autodesk, Inc. 的商标；bimwright 是独立的开源项目。
