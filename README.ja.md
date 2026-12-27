<!-- mcp-name: io.github.bimwright/rvt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/rvt-mcp.png" alt="rvt-mcp" width="160" />
</p>

<h1 align="center">rvt-mcp</h1>

<p align="center">
  Autodesk Revit 2022-2027 向けローカル Model Context Protocol (MCP) ゲートウェイ。
</p>

<p align="center">
  <a href="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#対応バージョン"><img src="https://img.shields.io/badge/Revit-2022--2027-186BFF" alt="Revit 2022-2027" /></a>
  <a href="#ツール"><img src="https://img.shields.io/badge/MCP-266%20tools-6C47FF" alt="MCP 266 tools" /></a>
  <a href="https://github.com/bimwright/rvt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/rvt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | <a href="README.zh-CN.md">简体中文</a> | 日本語
</p>

## 概要

`rvt-mcp` は、MCP 対応 AI クライアント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw、その他の stdio MCP クライアント）をネイティブ .NET API 経由でローカルの Autodesk Revit 2022-2027 セッションへ直接接続します。BIM 要素・ビュー・集計表の取得、モデリングと編集、MEP・構造連携、シート管理や書き出し、C# スクリプト実行をクラウド中継なしでローカル完結できます。

| 項目 | 詳細 |
|---|---|
| ホスト製品 | Autodesk Revit 2022-2027（Windows デスクトップ版、ツール境界は mm） |
| 構成 | .NET 10 MCP stdio サーバー + 年別インプロセス Revit アドイン |
| ローカル通信 | Loopback TCP (2022-2024) / Named Pipe (2025-2027)、トークン認証付き |
| ツール構成 | 24 ツールセット計 266 ツール（素の起動時 68） |
| 安全制御 | `--read-only`（107 ツール）、PID/ドキュメント固定、警告時ロールバック、バッチ実行 |
| MCP プロトコル | MCP 2026-07-28 stdio（Tools、Tasks、Skills、Prompts、Resources、権限ヒント、レスポンス予算） |
| ライセンス | Apache-2.0 |

## 主な機能

| 領域 | できること |
|---|---|
| 照会と監査 | BIM 要素のフィルタ、パラメータと関連の参照、変更影響調査、ファミリ監査、警告やビュー命名チェック。 |
| モデリングと編集 | レベル、通り芯、部屋、壁、構造・MEP 要素の作成；移動、回転、タイプ変更、ワークセット割当、`revit_batch_execute`。 |
| ビュー・シート・注釈 | ビュー作成とキャプチャ、ビューテンプレートとフィルタ管理、シートとビューポート配置、タグ、寸法、キーノート。 |
| 集計表・マテリアル・パラメータ | 集計表のフィールド・計算式・データの取得と作成、プロジェクト/共有パラメータ管理、マテリアル割当と数量拾い。 |
| ジオメトリ・部屋・リンク | バウンディングボックス、体積、干渉チェック、レイキャスト；部屋/エリア/スペース、Revit/CAD リンク、共有座標管理。 |
| 書き出しとチェックポイント | PDF、DWG、DGN、DWF、IFC、NWC、FBX、gbXML、画像、CSV 集計表の出力；任意保存とローカルチェックポイント。 |
| C# スクリプトと ToolBaker | 構造化 JSON `data`・共通モジュール対応の同期 Roslyn C# (`revit_send_code_to_revit`) と個人向けベイクツール。 |
| ホスト UI とレポート | リアルタイム通知トースト、History/Issues 検索、`revit:` リンク付き Reports ウィンドウ、15 言語 UI 切替。 |

## デモ

https://github.com/user-attachments/assets/5ac2f567-cb60-42e7-8483-bc20f4621f53

*アニメーションによる解説：エージェントがドアにタグを付けてレポートを送信し、レポート内のリンクをクリックすると Revit でそのドアが選択されます。*

<img src="docs/images/agent-reports-demo.gif" alt="rvt-mcp 経由で Revit のドアにタグ付けし Reports ウィンドウへクリック可能なレポートを送信するデモ" width="720" />

*Revit 2026 と Autodesk サンプルモデル：`rvt-mcp` でドアへタグ付けして Reports ウィンドウへ報告し、リンクをクリックすると Revit 上で該当要素を直接選択します。*

詳細は[ツール記述子ベンチマーク](docs/benchmarks/2026-10-18-tool-descriptors.md)と[検証記録](docs/testing/2026-10-18-v1.2.0-validation.md)を参照してください。

すぐ試せるプロンプト例：

- "アクティブビューを確認し、Level 1 で Mark が空のドアを一覧化して、クリック可能なレポートを送ってください。"
- "壁 ID `412890` と `412891` の変更影響を調査し、タイプを `Generic - 200mm` に変更して結果を読み戻してください。"
- "Door Schedule のフィールドと行を読み取り、重複する Mark を指摘して CSV に書き出してください。"
- "シート `A101` のビューポート整列をまず dry-run で提案し、私の承認後に適用してください。"

## クイックスタート

### 方法 1: AI エージェントによる自動インストール

ローカル端末を実行できる AI エージェント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw など）に以下を貼り付けます：

```text
Check the current version of Revit in this PC and install the BIMwright rvt-mcp latest release for me
```

https://github.com/user-attachments/assets/6e7e817a-4a1d-4bc0-9fe8-05a7da0ca5c4

*エージェントによるインストールのアニメーション解説：エージェントがリリースを確認して計画を示し、承認後にインストールして結果を検証します。*

### 方法 2: 手動インストール（Windows Setup または PowerShell ZIP）

**Windows Setup（.exe、v2.6.1 以降）：** [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest) から `RvtMcp.Setup-<tag>-win-x64.exe` をダウンロードし、Revit を終了してから実行し、Revit のバージョンと接続する AI アプリを選択します。管理者権限は不要です。まだコード署名がないため、実行前に Windows が確認を求めた場合は `.sha256` ファイルと照合してください。削除するには **Windows の設定 -> アプリ -> インストールされているアプリ -> rvt-mcp** を開きます。

**PowerShell Setup ZIP：**

1. **最新リリースを取得：** [GitHub Releases](https://github.com/bimwright/rvt-mcp/releases/latest) から `RvtMcp.Setup-<tag>-win-x64.zip` をダウンロードして展開します。
2. **インストーラーを実行：** Revit を終了し、展開先フォルダで PowerShell を開き、`-WhatIf` で確認してからインストールします：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf -Client <name>
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client <name>
```

`<name>` には設定する MCP クライアント名を指定します（例: `claude,codex`。Claude Desktop は `.mcpb` 拡張機能を使用）。`-Client` を省略した場合、クライアント設定は変更されません。

3. **ソースからビルドする場合：** Revit を終了し、リポジトリをクローンしてソリューションをビルドします（年別アドインを自動配置）：

```powershell
git clone https://github.com/bimwright/rvt-mcp.git
cd rvt-mcp
dotnet build src/RvtMcp.sln -c Debug
```

**動作確認：** AI クライアントを再起動し、Revit でモデルを開いて **Add-Ins -> RvtMcp** が ON であることを確認し、`revit_get_current_view_info` の実行を依頼します。

詳細（アップグレード、アンインストール、NuGet、Claude Desktop MCPB、各クライアント設定）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## アーキテクチャ

```text
AI クライアント (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
RvtMcp.Server (.NET 10 コンソールゲートウェイ)
  |  Loopback TCP (2022-2024) または Named Pipe (2025-2027) + セッショントークン
  v
RvtMcp.Plugin (Revit 2022-2027 年別アドイン)
  |  ExternalEvent で Revit UI スレッドへ安全にマーシャリング
  v
Autodesk Revit .NET API (2022-2027)
```

- 2 プロセス構成：サーバー側は Revit SDK 参照を持たず、Revit 未導入環境でもビルド・テスト可能です。
- メインスレッド安全：全操作を `ExternalEvent` で Revit UI スレッドへ直列化し、警告・エラー制御を行います。
- スレッド制御、検出、Roslyn 分離、プロトコル詳細：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 対応バージョン

| バージョン | プラグイン TFM | 通信方式 | 備考 |
|---|---|---|---|
| Revit 2022-2024 | `net48` | Loopback TCP | 共通ソースから年別シェルをビルド |
| Revit 2025-2026 | `net8.0-windows7.0` | Named Pipe | Windows のループバック FW 警告を回避 |
| Revit 2027 | `net10.0-windows7.0` | Named Pipe | ネイティブ .NET 10 ホスト対応 |

フル機能版 Revit デスクトップのみ対応（Revit Viewer 非対応）。リリース Setup ZIP には 6 年分（`2022-2027`）のアドインを同梱しています。

## ツール

| ツールセット | 標準 | 読取専用 | 件数 | 例 |
|---|---:|---:|---:|---|
| `query` | はい | 17 | 17 | `revit_get_current_view_info`, `revit_ai_element_filter`, `revit_survey_change_impact` |
| `create` | はい | 0 | 8 | `revit_create_level`, `revit_create_grid`, `revit_create_line_based_element` |
| `view` | はい | 3 | 11 | `revit_create_view`, `revit_capture_view_image`, `revit_set_view_crop` |
| `meta` | はい | 19 | 32 | `revit_health`, `revit_switch_target`, `revit_batch_execute`, `revit_send_code_to_revit` |
| `documents` | 任意 | 0 | 3 | `revit_save_sync`, `revit_save_checkpoint`, `revit_manage_checkpoints` |
| `modify` | 任意 | 0 | 9 | `revit_move_elements`, `revit_rotate_elements`, `revit_set_element_parameter_values` |
| `delete` | 任意 | 0 | 1 | `revit_delete_element` |
| `schedule` | 任意 | 6 | 11 | `revit_list_schedules`, `revit_get_schedule_data`, `revit_create_schedule` |
| `families` | 任意 | 4 | 10 | `revit_list_loaded_families`, `revit_load_family_from_path`, `revit_audit_families` |
| `graphics` | 任意 | 3 | 12 | `revit_create_view_filter`, `revit_override_element_graphics`, `revit_list_phases` |
| `export` | 任意 | 2 | 16 | `revit_export_pdf`, `revit_export_dwg`, `revit_export_ifc`, `revit_batch_export_sheets` |
| `annotation` | 任意 | 3 | 14 | `revit_tag_elements`, `revit_create_dimensions`, `revit_find_untagged_elements` |
| `mep` | 任意 | 7 | 16 | `revit_create_duct`, `revit_create_pipe`, `revit_connect_mep_elements`, `revit_analyze_mep_network` |
| `sheets` | 任意 | 5 | 14 | `revit_create_sheet`, `revit_list_sheets`, `revit_align_viewports`, `revit_renumber_sheets` |
| `materials` | 任意 | 2 | 10 | `revit_list_materials`, `revit_assign_material_to_element`, `revit_get_material_takeoff` |
| `geometry` | 任意 | 12 | 13 | `revit_clash_detection`, `revit_measure_distance_between_elements`, `revit_create_mesh_shapes` |
| `rooms` | 任意 | 4 | 10 | `revit_list_rooms`, `revit_get_room_boundaries`, `revit_compute_room_finishes` |
| `links` | 任意 | 5 | 12 | `revit_list_linked_models`, `revit_link_revit_model`, `revit_acquire_coordinates_from_link` |
| `parameters` | 任意 | 2 | 8 | `revit_list_shared_parameters`, `revit_create_shared_parameter`, `revit_bind_shared_parameter` |
| `organization` | 任意 | 4 | 10 | `revit_list_view_templates`, `revit_apply_view_template`, `revit_save_selection` |
| `workflows` | 任意 | 1 | 8 | `revit_workflow_clash_review`, `revit_workflow_model_audit`, `revit_workflow_sheet_set` |
| `lint` | 任意 | 4 | 4 | `revit_analyze_view_naming_patterns`, `revit_detect_firm_profile`, `revit_get_model_warnings_summary` |
| `structural` | 任意 | 3 | 12 | `revit_create_structural_column`, `revit_create_structural_beam`, `revit_create_rebar_set` |
| `toolbaker` | 任意 | 1 | 5 | `revit_list_baked_tools`, `revit_run_baked_tool`, `revit_list_bake_suggestions` |
| `modify`（実験的） | オフ | 0 | 1 | `revit_preview_changes`。`--enable-preview-changes` または Settings で有効にした場合のみ表示。[docs/tools.md](docs/tools.md#modify-optional---9-tools-0-read-only) 参照 |

素の起動では **68** ツール（読取専用 39）を登録します。`install.ps1` は `"toolsets": ["all"]` を設定し **266** ツール（読取専用 107）になり、3 つの bake 提案ツールを含みます。提案は `--enable-adaptive-bake` を指定するまで空です。全一覧：[docs/tools.md](docs/tools.md) | プロンプトと手順：[docs/workflows.md](docs/workflows.md)。

## 安全性と権限

- ローカルループバック専用通信で、セッションごとのランダムトークンで認証します。
- 書き込み前に PID とアクティブドキュメントの明示的な確認が必要です（`revit_switch_target`）。
- 未承認の Revit 警告・エラーは既定でロールバックされ、ローカル障害台帳へ記録されます（[docs/controlled-failures.md](docs/controlled-failures.md)）。
- `--read-only` は登録時に全書き込み・書き出し・コード実行ツールを除外します（全ツールセットで 107 読取専用ツール）。
- `revit_send_code_to_revit` は Revit 内でフル権限の C# を実行します。不要時は `--disable-send-code` または `--read-only` で無効化してください。
- 広範な `mcp__rvt-mcp__*` ワイルドカードは許可せず、[docs/safety.md](docs/safety.md) のテスト検証済み 107 ツール読取専用許可リストを使ってください。
- 詳細ポリシー、複数インスタンス固定、レスポンス予算、任意ログ：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md)。

## ドキュメント

| ドキュメント | 内容 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | プロセス構成、ExternalEvent スレッド、検出、通信プロトコル |
| [AGENTS.md](AGENTS.md) | AI エージェント向け導入・運用手順 |
| [docs/install.md](docs/install.md) | Setup ZIP、更新、削除、NuGet、Claude Desktop MCPB、ソースビルド |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 設定 |
| [docs/tools.md](docs/tools.md) | 24 ツールセット全 266 組み込み MCP ツール一覧 |
| [docs/configuration.md](docs/configuration.md) | CLI フラグ、環境変数、JSON 設定、レスポンス予算、ログ保持 |
| [docs/safety.md](docs/safety.md) | ターゲット/ドキュメント固定、107 読取専用リスト、権限、C# スクリプト、ヘルス |
| [PRIVACY.md](PRIVACY.md) | テレメトリなし、GitHub 更新確認の無効化、ローカル保存データ一覧、AI クライアント境界 |
| [docs/host-ui.md](docs/host-ui.md) | リボン操作、通知トースト、History、Issues、Reports ウィンドウ、15 言語 UI |
| [docs/workflows.md](docs/workflows.md) | 組み込み MCP プロンプト、安全編集フロー、領域別ガイド、スモーク確認 |
| [docs/controlled-failures.md](docs/controlled-failures.md) | 警告ポリシー、参考 Issues、ネイティブダイアログ判断、保留操作の回復 |
| [docs/send-code.md](docs/send-code.md) | `revit_send_code_to_revit` の構造化入力、共通モジュール、エラー処理 |
| [CHANGELOG.md](CHANGELOG.md) | 更新履歴とリリースノート |

## フィードバック

問題・フィードバック：<https://bimwright.dev/feedback>

## bimwright ファミリー

| リポジトリ | 対象 | ライセンス |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP ゲートウェイ（本リポジトリ） | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | バイリンガル BIM ナレッジベース（ISO 19650 およびベトナム BIM 規制） | CC-BY-SA 4.0 |

## ライセンス

[Apache License 2.0](LICENSE)。Autodesk および Revit は Autodesk, Inc. の商標です。bimwright は独立したオープンソースプロジェクトです。
