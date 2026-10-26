# Windows標準アイコンと表示切替

## 参考にした実装

手元のFilesの `ViewModels/ShellViewModel.cs` にある `PreloadIconsAsync`、`ApplyCachedThumbnailOrPreloadedIconAsync`、`LoadThumbnailAsync`、`HasPerFileIcon` を確認した。種類別アイコンを共有し、実行形式・ショートカット・特定の拡張子・フォルダーについて個別取得を行う構成である。

`Services/Storage/IconCacheService.cs` は拡張子＋サイズでキャッシュする（MPL-2.0表記）。`Utils/Storage/Helpers/FileThumbnailHelper.cs` はDPIと標準サイズを考慮し、`Helpers/Win32/Win32Helper.Storage.cs:GetIcon` でShell画像を取得する。後者の取得経路にはImageFactoryとシステム画像リストがある。Filesのソースを転記せず、Windows APIを使って既存のDirTrailのキャッシュに接続した。

FilesがEdenより高速という比較結果はない。Edenは通常ファイルを拡張子単位で共有し、個別取得を省く範囲も広い。今回の方針は、Windowsの関連付けとの一致と応答性の両立である。

## 今回の実装

- `Services/ShellIconService.cs:GetTypeAsync`: 拡張子＋物理ピクセルサイズで共有。実在しない仮の名前に `SHGFI_USEFILEATTRIBUTES` を指定して関連付けアイコン番号を取得し、Windowsのシステム画像リストから描画する。対象ファイル自体は開かない。
- `NeedsIndividualIcon` / `GetIndividualAsync`: EXE/BAT/CMD/AHK、LNK/URL、ICO/CUR/ANI/SCR/MSC/APPREF-MSとフォルダーが個別取得の対象。固有アイコンの存在を保証する判定ではない。UNC・割当ネットワークドライブ・Offline/再解析ポイント等の個別取得は省く。
- 通常アイコン用と個別アイコン用は、それぞれ1件の取得枠と8MB上限のキャッシュを持つ。サムネイルは既存の別枠。ネイティブ処理は専用STAで実行し、完了まで枠を占有する。
- `Views/FilePreview.cs`: カラーの代替アイコン → Windowsの種類別アイコン → 必要な場合だけ固有アイコン／サムネイル。個別取得は120ms待ち、画面外・コンテナー再利用・表示切替で待機を取り消す。
- `Views/PreviewImages.cs`: 同じキャッシュデータのBitmapImageを共有する。各行で同じPNGを繰り返しデコードしない。
- 表示方法はペインごとに詳細・一覧・中アイコン・大アイコン・特大アイコン。タイルは48/96/160 DIP。画像取得サイズは表示倍率を反映して16/24/32/48/64/96/128/256pxに揃える。DPI変更時も再取得する。
- サムネイルのキャッシュキーにも要求サイズを含める。中・大・特大アイコンではローカル画像のサムネイルを自動取得する。詳細・一覧では種類別／固有アイコンを表示する。独立したサムネイルボタンは廃止。表示モードは再起動後には保存しない。

## タイルの寸法修正

`FilePane.xaml` のItemsPanelTemplateを中・大・特大で分け、セル寸法96×120、144×168、208×232 DIPを生成時に指定する。以前の `ConfigureTilesPanel` はItemsPanel切替直後とLoaded時にItemsPanelRootを書き換えており、新しいパネルへの反映タイミングに依存していた。画像のStretch.Uniformは維持し、コンテナーは縦方向もStretchにする。表示の欠けの原因候補への修正であり、GUI上の解消はユーザー確認待ち。

### 縦長画像の取得時クロップ修正

上記のセル寸法修正はユーザーが解消を確認。ただし縦長画像の切り抜きは別問題として残っていた。`ThumbnailService.LoadAsync` の `PicturesView` は取得時に横長の比率へクロップするため、描画側のUniformでは元に戻らない。キャッシュ取得・生成とも `SingleItem` + `ResizeThumbnail` に変更した。

`Test-Thumbnails.ps1` の回帰テストで旧コードは120×480の画像を48×33に変えて失敗。修正後は120×480と480×120について48/96/256pxの要求で元の比率と四辺の色帯が保持された。色・キャッシュ共有・ネットワーク等の除外テストも通過。実際のGUI確認はユーザーが担当する。

仕様: https://learn.microsoft.com/en-us/uwp/api/windows.storage.fileproperties.thumbnailmode

## 検証

`tests/Test-ShellIcons.ps1` でWindows APIを実際に呼び、種類別アイコン、フォルダー、Explorer.exe、生成したICO、透明度、カラー、8サイズ、DPI、異なるパスでのキャッシュ共有、取消・除外条件を検証。取得したフォルダー画像とEXE画像は目視でもカラーと透過を確認した。

この環境の1回の測定では、最初の種類別アイコン取得187ms、キャッシュ済みの同種アイコンへの1万回の要求12ms。後者は同一byte配列を返す取得処理の測定であり、GUIの描画時間・ファイル列挙時間・Files/Edenとの比較ではない。

`Test-Thumbnails.ps1` はカラー保持とサイズ別キャッシュも確認する。GUIの表示切替、スクロール時の取り違え、左右独立性、DPI切替、ショートカット表示は実機確認が必要。

## 制限

- Shellのアイコン変更・関連付け変更を監視してキャッシュを破棄する処理はまだない。変更後はアプリ再起動で再取得する。
- クラウド同期等の追加オーバーレイ全般には未対応。LNKにはShellのリンクオーバーレイを要求する。
- ネットワークや除外対象では種類別アイコンを使うため、Explorerと完全一致するとは限らない。
- 実画像サムネイルはローカル画像が対象。動画・PDFのプレビューは今回追加していない。
