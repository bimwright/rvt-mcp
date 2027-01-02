<!-- mcp-name: io.github.bimwright/rvt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/rvt-mcp.png" alt="rvt-mcp" width="160" />
</p>

<h1 align="center">rvt-mcp</h1>

<p align="center">
  Cổng Model Context Protocol (MCP) cục bộ cho Autodesk Revit 2022-2027.
</p>

<p align="center">
  <a href="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#phiên-bản-hỗ-trợ"><img src="https://img.shields.io/badge/Revit-2022--2027-186BFF" alt="Revit 2022-2027" /></a>
  <a href="#công-cụ"><img src="https://img.shields.io/badge/MCP-267%20tools-6C47FF" alt="MCP 267 tools" /></a>
  <a href="https://github.com/bimwright/rvt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/rvt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | Tiếng Việt | <a href="README.zh-CN.md">简体中文</a> | <a href="README.ja.md">日本語</a>
</p>

## Tổng quan

`rvt-mcp` kết nối các AI client hỗ trợ MCP (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw và các stdio MCP client khác) trực tiếp tới phiên Autodesk Revit 2022-2027 chạy trên máy bạn thông qua .NET API nguyên bản. Truy vấn đối tượng BIM, view và schedule, dựng và chỉnh sửa mô hình, phối hợp MEP và kết cấu, quản lý bản vẽ, xuất file và chạy C# script hoàn toàn cục bộ không qua cloud.

| Hạng mục | Chi tiết |
|---|---|
| Ứng dụng host | Autodesk Revit 2022-2027 (Windows desktop; đơn vị mm ở ranh giới công cụ) |
| Kiến trúc | MCP stdio server .NET 10 + add-in in-process theo từng năm Revit |
| Kênh cục bộ | Loopback TCP (2022-2024) và Named Pipe (2025-2027), xác thực bằng token |
| Bề mặt công cụ | 267 công cụ trên 24 toolset (69 mặc định) |
| Kiểm soát an toàn | `--read-only` (108 công cụ), ghim PID/mô hình, rollback khi có cảnh báo, batch nguyên tử |
| Giao thức MCP | MCP 2026-07-28 stdio (Tools, Tasks, Skills, Prompts, Resources, gợi ý phân quyền, ngân sách phản hồi) |
| Giấy phép | Apache-2.0 |

## Năng lực chính

| Nhóm | Khả năng thực hiện |
|---|---|
| Truy vấn và kiểm toán | Lọc đối tượng BIM, đọc tham số và quan hệ, khảo sát tác động thay đổi, kiểm toán family, rà cảnh báo và quy ước tên view. |
| Dựng hình và chỉnh sửa | Tạo level, lưới trục, phòng, tường, cấu kiện kết cấu và MEP; di chuyển, xoay, đổi type, gán workset hoặc chạy `revit_batch_execute`. |
| View, sheet và chú thích | Tạo và chụp ảnh view, quản lý view template và filter, bố trí sheet và viewport, gắn tag, đo kích thước và gán keynote. |
| Schedule, vật liệu, tham số | Đọc và tạo bảng thống kê có trường và công thức, quản lý project/shared parameter, gán vật liệu và bóc tách khối lượng. |
| Hình học, phòng và link | Tính hộp bao, thể tích, va chạm và raycast; quản lý room/area/space, link Revit/CAD và hệ tọa độ dùng chung. |
| Xuất file và checkpoint | Xuất PDF, DWG, DGN, DWF, IFC, NWC, FBX, gbXML, ảnh và CSV bảng thống kê; lưu cục bộ và checkpoint theo yêu cầu. |
| C# scripting và ToolBaker | Chạy C# Roslyn đồng bộ (`revit_send_code_to_revit`) với JSON `data`, module tái sử dụng và công cụ baked cá nhân tùy chọn. |
| Giao diện Revit và báo cáo | Theo dõi activity toast, tra History và Issues, mở Reports có link `revit:` nhảy tới đối tượng và đổi 15 ngôn ngữ giao diện. |

## Minh họa thực tế

https://github.com/user-attachments/assets/5ac2f567-cb60-42e7-8483-bc20f4621f53

*Video minh họa: agent gắn tag cửa, gửi báo cáo, và nhấn link trong báo cáo sẽ chọn cửa đó trong Revit.*

<img src="docs/images/agent-reports-demo.gif" alt="AI agent gắn tag cửa trong Revit qua rvt-mcp và gửi báo cáo có link nhảy tới đối tượng trong cửa sổ Reports" width="720" />

*Revit 2026 trên mô hình mẫu Autodesk: agent gắn tag cửa qua `rvt-mcp`, gửi báo cáo vào cửa sổ Reports trong Revit và nhấn link sẽ chọn thẳng đối tượng trong mô hình.*

Xem [benchmark mô tả công cụ](docs/benchmarks/2026-10-18-tool-descriptors.md) và [biên bản kiểm chứng](docs/testing/2026-10-18-v1.2.0-validation.md).

Một số câu lệnh mẫu bạn có thể chạy ngay:

- "Kiểm tra view hiện tại, liệt kê toàn bộ cửa ở Level 1 chưa có giá trị Mark và gửi báo cáo có link nhảy tới đối tượng."
- "Khảo sát tác động thay đổi với tường ID `412890` và `412891`, đổi type sang `Generic - 200mm` rồi đọc lại kết quả."
- "Đọc các trường và dữ liệu của bảng Door Schedule, báo các mã Mark trùng nhau và xuất bảng ra CSV."
- "Căn chỉnh các viewport trên sheet `A101` ở chế độ dry-run trước, trình bày đề xuất rồi chỉ áp dụng khi tôi xác nhận."

## Bắt đầu nhanh

### Cách 1: Cài đặt tự động qua AI agent

Dán prompt sau vào AI agent có quyền chạy lệnh cục bộ (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, ...):

```text
Check the current version of Revit in this PC and install the BIMwright rvt-mcp latest release for me
```

https://github.com/user-attachments/assets/6e7e817a-4a1d-4bc0-9fe8-05a7da0ca5c4

*Video minh họa cách cài bằng agent: agent kiểm tra bản phát hành, trình bày kế hoạch, cài sau khi bạn đồng ý, rồi kiểm tra kết quả.*

### Cách 2: Cài đặt thủ công (Windows Setup hoặc PowerShell ZIP)

**Windows Setup (.exe, từ v2.6.1):** tải `RvtMcp.Setup-<tag>-win-x64.exe` từ [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest), đóng Revit, chạy file, rồi chọn phiên bản Revit và các ứng dụng AI cần kết nối. Không cần quyền quản trị. File chưa có chữ ký số, nên hãy đối chiếu với file `.sha256` nếu Windows hỏi lại trước khi chạy. Muốn gỡ, vào **Windows Settings -> Apps -> Installed apps -> rvt-mcp**.

**PowerShell Setup ZIP:**

1. **Tải bản phát hành mới nhất:** mở [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest), tải `RvtMcp.Setup-<tag>-win-x64.zip` và giải nén.
2. **Chạy bộ cài:** đóng Revit, mở PowerShell tại thư mục vừa giải nén, xem trước với `-WhatIf` rồi cài đặt:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf -Client <name>
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client <name>
```

Thay `<name>` bằng MCP client muốn cấu hình (ví dụ `claude,codex`; Claude Desktop dùng gói mở rộng `.mcpb`); nếu bỏ `-Client` thì không có cấu hình client nào bị thay đổi.

3. **Hoặc cài từ mã nguồn:** đóng Revit, clone kho mã nguồn và build solution (tự triển khai add-in theo từng năm):

```powershell
git clone https://github.com/bimwright/rvt-mcp.git
cd rvt-mcp
dotnet build src/RvtMcp.sln -c Debug
```

**Kiểm tra:** khởi động lại AI client, mở mô hình trong Revit, xác nhận **Add-Ins -> RvtMcp** đang bật và yêu cầu agent chạy `revit_get_current_view_info`.

Hướng dẫn chi tiết (nâng cấp, gỡ cài, NuGet, Claude Desktop MCPB, cấu hình từng client): [docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md).

## Kiến trúc

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP qua stdio
  v
RvtMcp.Server (cổng console .NET 10)
  |  Loopback TCP (2022-2024) hoặc Named Pipe (2025-2027) + token phiên
  v
RvtMcp.Plugin (add-in theo từng năm Revit 2022-2027)
  |  Điều phối ExternalEvent lên luồng UI của Revit
  v
Autodesk Revit .NET API (2022-2027)
```

- Hai tiến trình cục bộ: server không phụ thuộc Revit SDK nên build và test được trên máy không cài Revit.
- An toàn luồng chính: mọi lệnh đều đi qua `ExternalEvent` trên luồng UI của Revit cùng cơ chế kiểm soát cảnh báo/lỗi.
- Chi tiết luồng, phát hiện target, Roslyn và giao thức: [ARCHITECTURE.md](ARCHITECTURE.md).

## Phiên bản hỗ trợ

| Phiên bản | TFM plugin | Kênh truyền | Ghi chú |
|---|---|---|---|
| Revit 2022-2024 | `net48` | Loopback TCP | Shell theo năm biên dịch từ mã nguồn dùng chung |
| Revit 2025-2026 | `net8.0-windows7.0` | Named Pipe | Tránh cảnh báo firewall loopback trên Windows |
| Revit 2027 | `net10.0-windows7.0` | Named Pipe | Đích .NET 10 nguyên bản |

Chỉ hỗ trợ Revit desktop đầy đủ (không hỗ trợ Revit Viewer). Gói Setup ZIP đóng sẵn add-in cho đủ 6 năm (`2022-2027`).

## Công cụ

| Toolset | Mặc định | Chỉ đọc | Tổng | Ví dụ |
|---|---:|---:|---:|---|
| `query` | Có | 17 | 17 | `revit_get_current_view_info`, `revit_ai_element_filter`, `revit_survey_change_impact` |
| `create` | Có | 0 | 8 | `revit_create_level`, `revit_create_grid`, `revit_create_line_based_element` |
| `view` | Có | 3 | 11 | `revit_create_view`, `revit_capture_view_image`, `revit_set_view_crop` |
| `meta` | Có | 20 | 33 | `revit_health`, `revit_switch_target`, `revit_batch_execute`, `revit_send_code_to_revit` |
| `documents` | Tùy chọn | 0 | 3 | `revit_save_sync`, `revit_save_checkpoint`, `revit_manage_checkpoints` |
| `modify` | Tùy chọn | 0 | 9 | `revit_move_elements`, `revit_rotate_elements`, `revit_set_element_parameter_values` |
| `delete` | Tùy chọn | 0 | 1 | `revit_delete_element` |
| `schedule` | Tùy chọn | 6 | 11 | `revit_list_schedules`, `revit_get_schedule_data`, `revit_create_schedule` |
| `families` | Tùy chọn | 4 | 10 | `revit_list_loaded_families`, `revit_load_family_from_path`, `revit_audit_families` |
| `graphics` | Tùy chọn | 3 | 12 | `revit_create_view_filter`, `revit_override_element_graphics`, `revit_list_phases` |
| `export` | Tùy chọn | 2 | 16 | `revit_export_pdf`, `revit_export_dwg`, `revit_export_ifc`, `revit_batch_export_sheets` |
| `annotation` | Tùy chọn | 3 | 14 | `revit_tag_elements`, `revit_create_dimensions`, `revit_find_untagged_elements` |
| `mep` | Tùy chọn | 7 | 16 | `revit_create_duct`, `revit_create_pipe`, `revit_connect_mep_elements`, `revit_analyze_mep_network` |
| `sheets` | Tùy chọn | 5 | 14 | `revit_create_sheet`, `revit_list_sheets`, `revit_align_viewports`, `revit_renumber_sheets` |
| `materials` | Tùy chọn | 2 | 10 | `revit_list_materials`, `revit_assign_material_to_element`, `revit_get_material_takeoff` |
| `geometry` | Tùy chọn | 12 | 13 | `revit_clash_detection`, `revit_measure_distance_between_elements`, `revit_create_mesh_shapes` |
| `rooms` | Tùy chọn | 4 | 10 | `revit_list_rooms`, `revit_get_room_boundaries`, `revit_compute_room_finishes` |
| `links` | Tùy chọn | 5 | 12 | `revit_list_linked_models`, `revit_link_revit_model`, `revit_acquire_coordinates_from_link` |
| `parameters` | Tùy chọn | 2 | 8 | `revit_list_shared_parameters`, `revit_create_shared_parameter`, `revit_bind_shared_parameter` |
| `organization` | Tùy chọn | 4 | 10 | `revit_list_view_templates`, `revit_apply_view_template`, `revit_save_selection` |
| `workflows` | Tùy chọn | 1 | 8 | `revit_workflow_clash_review`, `revit_workflow_model_audit`, `revit_workflow_sheet_set` |
| `lint` | Tùy chọn | 4 | 4 | `revit_analyze_view_naming_patterns`, `revit_detect_firm_profile`, `revit_get_model_warnings_summary` |
| `structural` | Tùy chọn | 3 | 12 | `revit_create_structural_column`, `revit_create_structural_beam`, `revit_create_rebar_set` |
| `toolbaker` | Tùy chọn | 1 | 5 | `revit_list_baked_tools`, `revit_run_baked_tool`, `revit_list_bake_suggestions` |
| `modify` (thử nghiệm) | Tắt | 0 | 1 | `revit_preview_changes`, chỉ hiện khi bật `--enable-preview-changes` hoặc trong Settings, xem [docs/tools.md](docs/tools.md#modify-optional---9-tools-0-read-only) |

Khởi chạy trần bật **69** công cụ (40 chỉ đọc). `install.ps1` cài sẵn `"toolsets": ["all"]` với **267** công cụ (108 chỉ đọc), gồm cả 3 công cụ đề xuất bake; danh sách đề xuất để trống cho đến khi bạn bật `--enable-adaptive-bake`. Danh mục đầy đủ: [docs/tools.md](docs/tools.md) | Prompt và quy trình: [docs/workflows.md](docs/workflows.md).

## An toàn và phân quyền

- Kênh truyền chỉ chạy cục bộ trên loopback và xác thực bằng token ngẫu nhiên mỗi phiên.
- Bắt buộc xác nhận PID và mô hình đang mở trước khi ghi (`revit_switch_target`).
- Cảnh báo và lỗi Revit chưa được chấp thuận mặc định rollback và ghi vào sổ sự cố cục bộ ([docs/controlled-failures.md](docs/controlled-failures.md)).
- Cờ `--read-only` gỡ bỏ toàn bộ công cụ ghi, xuất file và thực thi mã ngay lúc đăng ký (108 công cụ chỉ đọc trên toàn bộ toolset).
- `revit_send_code_to_revit` chạy C# toàn quyền trong tiến trình Revit; tắt bằng `--disable-send-code` hoặc `--read-only` khi không cần.
- Không duyệt wildcard rộng `mcp__rvt-mcp__*`; hãy dùng đúng danh sách 108 công cụ chỉ đọc đã có test đối chiếu tại [docs/safety.md](docs/safety.md).
- Chính sách chi tiết, ghim đa phiên bản, ngân sách phản hồi và nhật ký opt-in: [docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md).

## Tài liệu chi tiết

| Tài liệu | Nội dung |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Mô hình tiến trình, luồng ExternalEvent, phát hiện target, giao thức |
| [AGENTS.md](AGENTS.md) | Hướng dẫn cài đặt và vận hành dành cho AI agent |
| [docs/install.md](docs/install.md) | Setup ZIP, nâng cấp, gỡ cài, NuGet, Claude Desktop MCPB, build từ nguồn |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Cấu hình cho Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw |
| [docs/tools.md](docs/tools.md) | Danh mục đầy đủ 267 công cụ MCP có sẵn trên 24 toolset |
| [docs/configuration.md](docs/configuration.md) | Cờ CLI, biến môi trường, file JSON, ngân sách phản hồi, lưu giữ nhật ký |
| [docs/safety.md](docs/safety.md) | Ghim target/mô hình, danh sách 108 công cụ chỉ đọc, phân quyền, C# scripting, health |
| [PRIVACY.md](PRIVACY.md) | Không telemetry, cách tắt kiểm tra cập nhật GitHub, dữ liệu lưu cục bộ, ranh giới AI client |
| [docs/host-ui.md](docs/host-ui.md) | Ribbon, activity toast, History, Issues, cửa sổ Reports, 15 ngôn ngữ giao diện |
| [docs/workflows.md](docs/workflows.md) | MCP prompt tích hợp, quy trình sửa đổi an toàn, hướng dẫn chuyên sâu và smoke test |
| [docs/controlled-failures.md](docs/controlled-failures.md) | Chính sách cảnh báo, Issues tham khảo, quyết định hộp thoại và khôi phục tác vụ |
| [docs/send-code.md](docs/send-code.md) | Đầu vào có cấu trúc cho `revit_send_code_to_revit`, module hỗ trợ và xử lý lỗi |
| [CHANGELOG.md](CHANGELOG.md) | Lịch sử phiên bản và ghi chú phát hành |

## Góp ý

Sự cố hoặc góp ý: https://bimwright.dev/feedback

## Hệ sinh thái bimwright

| Kho mã nguồn | Phạm vi | Giấy phép |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Cổng MCP cho Autodesk Revit 2022-2027 (kho hiện tại) | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Cổng MCP cho Autodesk AutoCAD 2022-2027 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Cổng MCP cho Autodesk Navisworks Manage 2022-2027 | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Cổng MCP cho Autodesk Inventor 2022-2027 | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | Kho tri thức BIM song ngữ (ISO 19650 và pháp lý BIM Việt Nam) | CC-BY-SA 4.0 |

## Giấy phép

[Apache License 2.0](LICENSE). Autodesk và Revit là thương hiệu của Autodesk, Inc.; bimwright là dự án mã nguồn mở độc lập.
