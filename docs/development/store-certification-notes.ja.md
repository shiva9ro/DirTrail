# Microsoft Store の審査メモ

[English](store-certification-notes.md) | 日本語

パッケージをアップロードした後、Partner Center の「提出オプション」で制限付き機能の用途を説明します。審査担当者へ英語で提出する場合は、[英語版](store-certification-notes.ja.md)の文章を利用できます。

## `runFullTrust` の用途

DirTrail は WinUI 3 のデスクトップファイルマネージャーです。ログイン中の利用者の権限で動作し、Windows のファイルと Shell の API を使用してローカルやネットワーク共有のファイルを扱います。ポータブルデバイスへのアクセス、エクスプローラーとのドラッグ＆ドロップや右クリック連携、本文検索用の同梱プロセスの起動にも使用します。

## `unvirtualizedResources` の用途

利用者が「フォルダーをDirTrailで開く」を有効にしたとき、MSIX の外側で動くエクスプローラーにユーザー別の登録を公開するために使います。対象は `HKEY_CURRENT_USER\Software\Classes\Directory\shell` の既定動詞および `open\command`・`explore\command` の既定値と `DelegateExecute` です。登録は管理者権限を必要とせず、無効化すると DirTrail が管理している値を保存済みの内容へ戻します。

有効化時には `%LOCALAPPDATA%\DirTrail\ShellIntegration` に起動プログラムと復旧情報を配置します。有効なままアンインストールされた場合、次にフォルダーを開いたとき、起動プログラムがパッケージの不在を確認して登録を復元し、エクスプローラーで開きます。復旧後は同梱スクリプトで補助ファイルの削除を試みます。

## 審査での操作手順

1. Windows 11 に導入し、「設定 → Windows連携 → フォルダーをDirTrailで開く」をオンにします。外部からフォルダーを開き、DirTrail のタブで開くことを確認します。
2. オフにして別のフォルダーを開き、以前の動作に戻ることを確認します。
3. 再びオンにしてアンインストールします。同じ方法でフォルダーを開き、エクスプローラーで開くことを2回確認します。
