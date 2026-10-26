# OfficePDFBinderのメニュー取得と実行アーキテクチャ

2026-10-18。FilesのPackagedExplorerCommands.Query/InvokeAsyncと比較。
COM生成をCLSCTX_LOCAL_SERVERに変更しただけでは、このARM64端末のx64版で表示されなかった。

同一のExplorerCommands.cs（パッケージ列挙だけ対象CLSIDに固定）を.NET 8のx64/ARM64で実行。
PDF/XLSXの選択情報を作り、GetState/GetTitle/メニュー項目生成まで検証。Invokeは実行しない。

| 実行方式 | PDF | XLSX |
|---|---|---|
| x64 | 0件、生成時0x800700A0 | 同左 |
| ARM64 | Office PDF Binder で開く | 同左 |

x64から64bit/32bitの起動フラグを指定しても成功しなかった。
前回の生成のみの検証はARM64であり、使用中のx64版の証拠にはなっていなかった。
この端末ではOSと一致するARM64版を使用する。x64 Windows向けのx64ビルドは維持する。
build.ps1はOSアーキテクチャを選び、明示的な-Platform指定にも対応する。

検証用プロジェクト:
C:UsersibraDownloadsDirTrail-menu-probe-306a807640684fbb8e886befbdd48387
このプローブはmetadata-onlyのPDF/XLSX名のファイルを作る。内容解析や変換は行わない。
COM生成・GetState・GetTitleの確認と、実際のWinUIメニュー表示・クリック実行の確認は区別する。