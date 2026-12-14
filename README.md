<img align="right" width="104" alt="青い引き出しから顔を出す小鳥" src="https://github.com/brexbrex13/Toridasu/releases/download/v0.5.0/Toridasu.png">

# Toridasu（トリダス）

Windows 11（x64）向けのランチャーです。案件ごとにタブを作り、よく使うファイル、フォルダ、アプリ、Webサイトと付箋を同じデスクに並べられます。

**[最新版のポータブル ZIP をダウンロード](https://github.com/brexbrex13/Toridasu/releases/latest/download/Toridasu-win-x64.zip)**  
[リリース一覧・更新内容](https://github.com/brexbrex13/Toridasu/releases) ｜ [ライセンス表記](https://github.com/brexbrex13/Toridasu/releases/latest/download/THIRD-PARTY-NOTICES.txt)

## はじめに

1. ZIP を書き込み可能な場所にすべて展開し、`Toridasu` フォルダ内の `Toridasu.exe` を起動します。インストールや .NET の追加は不要です。
2. デスクにファイルやフォルダをドラッグして登録します。元のファイルは移動しません。
3. デスクの空白を右クリックして「付箋を追加」を選びます。付箋にマウスを重ねると本文を確認でき、クリックで編集できます。

**Ctrl + Alt + Space** で呼び出せます。× ボタンでトレイに格納し、終了するときはトレイアイコンの右クリックメニューを使います。

## 更新とデータ

- 終了後に `Toridasu` フォルダ全体を移動してください。起動には同梱の DLL が必要です。設定、付箋、保管庫は `data` 内にあります。
- 旧版から更新する場合は、トレイから終了し、`data` をバックアップしてから新しいフォルダにコピーします。v0.5.0 の保管庫は移動先のファイルを参照します。旧版で登録した通常のリンクは、元の場所で新版を一度起動して設定を保存してからフォルダを移動してください。
- アプリのフォルダ内のファイル、起動プログラム、作業フォルダ、画面配置のパスは保存時に相対化します。外部のファイル、ショートカットの中身や引数内のパスは自動変換しません。
- Windows への自動起動登録と専用 URL 登録は行いません。以前の登録は残ります。自動起動が不要なら、更新前に旧版の設定で無効にしてください。タブや仮想フォルダの起動コマンドは、移動後にコピーし直してください。
- DLL はフォルダ内から読み込みます。Windows 自身の実行履歴や起動した別のアプリの保存先は対象外です。

## ソースからビルドする

Windows 11 x64 と .NET 10 SDK を使います。内部のプロジェクト名は ModernLauncher です。

```powershell
dotnet restore ModernLauncher.slnx --locked-mode
dotnet build ModernLauncher.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/ModernLauncher.Tests -c Release --no-build -- artifacts/tests
dotnet publish src/ModernLauncher/ModernLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=None -p:DebugSymbols=false -p:AssemblyName=Toridasu -p:RootNamespace=ModernLauncher -o artifacts/portable/Toridasu
```

配布時は `artifacts/portable/Toridasu` フォルダ全体を ZIP にまとめます。テストでは Windows の画面やクリップボードを使用します。

v0.5.0 の公開後にソースを追加しました。[v0.5.0 のソース](https://github.com/brexbrex13/Toridasu/tree/923205967388ee777848a70c149272059fa248ce)はこちらです。
