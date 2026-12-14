<img align="right" width="104" alt="青い引き出しから顔を出す小鳥" src="https://github.com/brexbrex13/Toridasu/releases/download/v0.5.0/Toridasu.png">

# Toridasu（トリダス）

Windows 11（x64）向けのランチャーです。案件ごとにタブを作り、よく使うファイル、フォルダ、アプリ、Webサイトと付箋を同じデスクに並べられます。

**[最新版の Toridasu.exe をダウンロード](https://github.com/brexbrex13/Toridasu/releases/latest/download/Toridasu.exe)**  
[リリース一覧・更新内容](https://github.com/brexbrex13/Toridasu/releases) ｜ [ライセンス表記](https://github.com/brexbrex13/Toridasu/releases/latest/download/THIRD-PARTY-NOTICES.txt)

## はじめに

1. 書き込みできる専用フォルダに `Toridasu.exe` を置き、起動します。インストールや .NET の追加は不要です。
2. デスクにファイルやフォルダをドラッグして登録します。元のファイルは移動しません。
3. デスクの空白を右クリックして「付箋を追加」を選びます。付箋にマウスを重ねると本文を確認でき、クリックで編集できます。

**Ctrl + Alt + Space** で呼び出せます。× ボタンでトレイに格納し、終了するときはトレイアイコンの右クリックメニューを使います。

## 更新とデータ

設定や付箋は EXE と同じ場所の `data` フォルダに保存されます。更新時はアプリを終了して `data` をバックアップし、EXE だけを差し替えてください。

## ソースからビルドする

Windows 11 x64 と .NET 10 SDK を使います。内部のプロジェクト名は ModernLauncher です。

```powershell
dotnet restore ModernLauncher.slnx --locked-mode
dotnet build ModernLauncher.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/ModernLauncher.Tests -c Release --no-build -- artifacts/tests
dotnet publish src/ModernLauncher/ModernLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -p:AssemblyName=Toridasu -p:RootNamespace=ModernLauncher -o artifacts/toridasu
```

配布用の実行ファイルは `artifacts/toridasu/Toridasu.exe` です。テストでは Windows の画面やクリップボードを使用します。

v0.5.0 の公開後にソースを追加しました。[v0.5.0 のソース](https://github.com/brexbrex13/Toridasu/tree/923205967388ee777848a70c149272059fa248ce)はこちらです。
