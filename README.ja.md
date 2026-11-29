<!-- mcp-name: io.github.bimwright/rvt-mcp -->

**現在のバージョン: v2.5.2。** [変更履歴](CHANGELOG.md)を参照してください。

[ツール記述サイズのベンチマーク](docs/benchmarks/2026-10-18-tool-descriptors.md) · [v1.2.0 検証結果と未検証項目](docs/testing/2026-10-18-v1.2.0-validation.md)（英語。ネイティブ実行性能の測定ではありません）。

**v2.5.2:** [Setup と Claude Desktop MCPB](https://github.com/bimwright/rvt-mcp/releases/tag/v2.5.2)。サーバーのみの NuGet パッケージも含まれます。NuGet.org と MCP Registry への公開は別の手順です。

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/rvt-mcp.png" alt="rvt-mcp" width="180" />
</p>

<h1 align="center">rvt-mcp</h1>

<p align="center">
  Autodesk Revit 向け MCP ゲートウェイ — エージェント用ローカルツール、任意の個人 bake ループ
</p>

<p align="center">
  <a href="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/rvt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#supported-revit-versions"><img src="https://img.shields.io/badge/Revit-2022--2027-186BFF" alt="Revit 2022-2027" /></a>
  <a href="#tools"><img src="https://img.shields.io/badge/MCP-260%20tools-6C47FF" alt="MCP tools" /></a>
  <a href="https://github.com/bimwright/rvt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/rvt-mcp" alt="latest release" /></a>
  <a href="CHANGELOG.md"><img src="https://img.shields.io/badge/changelog-version%20history-informational" alt="changelog" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> · <a href="README.vi.md">Tiếng Việt</a> · <a href="README.zh-CN.md">简体中文</a> · 日本語
</p>

---

## これは何か

**Revit 向けの初期のオール C# MCP 実装 — 2026 年 3 月から研究・実装。**

`rvt-mcp` は MCP クライアントと起動中の Revit セッションをつなぐ**ローカル**ブリッジです。.NET 10 のサーバが stdio で MCP を話し、Revit の年ごと（2022–2027）の薄いアドインが Revit 内で動作します。両者は localhost TCP（≤2024）または named pipe（≥2025）で接続します。すべてマシン内で完結し、全体が C# で、ツール境界の長さは mm です。詳細は [ARCHITECTURE.md](ARCHITECTURE.md)。

エージェントには、よくある Revit 作業のための **typed ツール面**、それ以外のための C# の逃げ道、繰り返すパターンを個人ツールにする**任意**の仕組み（ToolBaker）があります。共有ランタイムから始めて、*自分の*ツールを育ててください。Family Editor でのオーサリングは当面対象外です。

---

## インストール

**使用したいクライアントへのインストールを AI エージェントに依頼できます。** この Windows マシンで PowerShell の実行とローカルファイルの編集ができるエージェント（Claude Code、Codex、Cursor など）が必要です。ローカルツールのない通常のチャットでは実行できません。インストールするエージェントと、Revit ツールを使うクライアントは別でも構いません。[AGENTS.md](AGENTS.md) に従って変更をプレビューし、適用前に確認します。UI 操作やアプリの再起動はユーザーに依頼する場合があります。

**Claude Desktop** の場合は、次を貼り付けてください：

```text
この Windows マシンで Claude Desktop 用に rvt-mcp をインストールしてください。
先に https://github.com/bimwright/rvt-mcp/blob/master/AGENTS.md を読んでください。
Claude Desktop だけを設定し、他のクライアントは設定しないでください。
既存のインストールを確認し、変更をプレビューして書き込み前に確認を求めてください。
UI 操作やアプリの再起動が必要なら明示してください。
```

別のクライアントを使う場合は **Claude Desktop** をその名前に置き換えてください。**Claude Code と Claude Desktop は別の対象です：** インストーラの `claude` は Code、`claude-desktop` は Desktop を指します。

**自分で実行する場合（Claude Desktop、直接設定）。** Revit を閉じ、Claude Desktop を完全に終了（トレイのプロセスも含む）してから PowerShell で：

```powershell
$tag = (Invoke-RestMethod https://api.github.com/repos/bimwright/rvt-mcp/releases/latest).tag_name
$dir = "$env:TEMP\RvtMcp.Setup-$tag-win-x64"
Invoke-WebRequest "https://github.com/bimwright/rvt-mcp/releases/download/$tag/RvtMcp.Setup-$tag-win-x64.zip" -OutFile "$dir.zip"
Expand-Archive "$dir.zip" -DestinationPath $dir -Force
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -WhatIf -Client claude-desktop
# プレビューを確認してから適用：
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Client claude-desktop
```

検出したすべての Revit 2022–2027 にアドインをインストールし、Claude Desktop だけに `rvt-mcp` を登録します（設定は先にバックアップ）。Claude Code は `-Client claude`、複数の指定クライアントはカンマ区切りです。`-Client` を省略すると検出した全クライアントを接続し、`-Client none` は設定を変更しません。サーバは `%LOCALAPPDATA%\Bimwright\rvt-mcp\server\current\rvt-mcp.exe` にあります（[クライアント別手順、Desktop classic/MSIX のパスを含む](docs/mcp-client-wiring.md)）。

**動作確認：** AI クライアントを再起動し、Revit でモデルを開き、リボン（**アドイン**（Add-Ins）→ **RvtMcp**）で MCP を開始して、エージェントに `revit_get_current_view_info` を呼ばせます。アクティブビューの名前と種類が返れば成功です。

**更新：** Revit と gateway を使用するクライアントを終了し、データフォルダーをバックアップしてから、新しいインストーラで上書き更新します。先にアンインストールは不要で、設定と ToolBaker データは保持されます。MCPB を使用する場合は `-Client none` を指定し、同じリリースの Setup と拡張機能を更新して、再接続前に Desktop の設定と権限を確認してください。[更新手順](docs/install.md#upgrade)を参照してください。**アンインストール：** `uninstall.ps1 -Yes` はアドインとサーバーを削除します。`-Purge` を付けない限り個人データは残ります。クライアントのエントリも削除するには、先に `install.ps1 -Uninstall -Client auto` を実行してください。

**v0.8.1 または v0.6.x からの更新：** これらのバージョンは設定と ToolBaker データを `%LOCALAPPDATA%\RvtMcp\` に保存します。v1.0.0 は `%LOCALAPPDATA%\Bimwright\rvt-mcp\` を使い、インストーラが旧フォルダーをそこへ移動します。先に Revit とすべての MCP クライアントを閉じてください。実行中の旧サーバーがフォルダーをロックするためです。PowerShell で `Test-Path "$env:LOCALAPPDATA\RvtMcp"` を実行すると存在を確認できます。インストーラが `Both … exist` または `Could not move …` で停止した場合、移動した分は元に戻されています。設定と ToolBaker データがあるフォルダーを残し、もう一方は削除せず **名前を変更**（例：`RvtMcp.bak`）し、そのフォルダーを使っていたクライアントを閉じてから、インストーラを再実行してください。

**Claude Desktop 拡張（MCPB、任意）：** エージェントによるインストールでは上の直接設定を既定とします。拡張/設定 UI を使いたい場合は `-Client none` で Setup を実行し、Desktop の拡張 UI から `.mcpb` をインストールします。**どちらか一方だけを使ってください。** `-Client none` は既存の手動登録を削除しません。Setup と同じ選択済み release の bundle を使用してください。拡張は gateway/アドインをインストールせず、その release の正確な server build を必要とします。署名の状態は release notes で確認してください。[MCPB のインストールと設定](docs/install.md#claude-desktop-mcpb)を参照してください。

---

## 動画

rvt-mcp を使ったコミュニティ動画です。動画内のインストール手順はこの README より古い場合があります。上記の手順に従ってください。

- [Connecting ChatGPT Astra to Revit | Testing AI Changes in a Real Project](https://www.youtube.com/watch?v=J-i057B-3dI) — Revit Mentor
- [Exploring Revit + GPT 6 Astra](https://www.youtube.com/watch?v=2_W1uLn6s_I) — BIM Pure
- [GPT-6 Astra Built a Revit House in 14 Minutes](https://www.youtube.com/watch?v=pkFnSQ9Bapg) — Archi Vlogs

---

## Tools

以下のツール数は現在のビルドに対応します（`all` が 260 件、adaptive bake が 263 件、素の既定が 66 件）。

| モード | Tools | 注記 |
|--------|------:|------|
| 新規インストール | **260** | `install.ps1` が `rvtmcp.config.json` に `"toolsets": ["all"]` をシード |
| 素の `rvt-mcp.exe` | **66** | `query` + `create` + `view` + `meta` |
| `--toolsets all` | **260** | フルカタログ |
| `all` + adaptive bake | **263** | 提案ライフサイクル 3 ツールを追加 |

件数に個人 baked ツールは含みません。インストーラーがシードするのは `rvtmcp.config.json` に `toolsets` が未設定の場合のみ——独自リストはアップグレード後も残り、キー削除（または独自 CSV）で素のサーバーは 66 ツールに戻ります。Read-only は `ReadOnly=true` のツールだけを残すため、混在 toolset 内の読み取りツールも使えます。既定の出力が inline でも、ファイルを書けるツールは除外されます。エージェント報告はユーザーごとの報告データのみを書くため、許可されます。

| Toolset | 範囲 |
|---------|------|
| `query` | ビュー、選択、フィルタ、統計、パラメータ、関係、ワークセット、グループ/アセンブリ |
| `create` | 通り芯、レベル、部屋、線/点/面要素、グループ |
| `view` | ビュー作成、シート配置補助、キャプチャ、クロップ/縮尺 |
| `meta` | ドキュメント状態、バッチ（最大 20）、複数 Revit、最近のモデル、プロジェクト情報、purge（MVP）、メッセージ、send_code、エージェント報告 |
| `documents` | オプトインのローカルモデル/ファミリー保存とチェックポイント管理、workshared のローカル保存。[document lifecycle](docs/document-lifecycle.md) を参照。 |
| `lint` | ビュー命名、firm-profile、警告サマリ |
| `schedule` | 集計表 list/作成、フィールド、式、データ |
| `families` | ロード/アンロード、タイプ、インスタンス、監査、`.rfa` エクスポート（プロジェクト側） |
| `modify` | 操作/着色、パラメータ、タイプ変更、ワークセット |
| `delete` | id 削除 |
| `annotation` | タグ、文字、寸法、塗り、キーノート、検査 |
| `export` | PDF/DWG/IFC/NWC、部屋データなど |
| `mep` | システム、コネクタ、ネットワーク、端末配置など |
| `graphics` | ビューフィルタ、オーバーライド、可視/フェーズ |
| `toolbaker` | list/run baked；adaptive 時のみ提案ツール |
| `sheets` | シート、タイトルブロック、リビジョン、番号変更、ビューポート配置 |
| `materials` | マテリアル、外観、割当、拾い |
| `geometry` | BBox、測距、干渉、体積/面積… |
| `rooms` | 部屋/面積/スペース、仕上、セパレータ |
| `links` | Revit/CAD リンク、座標監査、座標の取得/公開 |
| `parameters` | プロジェクト/共有パラメータ |
| `organization` | 保存選択、ビューテンプレート |
| `workflows` | 干渉/監査/シート/拾い系の複合 |
| `structural` | 柱梁基礎、鉄筋、荷重… |

### セッション開始時の health

必要に応じて対象の Revit を選択し、`revit_health()` を呼び出します。既定はオフラインで、`--read-only` やモデル未開放時にも使用できます。`revit_health(check_updates=true)` を明示した場合のみ、実行中の gateway とアドインを同じ公式 stable release と比較します。証拠が不足する場合は `unknown` のままです。更新提案は `update_guidance.mode=prepare_update` かつ `bundle_update_proposal_allowed=true` の場合に限ります。Health はインストール、モデルの終了、プロセスの再起動を行いません。Revit がダイアログ待機中でも応答します。document 情報は `document_observed_utc` 時点の UI 観測であり、現在の document や書き込み可能状態の確認ではありません。再接続後、同じ接続の新しい `initialize.serverInfo` と `tools/list` の health runtime metadata/schema/annotations を `client_verification` と照合してください。サーバーはクライアントのキャッシュ更新を確認できません。

### 引数エラー

必須パラメーターが欠けた呼び出しは実行されず、`INVALID_ARGUMENT` と `invalid_arguments`（`missing`、`did_you_mean` 付きの `unknown`、`received`、`expected`）を返します。パラメーター名は大文字と小文字を区別し、ツールによって snake_case と camelCase が混在するため、`did_you_mean` に従ってください。パラメーターでないキーがあっても呼び出しは止まりません。そのキーは無視され、結果の `_ignored_arguments` に一覧されます。変換できない値は従来どおり `An error occurred invoking '<tool>'.` を返し、正確な原因はサーバーの stderr に出力されます。

### send_code、ToolBaker、リボン、表示言語

`send_code_v2` は JSON の `data`、ヘルパーの `modules`、`compile_only`、`McpTaskResult.Pass/Fail` を使う `result_contract="task_v1"` に対応します。ゲートウェイとアドインの両方で対応が必要です。従来の code-only 通信は維持されます。`revit_save_code_module` でヘルパーを保存し、list/delete は Revit なしで使えます。Read-only または send-code 無効時も list は使えますが、保存・削除・スクリプト実行は無効です。[制限と例](docs/send-code.md#json-inputs-helper-modules-and-explicit-task-results)を参照してください。

- **`revit_send_code_to_revit`**（既定オン）は、合う typed ツールがないときに C# 本体を Revit 内でコンパイルして実行します。`--read-only` または `--disable-send-code` で外れます。[docs/send-code.md](docs/send-code.md) を参照。階段は [docs/stairs-workflow.md](docs/stairs-workflow.md)。
- **ToolBaker：** `revit_list_baked_tools` / `revit_run_baked_tool` には `--toolsets toolbaker` が必要です。Adaptive bake（`--enable-adaptive-bake`、既定オフ）は繰り返しの呼び出しからツールを提案し、accept するまで何も追加されません。Bake のコンパイルは Revit 内で行われ、Visual Studio は不要です。[docs/bake.md](docs/bake.md)。
- **エージェントレポート：** `revit_report_task_result`（`meta`）で、エージェントは作業の完了時にレポートを 1 件残せます。Revit はトーストを表示し、**Reports** ウィンドウにレポートを一覧表示します。レポートには要素を選択したりビューを開いたりするリンクと、rvt-mcp が記録した変更が含まれます。モデルは変更せず、`--read-only` でも使えます。ユーザーがレポートを見たいときは、`revit_show_report` がそのレポートでウィンドウを開きます。[docs/agent-reports.md](docs/agent-reports.md)。

  <img src="docs/images/agent-reports-demo.gif" alt="エージェントが rvt-mcp 経由で Revit のドアにタグを付けてレポートを送り、Reports ウィンドウのリンクで Revit のドアを選択する。別モデルの日本語とドイツ語のレポートも同じ一覧に並ぶ" width="720" />

  *Revit 2026 と Autodesk のサンプルモデル（Snowdon Towers、サンプル意匠、Golden Nugget）。エージェントの作業部分は早送りです。*
- **リボン：** 接続の開始/停止、**History** で過去の呼び出しの検索と再実行、**Reports** でエージェントのレポートの閲覧、完了 **Toast** の切り替え（既定オン）。
- **表示言語：** アドインの UI は 15 言語に対応し、Revit の UI 言語に従います。リボンのスライドアウトにある **Language** ボタンで変更できます。このボタンは **Settings → General → Language** を開きます（`BIMWRIGHT_UI_LANGUAGE` が引き続き優先されます）。ツール名とペイロードは英語のままです。[docs/localization.md](docs/localization.md)。

### アクティビティトーストがある理由

トーストは飾りではなく、作業のフィードバックです。実際に必要だった 3 つの点から生まれました。

- **チャットを見張る必要をなくす。** 実際の MCP ワークフローでは、AI エージェントが長時間作業していても Revit 側には目に見える反応がほとんどありません。エージェントが動いているかを確かめるためだけにチャットを見続けるのは、注意力の無駄です。アクティビティカードは完了したツール呼び出しを知らせるので、更新の合間に別の作業へ移れます。
- **マルチタスクを支える。** メンテナーは複数のデスクトップアプリを並行して開発し、繰り返しテストしています。短い通知なら、すべてのチャットを視界に置かなくてもそれらのセッションを追えます。
- **体験を現代的にする。** Revit 側のフィードバックにより、自動化の反応が分かりやすくなり、モーダルダイアログで作業を中断することもありません。

トーストが伝えるのは **ツール 1 回分の結果** であり、実行中のツールの進捗でも、タスク全体の完了でもありません。連続した結果は 1 枚のカードにまとまります。Revit が最小化されているときやモーダルダイアログで止まっているときは、通知が待たされることがあります。エージェントの作業を確認する代わりにはなりません。

各カードにはゲートウェイ名、Revit の年と直近の呼び出しのエージェント（例：`rvt-mcp 2022 · Claude`。通知元の Revit プロセスの PID `· PID 12345` はカードにポインタを置くとフェードインします）、直近のツール、Success · Failed · Capture のカウントが表示されます。キャプチャのプレビューは少なくとも 5 秒間カードに残ります。

意図的にホバーすると、最新 3 件の結果と各ローカル完了時刻（`HH:mm:ss`）を示すアクティビティタイムラインが開きます。上にスクロールすると、そのカードの以前の呼び出しを読めます。新しい結果は短いスライドインで末尾に追従します（行が上がり、新しい行がフェードインし、結果のドットが弾みます。視覚効果を減らす設定ではどれも表示されません）。古い呼び出しを読んでいる間は位置が保たれます。タイムライン内をクリックしても閉じずに読み続けられ、カードのそれ以外の部分をクリックすると History が開きます。ブランディングをオフにしても動作します。要約は長さが制限され、機微な情報は伏せられ、メモリ内にのみ保持され、カードを閉じると消去されます。スクリプトのオブジェクトや配列は件数で表示し、不完全な調査は不完全と明示されます。サーバー側のみのツールは、この UI 変更ではトースト対象になりません。

トーストは **既定でオン** で、オフにもできます。**Settings → Toast** で、アイドル時間（10/20/30/60 秒、既定 20）と **Show branding**（**既定オフ**、ホバー時にワードマークを表示）を選べます。変更はすぐ反映され、Revit を再起動しても保存されます。アクティビティのフィードバックを得るためにブランディングを表示する必要はありません。

**位置：** **Settings → Toast** で **Horizontal alignment**（左/右）と **Vertical alignment**（上/下）を個別に選べます。既定は左上です。変更は表示中のカードにすぐ反映・保存され、角を変えると保存済みのドラッグ位置は消去されます。**Allow dragging the card** をオンにすると、タイトル行でカードを移動できます。通常のクリックは引き続き History を開きます。ドラッグをオフにしても保存位置は保持され、オンに戻すと復元され、**Reset position** で消去されます。位置は Revit ウィンドウからの相対値で保存され、モニターの作業領域内に収まります。下側に固定したカードは上方向に伸び、スペースがなければ反対側に切り替わります。動きは Windows のアニメーション設定に従います。保存に失敗すると設定の下に表示され、そのセッション中は選択が有効なままです。最新ツール行やタイムライン行にホバーすると、機微情報を伏せた結果、Success/Failed、完了時刻、計測できた場合は所要時間が表示されます。複数の Autodesk アプリ間でのトースト調整は対象外です。

### プロンプト

サーバーには 6 つのワークフローガイドが同梱されており、MCP プロンプト（Claude Code: `/mcp__rvt-mcp__revit_<name>`、Claude Desktop: プロンプトメニュー）、MCP Skills（`skill://revit-<name>/SKILL.md`）、または読み取り専用ツール `revit_get_workflow` から同じ内容を利用できます。

- `revit_getting_started` — 開いているモデルの把握（読み取り専用、既定の設定で動作）。
- `revit_drawing_layout` — `request` を指定：1 枚のシートのビューポートを整列します。まずシート座標の実位置を読み取り（`revit_get_viewport_geometry`）、整列方法を合意し、ドライラン計画を示し（`revit_align_viewports`）、確認後にのみ移動して、結果を再取得します。`query,sheets,view,meta` が必要です。読み取り専用モードでは報告と提案のみです。
- `revit_change` — `change` を指定：関連要素を調べ、要求ごとに最小限の範囲を合意し、具体的な案を確認してから変更し、結果を再取得して理由を会話に記録します。`query,meta` が必要で、`send_code` は不要です。読み取り専用モードでは調査と提案まで行います。不足・不完全な情報は「未確認」とし、再取得を間接的に変更された全要素の一覧とは扱いません。会話の記録は永続的な変更データベースではなく、プロンプトはサーバーが強制するワークフローロックでもありません。
- `revit_model_audit` — モデルの健全性監査：警告、ファミリ、ドライランの purge 候補（`workflows,families,lint,meta` が必要）。
- `revit_pre_issue_check` — 発行前に対象シートを確認します（`sheets,view,annotation,lint,meta` が必要）。シート番号/ID、明示的な番号/名前フィルター、または `all` を指定します。名前付きシートセットにはメンバーシートが必要です。サンプリングされたモデル警告や不完全な確認は、シート単位の合格ではなく **NOT VERIFIED** と報告されます。
- `revit_stairs` — `send_code` による階段作成のガイド（確認後にのみ書き込み）。トランザクション/失敗/後片付けのテンプレートを含み、ソースチェックアウトは不要です。

プロンプトに必要な toolset が有効でない場合は、追加すべき `--toolsets` の行をそのまま答えます。中途半端な構成で何かが実行されることはありません。足りないツールが許す限り read-only の保護は維持され、書き込み可能な toolset を必要とするプロンプトは、設定を黙って変えずに矛盾を説明します。プロンプトはエージェントへの指示であり、サーバーが強制するワークフローのロックではありません。

`revit_save_skill` と `revit_delete_skill` を使って、独自の Markdown ワークフロースキルを rvt-mcp のローカル領域（`%LOCALAPPDATA%\Bimwright\rvt-mcp\skills\<name>\SKILL.md`）に保存・削除することもできます（Revit 接続は不要、`--read-only` では非表示）。保存したスキルはサーバーを再起動せずに MCP Skills（`skill://<name>/SKILL.md`）と `revit_get_workflow` から即座に利用でき、同梱ガイドの上書き・削除は禁止され、すべてのサーバー安全制御が適用されます。

---

## 設定

**v1.2.2:** 過去の Issues はレビュー記録であり、後続の書き込みをロックしません。Warning の既定は `rollback`。**Settings → General → Safety** または JSON/env/CLI で明示的に `accept-and-log` を選択できます。Error、corruption、不完全な capture、現在の保存障害では引き続き rollback します。`revit_get_failure_records` と `revit_get_operation_status` はモーダル中もローカル記録を読めます。pending/unknown の処理を自動再実行しないでください。[方針と検証範囲（英語）](docs/controlled-failures.md)を参照してください。

v1.0.0 以降、サーバーは `_changes` とモデル別のローカル履歴 `_history` を返します。履歴は call log と独立して既定で有効です。記録を止めるには `--disable-change-history` を指定します。`meta` の `revit_record_change` は明示した call ID に理由を関連付け、`revit_get_change_records` は履歴を検索します。プライバシー、制限、復旧は [変更の記録](docs/change-tracking.md) を参照してください。

`revit_survey_change_impact` は `query` にある読み取り専用ツールです。send-code が無効でも使用できます。要求ごとに `scopeThreshold` が必要で、ビュー／集計表の走査は `maxViews > 0` の明示指定時のみ行います。不完全な結果と履歴用の信頼済みスナップショットの違いは [変更影響調査](docs/change-survey.md) を参照してください。

優先度（高い方が勝つ）：**CLI → env（`BIMWRIGHT_*`）→** `%LOCALAPPDATA%\Bimwright\rvt-mcp\rvtmcp.config.json`。

| 設定 | CLI | Env | JSON |
|------|-----|-----|------|
| ターゲットセレクター | `--target 2024` / `--target pid:12345` | `BIMWRIGHT_TARGET` | `target` |
| Toolsets | `--toolsets query,create` | `BIMWRIGHT_TOOLSETS` | `toolsets` |
| 読み取り専用 | `--read-only` | `BIMWRIGHT_READ_ONLY=1` | `readOnly` |
| send_code | `--enable-send-code` / `--disable-send-code` | `BIMWRIGHT_ENABLE_SEND_CODE` | `enableSendCode` |
| Call log | `--enable-call-log` / `--disable-call-log` | `BIMWRIGHT_ENABLE_CALL_LOG` | `enableCallLog` |
| Warning policy（既定 `rollback`） | `--warning-policy <mode>` | `BIMWRIGHT_WARNING_POLICY` | `warningPolicy` |
| Change history (default ON) | `--enable-change-history` / `--disable-change-history` | `BIMWRIGHT_ENABLE_CHANGE_HISTORY` | `enableChangeHistory` |
| Response guard | `--enable-response-guard` / `--disable-response-guard` | `BIMWRIGHT_ENABLE_RESPONSE_GUARD` | `enableResponseGuard` |
| Warn bytes | `--response-warn-bytes` | `BIMWRIGHT_RESPONSE_WARN_BYTES` | `responseWarnBytes` |
| Strong warn bytes | `--response-strong-warn-bytes` | `BIMWRIGHT_RESPONSE_STRONG_WARN_BYTES` | `responseStrongWarnBytes` |
| Budget bytes | `--response-budget-bytes` | `BIMWRIGHT_RESPONSE_BUDGET_BYTES` | `responseBudgetBytes` |
| Transport cap | `--max-response-bytes` | `BIMWRIGHT_MAX_RESPONSE_BYTES` | `maxResponseBytes` |
| spill ファイルの保持時間（既定 36 時間） | `--spill-retention-hours <n>` | `BIMWRIGHT_SPILL_RETENTION_HOURS` | `spillRetentionHours` |
| エージェントレポートの保持期間（既定 30 日） | — | — | `reportRetentionDays` |
| すべてのログを保持（既定オフ、ゲートウェイと Revit プロセス） | — | `BIMWRIGHT_KEEP_ALL_LOGS=1` | — |
| LAN バインド（プラグイン） | — | `BIMWRIGHT_ALLOW_LAN_BIND=1` | `allowLanBind` |
| `revit_capture_view_image` の追加出力フォルダー（プラグイン、既定なし） | — | `BIMWRIGHT_CAPTURE_ROOTS=D:\Out;E:\Shots` | `captureRoots` |
| ToolBaker 面 | `--enable-toolbaker` / `--disable-toolbaker` | `BIMWRIGHT_ENABLE_TOOLBAKER` | `enableToolbaker` |
| Adaptive bake | `--enable-adaptive-bake` / `--disable-adaptive-bake` | `BIMWRIGHT_ENABLE_ADAPTIVE_BAKE=1` | `enableAdaptiveBake` |
| send_code 本体キャッシュ（bake クラスタ） | `--cache-send-code-bodies` / `--no-…` | `BIMWRIGHT_CACHE_SEND_CODE_BODIES=1` | `cacheSendCodeBodies` |
| send_code journal 永続化 | `--persist-send-code-bodies` / `--no-…` | `BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1` | `persistSendCodeBodies` |
| Journal TTL（1h-14d） | `--persist-send-code-bodies-for 4h` | `BIMWRIGHT_PERSIST_SEND_CODE_BODIES_TTL` | `persistSendCodeBodiesUntil` |
| 完了トースト（既定オン） | リボン **Toast** | `BIMWRIGHT_ENABLE_TOAST=0` | `enableToast` |
| トースト branding（既定オフ、保存あり） | Settings → Toast → **Show branding** | — | `showBranding` |
| 今日はトーストを一時停止（すべての Revit、真夜中まで） | トーストの **Pause for today**、Settings → Toast → **Pause for today** | — | `toastSnoozedDate` |
| トーストのアイドル時間（既定 20 秒） | Settings → Toast → **Idle duration** | — | `toastIdleSeconds` |
| トーストの位置（既定は左上・ドラッグなし、保存あり） | Settings → Toast → **Horizontal / Vertical alignment**、**Allow dragging the card**、**Reset position** | — | `toastHorizontalAlign`, `toastVerticalAlign`, `toastDragEnabled`, `toastDragOffset` |
| UI 言語（アドイン） | リボン **Language** | `BIMWRIGHT_UI_LANGUAGE` | `uiLanguage` |

Warning policy は **Apply / Discard** で保存し、次の MCP call から適用します。実行中の call は変更せず、自動再試行もしません。明示的なクライアント CLI/env のみ host の方針を上書きし、gateway 起動時の JSON は後の Settings 変更を固定しません。Revit プロセスの env override は表示され、その行は編集不可になります。

Journal の選択肢は **1h, 4h, 8h, 12h, 24h, 2d, 7d, 14d** の八つ、既定は 4h です。`persistSendCodeBodiesHours` は整数の時間数（1-336）のままです。長い期間は内容を長く保持しますが、それだけで journal を有効にはしません。

`BIMWRIGHT_KEEP_ALL_LOGS=1`（`true`、`yes`、`on` も可）はすべての記録を保持します。ゲートウェイと Revit アドインはそれぞれ自分のプロセス環境から読むため、両方に設定してください。call log、日次 journal、send-code journal、usage と bake audit の記録、診断ログ、エージェントレポート、自動命名のキャプチャ、最新 5 件を超える Issues → Reset のバックアップの自動削除はすべて行いません。ファイルは引き続きタイムスタンプ付きアーカイブへローテーションします。診断ログは唯一のバックアップを上書きせずタイムスタンプ付きアーカイブへローテーションし、診断ログと旧ログの切り詰めも行いません。削除を止めるだけで、ログを有効にすることも、記録内容や send-code 本体の TTL を変えることもありません。無効化から 7 日後の send-code journal の削除も行いません。これは journal の期限に対する唯一の意図的な例外です。ディスク使用量には上限がなくなります。spill ファイル、checkpoint、discovery ファイル、一時ファイル、インストーラーの処理、Issues → Reset などの明示的な削除は変わりません。有効な場合、起動時に診断ログへ 1 行記録します。

サーバ側フラグ変更後は MCP 接続を再起動し、クライアントが新しいツール一覧を取るようにしてください。

---

## Permissions & auto mode — 自動実行の権限

これらの controls は v1.0.0 から利用できます。v0.8.1 パッケージには新しい switch とツール単位の read-only フィルターはありません。`send_code`、`run_baked_tool`、`report_task_result` は直接呼び出してください。`batch_execute` はこれらを拒否します。

Annotations は各ツールのドキュメントとファイルへの影響を示します。一時的な選択、アクティブビュー、ズームは read-only に含まれます。`send_code` には annotations がありません。自動許可から外し、コード実行ごとに確認してください。Claude Code では下記の read-only allow list のみを使用し、広い `mcp__rvt-mcp__*` wildcard を許可しないでください。この一覧は `--toolsets all` に対応し、選択した toolset では公開数が減る場合があります。

<details>
<summary>Annotations から生成した read-only allow list</summary>

<!-- BEGIN READ_ONLY_ALLOWLIST -->
```json
{
  "permissions": {
    "allow": [
      "mcp__rvt-mcp__revit_activate_view",
      "mcp__rvt-mcp__revit_ai_element_filter",
      "mcp__rvt-mcp__revit_analyze_geometry_complexity",
      "mcp__rvt-mcp__revit_analyze_mep_network",
      "mcp__rvt-mcp__revit_analyze_model_statistics",
      "mcp__rvt-mcp__revit_analyze_sheet_layout",
      "mcp__rvt-mcp__revit_analyze_structural_connections",
      "mcp__rvt-mcp__revit_analyze_usage_patterns",
      "mcp__rvt-mcp__revit_analyze_view_naming_patterns",
      "mcp__rvt-mcp__revit_audit_families",
      "mcp__rvt-mcp__revit_clash_detection",
      "mcp__rvt-mcp__revit_compute_element_area",
      "mcp__rvt-mcp__revit_compute_element_volume",
      "mcp__rvt-mcp__revit_detect_firm_profile",
      "mcp__rvt-mcp__revit_detect_system_elements",
      "mcp__rvt-mcp__revit_describe_api",
      "mcp__rvt-mcp__revit_find_elements_in_volume",
      "mcp__rvt-mcp__revit_find_mep_disconnects",
      "mcp__rvt-mcp__revit_find_overlapping_elements",
      "mcp__rvt-mcp__revit_find_schedule_elements",
      "mcp__rvt-mcp__revit_find_undimensioned_elements",
      "mcp__rvt-mcp__revit_find_untagged_elements",
      "mcp__rvt-mcp__revit_get_assembly_members",
      "mcp__rvt-mcp__revit_get_available_family_types",
      "mcp__rvt-mcp__revit_get_change_records",
      "mcp__rvt-mcp__revit_get_current_target",
      "mcp__rvt-mcp__revit_get_current_view_info",
      "mcp__rvt-mcp__revit_get_document_state",
      "mcp__rvt-mcp__revit_get_element_bounding_box",
      "mcp__rvt-mcp__revit_get_element_centroid",
      "mcp__rvt-mcp__revit_get_element_details",
      "mcp__rvt-mcp__revit_get_element_geometry",
      "mcp__rvt-mcp__revit_get_element_parameters",
      "mcp__rvt-mcp__revit_get_element_relationships",
      "mcp__rvt-mcp__revit_get_failure_records",
      "mcp__rvt-mcp__revit_get_family_instances",
      "mcp__rvt-mcp__revit_get_group_members",
      "mcp__rvt-mcp__revit_get_link_coordinate_system",
      "mcp__rvt-mcp__revit_get_link_elements",
      "mcp__rvt-mcp__revit_get_material_properties",
      "mcp__rvt-mcp__revit_get_material_quantities",
      "mcp__rvt-mcp__revit_get_mep_element_connectors",
      "mcp__rvt-mcp__revit_get_model_warnings_summary",
      "mcp__rvt-mcp__revit_get_operation_status",
      "mcp__rvt-mcp__revit_get_panel_schedule",
      "mcp__rvt-mcp__revit_get_print_settings",
      "mcp__rvt-mcp__revit_get_project_coordinate_system",
      "mcp__rvt-mcp__revit_get_room_boundaries",
      "mcp__rvt-mcp__revit_get_room_openings",
      "mcp__rvt-mcp__revit_get_schedulable_fields",
      "mcp__rvt-mcp__revit_get_schedule_data",
      "mcp__rvt-mcp__revit_get_schedule_definition",
      "mcp__rvt-mcp__revit_get_schedule_formulas",
      "mcp__rvt-mcp__revit_get_selected_elements",
      "mcp__rvt-mcp__revit_get_structural_loads",
      "mcp__rvt-mcp__revit_get_system_inventory",
      "mcp__rvt-mcp__revit_get_titleblock_parameters",
      "mcp__rvt-mcp__revit_get_type_parameters",
      "mcp__rvt-mcp__revit_get_view_visibility",
      "mcp__rvt-mcp__revit_get_viewport_geometry",
      "mcp__rvt-mcp__revit_get_workflow",
      "mcp__rvt-mcp__revit_health",
      "mcp__rvt-mcp__revit_list_areas",
      "mcp__rvt-mcp__revit_list_assemblies",
      "mcp__rvt-mcp__revit_list_available_targets",
      "mcp__rvt-mcp__revit_list_baked_tools",
      "mcp__rvt-mcp__revit_list_code_modules",
      "mcp__rvt-mcp__revit_list_export_settings",
      "mcp__rvt-mcp__revit_list_family_types_in_family",
      "mcp__rvt-mcp__revit_list_groups",
      "mcp__rvt-mcp__revit_list_keynotes",
      "mcp__rvt-mcp__revit_list_linked_cad",
      "mcp__rvt-mcp__revit_list_linked_models",
      "mcp__rvt-mcp__revit_list_loaded_families",
      "mcp__rvt-mcp__revit_list_materials",
      "mcp__rvt-mcp__revit_list_mep_systems",
      "mcp__rvt-mcp__revit_list_phases",
      "mcp__rvt-mcp__revit_list_project_parameter_bindings",
      "mcp__rvt-mcp__revit_list_project_parameters",
      "mcp__rvt-mcp__revit_list_rebar",
      "mcp__rvt-mcp__revit_list_recent_models",
      "mcp__rvt-mcp__revit_list_revisions",
      "mcp__rvt-mcp__revit_list_rooms",
      "mcp__rvt-mcp__revit_list_saved_selections",
      "mcp__rvt-mcp__revit_list_schedules",
      "mcp__rvt-mcp__revit_list_shared_parameters",
      "mcp__rvt-mcp__revit_list_sheets",
      "mcp__rvt-mcp__revit_list_titleblocks",
      "mcp__rvt-mcp__revit_list_view_filters",
      "mcp__rvt-mcp__revit_list_view_templates",
      "mcp__rvt-mcp__revit_list_worksets",
      "mcp__rvt-mcp__revit_load_selection",
      "mcp__rvt-mcp__revit_lookup_message",
      "mcp__rvt-mcp__revit_measure_distance_between_elements",
      "mcp__rvt-mcp__revit_project_point_onto_face",
      "mcp__rvt-mcp__revit_raycast_from_point",
      "mcp__rvt-mcp__revit_report_task_result",
      "mcp__rvt-mcp__revit_get_report_history",
      "mcp__rvt-mcp__revit_select_elements",
      "mcp__rvt-mcp__revit_show_element_in_view",
      "mcp__rvt-mcp__revit_show_issue",
      "mcp__rvt-mcp__revit_show_message",
      "mcp__rvt-mcp__revit_show_report",
      "mcp__rvt-mcp__revit_suggest_view_name_corrections",
      "mcp__rvt-mcp__revit_survey_change_impact",
      "mcp__rvt-mcp__revit_workflow_model_audit"
    ]
  }
}
```
<!-- END READ_ONLY_ALLOWLIST -->

</details>

send_code は ToolBaker と独立して既定 **オン**、call-log は既定 **オフ** です。優先順は CLI > 環境変数 > JSON。認証済みサーバー設定はリクエスト単位でプラグイン設定に優先します。call-log オフでは server journal、plugin `mcp-calls.jsonl`、send-code 本文 journal に書き込みません。メモリ内 History は利用可能です。本文 journal には call-log オンと別の TTL opt-in が必要です。ToolBaker `usage.jsonl` は adaptive-bake 設定に従う別の記録です。

Response guard は既定 **オン**。UTF-8 の警告は 65536 byte、強い警告は 262144 byte 超、budget は 716800 byte、transport cap は 1048576 byte。サーバーは JSON エスケープ、MCP content と metadata も測定します。過大な読み取り結果は絞り込み案付きの `RESPONSE_TOO_LARGE`、完了した書き込みは小さな要約になります。任意コードの出力はローカルファイルに保存し、`mutation_applied: null` を返します。コマンドを再実行せず、そのファイルを確認してください。spill ファイルは既定で 36 時間保持されます（`--spill-retention-hours`、1-8760。無効な値は 36 を使用）。件数上限が、それより新しいファイルを削除することはありません。guard をオフにしても transport cap は残ります。値は整数 >=1024、順序は `warn <= strong <= budget <= max`。budget を下げる場合は警告値も調整してください。

## Supported Revit versions

| Revit | プラグイン TFM | トランスポート |
|-------|----------------|----------------|
| 2022–2024 | .NET Framework 4.8 | TCP |
| 2025–2026 | .NET 8 (`net8.0-windows7.0`) | Named Pipe |
| 2027 | .NET 10 (`net10.0-windows7.0`) | Named Pipe |

フル Revit デスクトップのみで、Revit Viewer は非対応です。CI は 6 つのアドインすべてをビルドしますが、実行時の深さは年で差があります — baked ツールとカスタム C# は使う年で再確認してください。

---

## 複数の Revit インスタンス

サーバーは常に正確に 1 つの Revit インスタンスにバインドします — 同年の複数インスタンスが同時に動いていても同じです。初回呼び出しで暗黙に、または `--target` / `BIMWRIGHT_TARGET` / `revit_switch_target` で明示的にバインドします。セレクター: `auto`、4 桁の年（`2024`）、`pid:<n>`、`id:revit-<year>-<pid>`。`R24` などの旧 R コードは拒否されます。

複数インスタンスが動いているとき — 特に同年が複数あるとき — ターゲットを推測しないでください。書き込み可能なセッションでは:

1. `revit_list_available_targets` を呼ぶ: 稼働中の全インスタンスが `target_id`, `pid`, `host_year`, `window_title`, `source` 付きで列挙されます。
2. `pid` や `window_title` でインスタンスを選ぶ。
3. `revit_switch_target("pid:<n>")` でピン留め — どのセレクター形式でも可、`pid:` が最も明確です。
4. `revit_get_current_target` が現在のバインド、generation、提案された `next_target_id` を表示します。

書き込み可能なセッションのターゲットエラーコードと対処。`--read-only` では下記の起動時選択と再起動を使います。`TARGET_INTERRUPTED` 以外のすべてのコードは、コマンドが**未送信**であることを意味します:

| コード | 意味 | エージェントの対処 |
|---|---|---|
| `NO_TARGET` | セレクターに合う稼働インスタンスがない（暗黙バインド喪失後に候補 0 の場合も） | `revit_list_available_targets` を呼び、Revit / アドインを起動するかセレクターを修正 |
| `TARGET_UNAVAILABLE` | バインド中のインスタンスは生存しているが到達不能 — リスナー停止/再起動中、ディスクリプタ欠落、トークン拒否。バインドは維持される | すぐに再試行。その Revit で MCP を（再）起動するようユーザーに依頼。ユーザーが望まない限り別インスタンスへ切り替えない |
| `TARGET_BUSY` | エンドポイントは存在するが 5 秒以内にハンドシェイクが完了しない — 通常は別エージェント/ゲートウェイが唯一の接続を占有しているか、Revit がブロック中 | 後で再試行。1 つのインスタンスに 2 つのゲートウェイを走らせない |
| `TARGET_LOST` | 明示的にピン留め（`pid:`/`id:`）したインスタンスが終了 | `candidates` を確認し、ユーザーに確認のうえ `revit_switch_target` |
| `TARGET_CHANGED` | 暗黙バインドしたインスタンスが終了し、代替がちょうど 1 つ存在（または呼び出し受付から送信の間にバインドが変化）。コマンドは**未送信**。確認されるまですべての呼び出しがこのコードを返す | 提案されたインスタンス（`window_title`）を確認し、`revit_switch_target` で確定してから呼び出しを繰り返す |
| `AMBIGUOUS_TARGET` | 暗黙バインドしたインスタンスが終了し、2 つ以上が一致 | 一覧し、`pid`/`window_title` で選び `revit_switch_target("pid:<n>")` |
| `TARGET_INTERRUPTED` | コマンドは送信されたが応答前に接続が切断（`sent:true`、`outcome:unknown`） | 書き込みを繰り返す前にモデル状態を確認 |
| `INVALID_TARGET_SELECTOR` | セレクター形式エラーまたは R コード | `auto`、年、`pid:<n>`、`id:<target_id>` を使用 |

**Revit を再起動した後は（Revit を 1 つしか開いていない場合でも）**、書き込み可能なセッションは `TARGET_CHANGED` を返し、`revit_switch_target` が 1 回呼ばれるまで待ちます。別のモデルが開いている可能性があるため、提案されたインスタンスを確認してから呼び出しを繰り返してください。

`revit_switch_target` はセッションのルーティングを変えるため、非 read-only の注釈に従い `--read-only` では公開されません。全 toolset の read-only は102ツールです。起動時に `--read-only --target pid:<n>` を指定し、対象を変更するときはゲートウェイを再起動してください。一覧と現在の対象の参照は引き続き利用できます。

---

## セキュリティとプライバシー

- 既定はローカル：loopback TCP またはローカル named pipe で、`%LOCALAPPDATA%\Bimwright\rvt-mcp\` の discovery ファイルにセッションごとの auth token があります。
- ツール引数はハンドラ実行前にスキーマ検証され、モデルへ返すエラーはサニタイズされます。
- `send_code` は Revit プロセス内で任意の C# を実行します — 強力で危険です。許容できなければ `--read-only` または `--disable-send-code` を使ってください。
- Adaptive bake、body キャッシュ、send_code journal は opt-in で、ユーザプロファイル下に留まります。既定では raw send_code 本体を長期ログに書きません。

詳細：[SECURITY.md](SECURITY.md)、[docs/bake.md](docs/bake.md)。

---

## ドキュメント

| ドキュメント | 内容 |
|--------------|------|
| [AGENTS.md](AGENTS.md) | エージェント向けインストール手順 |
| [docs/install.md](docs/install.md) | インストーラ詳細、更新、アンインストール、開発者/NuGet インストール |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | クライアント別の MCP 接続手順 |
| [ARCHITECTURE.md](ARCHITECTURE.md) | プロセス、転送、DTO 規約 |
| [docs/send-code.md](docs/send-code.md) | send_code のソース形式と失敗処理 |
| [docs/agent-reports.md](docs/agent-reports.md) | エージェントレポート：リンク構文、制限、保存 |
| [docs/bake.md](docs/bake.md) | Adaptive bake と本体プライバシー |
| [docs/localization.md](docs/localization.md) | UI 言語、オーバーライド、ホットリロード |
| [CONTRIBUTING.md](CONTRIBUTING.md) | ビルド、テスト、ツール追加 |
| [CHANGELOG.md](CHANGELOG.md) | リリースノート |

---

## コミュニティからの貢献

コード、不具合報告、再現例、提案が rvt-mcp の改善につながっています。以下の方々に感謝します。

| 貢献者 | 内容 |
|--------|------|
| [@thiagobarretosn-hue](https://github.com/thiagobarretosn-hue) | MEP ネットワークの構成要素、配管システムの処理、ログの無制限な肥大化に関する、再現例付きの不具合報告（[#11](https://github.com/bimwright/rvt-mcp/issues/11)、[#12](https://github.com/bimwright/rvt-mcp/issues/12)、[#22](https://github.com/bimwright/rvt-mcp/issues/22)）。 |
| [@razmikb](https://github.com/razmikb) | ホスト付きファミリの配置と階段/send-code の不具合報告。配置検証、ヘルパークラス対応、失敗処理テストの拡充につながりました（[#13](https://github.com/bimwright/rvt-mcp/issues/13)、[#14](https://github.com/bimwright/rvt-mcp/issues/14)）。 |
| [@Thestreetarckitect](https://github.com/Thestreetarckitect) | ロードマップと対応範囲の明確化につながった Family Authoring Tool Suite の提案（[#7](https://github.com/bimwright/rvt-mcp/issues/7)）。 |
| [@PhanCongVuDuc](https://github.com/PhanCongVuDuc) | プルリクエスト [#15](https://github.com/bimwright/rvt-mcp/pull/15)：モデル未オープン時にも `send_code` を実行できるようにする修正、`revit_switch_target` のヒント修正、そして `revit_open_model` の提案（手直しのうえ v0.8.1 で公開）。 |
| [@BenniOST](https://github.com/BenniOST) | 複数インスタンス時のターゲット選択に関する詳細なレビュー。明示的なターゲット確認、ドキュメント検証、再バインド規則の設計につながりました（[#19](https://github.com/bimwright/rvt-mcp/issues/19)）。 |
| [@maxzalizniak](https://github.com/maxzalizniak) | プルリクエスト [#8](https://github.com/bimwright/rvt-mcp/pull/8)：Revit 2025/2026 で History ボタンが動作しない問題を特定して修正。修正は共同作成者として [#9](https://github.com/bimwright/rvt-mcp/pull/9) に取り込まれ、2027 対応と回帰テストが追加されました。 |
| [@gbwzzy218](https://github.com/gbwzzy218) | プルリクエスト [#28](https://github.com/bimwright/rvt-mcp/pull/28)、[#29](https://github.com/bimwright/rvt-mcp/pull/29)、[#30](https://github.com/bimwright/rvt-mcp/pull/30)（[#26](https://github.com/bimwright/rvt-mcp/issues/26)）：ビューの表示スタイル・向き・カメラビューのツール、壁の上部拘束、`revit_save_document` に取り込まれたテンプレートを上書きしない Save As のパス規則、そして DirectShape メッシュの読み込み。 |
| [@kiselas](https://github.com/kiselas) | プルリクエスト [#27](https://github.com/bimwright/rvt-mcp/pull/27)：型付きの `revit_move_elements` と `revit_rotate_elements`。コミット後に配置を確認し、選択全体をロールバックします。 |

---

## bimwright ファミリー

AI アシスタントと BIM・CAD アプリケーションをつなぐオープンソースのツール。

**bimwright** は **BIM** と **wright** を組み合わせた名前です。wright は、ものを作る人や建てる人を表す古い英語で、*shipwright*（船大工）などに使われます。

[ゲートウェイ名の付け方](https://github.com/bimwright/.github/blob/master/profile/README.md#naming)を参照してください。

- [**rvt-mcp**](https://github.com/bimwright/rvt-mcp) — Autodesk® Revit®
- [**dwg-mcp**](https://github.com/bimwright/dwg-mcp) — Autodesk® AutoCAD®
- [**nwd-mcp**](https://github.com/bimwright/nwd-mcp) — Autodesk® Navisworks®
- [**ipt-mcp**](https://github.com/bimwright/ipt-mcp) — Autodesk® Inventor®
- [**bim-wiki**](https://github.com/bimwright/bim-wiki) — ベトナム語優先の BIM 知識ベース

---

## ライセンス

Apache-2.0 — [LICENSE](LICENSE)。

フォークやリブランドは歓迎します。必要なのはライセンス条項の遵守のみです（`LICENSE` と著作権表示を残し、変更したファイルを明記すること）。rvt-mcp が役に立った場合、スターや製品内での BIMwright への言及をいただけると嬉しいですが、完全に任意です。Issue や PR はいつでも歓迎します。

Revit および Autodesk は Autodesk, Inc. の商標です。bimwright は独立したオープンソースプロジェクトであり、Autodesk とは提携していません。
