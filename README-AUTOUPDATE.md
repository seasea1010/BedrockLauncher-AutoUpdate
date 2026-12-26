# BedrockLauncher 自動更新版（フォーク）

本家 [BedrockLauncher](https://github.com/BedrockLauncher/BedrockLauncher)（`lite` ブランチ）に、
「起動時チェック → ダウンロード → 置き換え → 再起動」まで全自動の更新機能などを足したフォークです。
ビルドは GitHub Actions（`.github/workflows/build.yml`）で行い、成果物はドラフトリリースに添付されます。

## 仕組み

本家 zip で上書きするとランチャー本体は本家版に戻ってしまうため、更新処理は本体とは別の
小さなプログラム `BedrockLauncher.AutoUpdater` が担当します。

- ランチャー起動時（設定で ON の場合）
  - 同梱の `autoupdate/` フォルダからアップデーターを `data/autoupdate/` へコピーします
    （`data` フォルダは更新で上書きされないので、アップデーターが生き残ります）。
  - Windows のタスクスケジューラに「BedrockLauncher AutoUpdate」を登録します
    （ログオン時＋毎日12時、ランチャーが起動していない時だけ更新）。
  - 新しい安定版があれば、その場でアップデーターを起動してランチャーは終了し、
    更新後に新しいランチャーが自動で再起動します。
- タスクスケジューラ実行時
  - ランチャーが起動中なら何もしません。起動していなければ最新安定版を
    ダウンロード・検証・インストールします（画面は出ません）。

## 安全対策

- 安定版のみ対象。ベータ／プレリリースは自動インストールしません。
- GitHub API の SHA-256 ダイジェストとサイズを検証します。ダイジェストが無い
  リリースは自動インストールしません。
- zip の展開時に zip-slip（`../` での脱出）、絶対パス、予約名、重複パスを弾きます。
- `data` フォルダは絶対に上書きしません。zip に含まれないファイル（自分で置いたもの）も残ります。
- 上書きするファイルは `.bedrocklauncher-backup/` に退避します。インストール失敗や
  新版が即クラッシュした場合は自動でロールバックして旧版を再起動します。
- 一度失敗したバージョンは自動再試行しません（無限ループ防止）。手動更新では再試行できます。
- ログは `data/autoupdate/autoupdate.log`、状態は `data/autoupdate/state.json` に残ります。

## 使い方

1. `BedrockLauncher-<version>-autoupdate.zip` を展開します。
2. 既存の BedrockLauncher がある場合は、そのフォルダへ中身を上書きコピーしてください
   （`data` フォルダはそのまま残ります）。
3. `BedrockLauncher.exe` を起動します。初回起動でアップデーターの配置と
   タスク登録が行われます。
4. 自動更新の ON/OFF は 設定 → About（バージョン情報）の
   「Automatically download and install launcher updates」で切り替えられます。
   OFF にするとタスクも削除されます。
5. 「Check for Updates」は結果をダイアログで知らせ、「Get Updates」は
   リリースページを開く代わりにその場でダウンロード＆インストールします。

## 注意

- ランチャーのフォルダが書き込み不可（Program Files 等）だと自己更新できません。
  書き込み可能なフォルダに置いてください。
- .NET 10 デスクトップランタイムが必要です（本家と同じ前提）。
- 更新後に本体は本家版になりますが、`data/autoupdate/` のアップデーターと
  タスクスケジューラが残るので、次回以降も自動更新が続きます。
  ただし設定画面の自動更新トグルは本家版には無いので、止めたい場合は
  タスクスケジューラで「BedrockLauncher AutoUpdate」を削除してください。
- 日本語 UI は本家側で未有効化のため、トグルの文言は英語表示です
  （日本語訳キー自体は追加済み）。

## ビルド

```bash
./build-autoupdate.sh
# dotnet が PATH に無い場合: DOTNET=/path/to/dotnet ./build-autoupdate.sh
# Linux でビルドする場合、PostSharp の weaving に WindowsDesktop の
# 参照アセンブリ（ReferenceAssemblyAttribute を外したコピー）が必要です:
# POSTSHARP_SEARCH_PATH=/path/to/patched-ref ./build-autoupdate.sh
```

`dist/BedrockLauncher/` に展開済みフォルダ、`dist/BedrockLauncher-<version>-autoupdate.zip`
に配布用 zip ができます。Windows 上では通常の `dotnet publish` でもビルドできます
（その場合はアップデーターの publish 出力を `autoupdate/` フォルダに入れてください）。

## 変更ファイル

- `BedrockLauncher/Core/AutoUpdatePlanner.cs`（新規）— 更新判定の純粋ロジック
- `BedrockLauncher/Handlers/AutoUpdater.cs`（新規）— アップデーター配置・タスク登録・起動
- `modules/BedrockLauncher.AutoUpdater/`（新規）— スタンドアロン・アップデーター本体
- `BedrockLauncher/Handlers/UpdateHandler.cs` — 起動時自動更新・手動更新の実処理化
- `BedrockLauncher/Program.cs` — 起動時に自動更新チェック
- `BedrockLauncher/Properties/LauncherSettings.cs` — `AutoUpdate` 設定（既定 ON）
- `BedrockLauncher/Pages/Settings/AboutPage.xaml(.cs)` — 自動更新トグル追加
- `BedrockLauncher/Pages/News/Launcher/LauncherNewsPage.xaml.cs` — チェック結果の表示
- `BedrockLauncher/Core/GithubAsset.cs` — `browser_download_url` / `digest` 追加
- ローカライズ（en-US / ja-JP）にトグル文言を追加
- `tests/BedrockLauncher.Pipeline.Tests/AutoUpdatePlannerTests.cs`（新規）— 判定ロジックのテスト
