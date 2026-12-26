# BedrockLauncher インストーラー

本体に寄せた見た目の per-user インストーラー（管理者権限不要）。
既定のインストール先は `%LOCALAPPDATA%\Programs\BedrockLauncher`。

## 仕組み

- ペイロードは埋め込みリソース `payload.zip`（publish 済み dist フォルダーの中身。
  zip 直下にファイルがある形でも、`BedrockLauncher/` フォルダー1個に包まれた形でも可）。
- **ペイロード検証**: `PayloadInfo.PayloadSha256` に payload.zip の SHA-256 を入れると、
  展開前に照合し、不一致なら中止する。空の場合、GUI は警告表示＋ログ記録、
  サイレントは未検証ペイロードを入れず終了コード3で拒否する（**publish 時は必ず入れること**）。
- **バージョン**: ペイロード内 `BedrockLauncher.exe` の FileVersion から読む。
  `PayloadInfo.PayloadVersion` は読めなかった場合のフォールバックのみ。
- **トランザクション**: 展開は一時フォルダー（ステージング）へ。配置時は置き換える
  旧ファイルと、前回マニフェスト（`install-manifest.txt`）に載っている旧バージョンの
  残りファイルだけをインストール先内の `.setup-backup-<guid>` へ退避し、追加ファイル・
  作成フォルダーを記録する。失敗・キャンセル時はロールバックして元の状態に戻す
  （ロールバック自体が失敗したら退避フォルダーを残して場所を表示）。
  `data` フォルダーと、ユーザーが自分で置いた未知のファイルは絶対に消さない・上書きしない。
  フォルダー内のジャンクション／シンボリックリンクは辿らない（書き込みも削除も）。
  zip のエントリ名は zip-slip・絶対パス・代替データストリーム・予約名・末尾ドット/空白
  （`./data` や `data.` のような偽装含む）・重複を全部拒否する。
- **キャンセル**: インストール中のキャンセルボタン／ウィンドウを閉じる操作で
  キャンセル＋ロールバック（コミット後の仕上げ段階ではキャンセル不可）。
  アンインストールは開始したらキャンセル不可（中途半端な状態を避ける）。
- **既存インストール検出**: HKCU の Uninstall レジストリ → 既定パスの順に探し、
  見つかればメンテナンス画面（アップグレード／修復／アンインストール）を出す。
  zip 版などからの移行用に、既存 data フォルダーのコピー引き継ぎも選べる
  （コピーなので元は残る。インストール先に data がある場合は上書きせず警告）。
- **事前チェック**: インストール先フォルダーは作らずに（場所の確認だけで空フォルダーを
  残さない）、実際に一時ファイルを作って書込・リネーム・読戻し・削除を確認。
  空き容量はペイロード＋実際に退避する分＋data引き継ぎ分＋余裕で、%TEMP% と
  同じドライブなら合算する。無関係なファイルが1件でもあるフォルダーには警告を出す
  （サイレント時は `/Force` が必要）。ドライブ直下・ユーザーフォルダーそのもの等の
  危険な場所と、長すぎるパス（240文字超）は拒否する。
- **ログ**: `%TEMP%\BedrockLauncherSetup-<日時>-<PID>.log` に常時記録し、成功時は
  インストール先へ `install.log` としてコピー。失敗画面・完了画面から開ける。
  `/Log` のパスは実際に書けるか先に検証し、駄目ならサイレントは終了コード4。
- スタートメニュー（＋任意でデスクトップ）にショートカット作成。
  失敗したら理由を表示し、`.url` 代替を作成する。
- アンインストール登録は HKCU の Uninstall キー（QuietUninstallString 付き）。
  アンインストーラーはインストール先に生成する `uninstall.bat`
  （data を残すか選択可、`/S` で静かに data 保持のまま削除、`/S /RemoveData` で data も削除、
  ログは `%TEMP%\BedrockLauncher-uninstall.log`、遅延削除はリトライ＋結果表示付き）。
  bat はドライブ直下や `BedrockLauncher.exe` の無いフォルダーでは何も消さずに中止し、
  マニフェストに載っているファイルだけを消す。ショートカット・レジストリ・自動更新タスクは
  このインストール先を指している場合だけ消す。
  別exe方式は、セットアップexeが約98MBのペイロード内蔵で複製が重いため不採用。
  GUI アンインストールはメンテナンス画面から直接削除＋検証できる（同じ安全条件）。
- 自動更新タスク自体はランチャー初回起動時に登録される（インストーラーは登録しない）。
- .NET 10 Desktop Runtime が無い場合は警告＋ダウンロードページ＋
  winget があれば winget インストール提案（確認後に可視コンソールで実行）。
- キーボード操作: Enter=次へ、Esc=キャンセル、Tab 順序指定、フォーカス枠表示。
  高コントラスト時はシステムカラーに切替。PerMonitorV2 DPI 対応マニフェスト付き。

## コマンドライン

```
BedrockLauncherSetup.exe [/S] [/D=path] [/NoDesktopShortcut] [/Launch]
    [/MigrateData=path] [/Force] [/Log=path]
BedrockLauncherSetup.exe /Uninstall [/S] [/KeepData|/RemoveData]
BedrockLauncherSetup.exe /?
```

終了コード: 0=成功、1=失敗（アンインストールの一部失敗・残りあり含む）、2=キャンセル、
3=ペイロード問題（欠落・ハッシュ不一致・サイレント時のハッシュ未設定）、
4=引数エラー（書けない `/Log` 含む）、5=ランチャー起動中、6=無関係フォルダー（/Force 必要）。

## publish 手順（メイン側）

```bash
# 1. 本体＋アップデーターを publish して dist/BedrockLauncher を作る（既存手順）
./build-autoupdate.sh

# 2. dist の中身を payload.zip にしてインストーラープロジェクトへ置く
(cd dist/BedrockLauncher && zip -qr ../../modules/BedrockLauncher.Installer/payload.zip .)

# 3. PayloadInfo.cs の PayloadSha256 に payload.zip の SHA-256 を入れる
sha256sum modules/BedrockLauncher.Installer/payload.zip
#    PayloadVersion はフォールバックなので通常は触らなくてよい

# 4. インストーラーを publish（win-x64、framework-dependent）
dotnet publish modules/BedrockLauncher.Installer/BedrockLauncher.Installer.csproj \
    -c Release -r win-x64 --self-contained false \
    -p:EnableWindowsTargeting=true -o dist/installer --nologo
# 成果物: dist/installer/BedrockLauncherSetup.exe
```

`payload.zip` が無い状態でもプロジェクトは壊れない（条件付き Include）。
その場合インストーラーは起動するが、インストール時に
「ペイロードが含まれていません」と表示して止まる。

## 見た目の出典（本体の実定義）

- 背景: `Resources/images/bg/firstlaunchbackground.jpg` ＋ `#7F000000` オーバーレイ
  （`Pages/Welcome/WelcomePage.xaml`）
- カード: `#FF262626`、CornerRadius 2（同上）。区切り線 `#FF313131` 1px、
  ボタン列は右下（`Pages/Welcome/WelcomePageOne.xaml` / `WelcomePageFive.xaml`）
- 緑ボタン: 画像 `Resources/images/ui/panels/MainPagePlayButton.png` ほか
  ホバー/押下/フォーカス画像（`Resources/styles/values/base_values.xaml` の
  `PlayButton.*.Background`、`Resources/styles/variants/buttons/play_button.xaml`
  の `BigGreenButton` / `BigGreenButton_Text`）
- 通常ボタン: `Resources/styles/variants/buttons/dialog_buttons.xaml` の
  `DialogButton`（色は base_values.xaml の `DialogButton.*`）、
  緑版は `DialogButton_Colors_Green.xaml`
- チェックボックス/テキストボックス: `Resources/styles/checkbox.xaml` /
  `textbox.xaml`（色は base_values.xaml の `OptionMark.*` / `TextBox.*`）。
  ラジオボタンは同じ OptionMark 配色で新規作成（メンテナンス画面用）
- 進捗バー: `Pages/MainPage.xaml`（Height 32、Foreground `#FF008542`、背景 Black）
- フォント: Minecraft Ten（見出し）と Noto Sans（本文）。本体の
  `Resources/fonts/` からリンク埋め込み
- アイコン: `Resources/images/icons/launcher_icon.ico`（本体と同じ）
- 免責文言: 本体の `MainWindow_Disclaimer` と同じ文
