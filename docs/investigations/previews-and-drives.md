# ドライブ・アイコン・サムネイル

後続のWindows標準アイコン取得と表示モード切替は [shell-icons.md](shell-icons.md) を参照。以下は種類別グリフを初めて導入した時点の記録を含む。

## ドライブの原因と修正

実測した `DriveInfo.GetDrives()` の結果は C: Fixed / IsReady=True、D:・E: Removable / IsReady=False。過去の設定の復元ではなく、`FolderTree.BuildTree` が未準備のドライブも無条件に表示していた。

`Services/AvailableDrives.cs:ReadAsync` で準備済みのドライブだけを非同期に取得し、`FolderTree.RefreshDrivesAsync` で左右のPCセクションを差分更新する。起動時・ウィンドウ再アクティブ化・表示中30秒ごとに再確認する。残っているドライブの展開状態は維持する。明示的な現在地表示も、存在しないルートを追加しない。

これは「利用可能なドライブ」の表示であり、空のカードリーダー・空の光学ドライブも非表示になる。ネットワーク登録やユーザーのお気に入りは別扱いで、設定自体は削除しない。

## 参照した実装（読み取りのみ）

EdenExplorer、Waydir ともに MIT ライセンスを確認。ソース・アセットは転記していない。

- `../Waydir/lib/features/files/file_icons.dart:buildFileIcon`: 名前・拡張子の対応表から組み込みアイコンを選択。今回の即時アイコンの方針に採用。
- `../Waydir/lib/features/files/file_grid.dart:_GridPreview`, `_ImageThumbnail`, `_isThumbnailable`: 画像形式の限定、リモート除外、縮小デコード、失敗時のアイコンへの代替。
- `../EdenExplorer/src/gui/icons.rs:IconCache::get`, `icon_key`: 非同期取得と拡張子単位のキャッシュ。今回、Shellアイコン抽出自体は行わず、ファイルI/Oのない種類別グリフを選択した。
- `../EdenExplorer/src/core/utils/thumbnails.rs:ThumbnailService::request`, `extract_thumbnail`: 処理中の重複抑止、制限されたワーカー、LRU、更新情報を含むキー、Windowsのキャッシュ優先。
- `../EdenExplorer/src/gui/windows/containers/itemviewer_gallery.rs`: 表示範囲を優先してリクエスト。今回も仮想化された表示コンテナーに限定し、フォルダー全体の画像を先読みしない。

## 今回の仕様

- `FileItem.IconGlyph`: 画像・動画・音声・圧縮・PDF・表計算・文書・コード・実行形式等の種類別アイコン。名前と拡張子だけで判定し、ファイルの中身やShell拡張を読まない。
- ペインごとの「サムネイル」切替。既定OFF。ON時は既存の一覧内に56pxのプレビューを表示する（タイル表示への変更ではない）。
- `FilePreview`: 120ms待ってから取得開始。スクロール中に通過する項目、再利用・画面外になったコンテナーの待機を取り消す。失敗時は種類別アイコンを維持する。
- `ThumbnailService`: ローカル画像（JPEG/PNG/GIF/BMP/WebP/TIFF/HEIC）、100MB以下に限定。UNC・割当ネットワークドライブ・Offline/再解析ポイント/RecallOnDataAccessを除外。Windowsキャッシュを先に試し、必要な場合だけ96pxの縮小サムネイルを要求する。
- `PreviewCache`: 左右共有、実行2件・処理中/待機64件、128エントリー・16MB上限のLRU。パス・サイズ・更新日時をキーにする。失敗は30秒記憶。同一キーは取得を共有する。
- 全員が待機をやめた未開始の仕事はスキップ。開始済みのWindows処理は強制終了せず、本当に完了するまで枠を保持し、遅いプロバイダーにより実行数が膨張するのを防ぐ。

16MBはサムネイルの圧縮データキャッシュの上限であり、プロセス全体のメモリ上限ではない。表示中コンテナーのデコード済み画像は別に保持する。WinUIの仮想化バッファにある近傍行も取得する場合がある。

## 検証

- `tests/Test-Previews.ps1`: 同一要求の共有、片方の取消、未開始要求のスキップ、容量による追い出し、失敗キャッシュ、同時実行2件、利用可能ドライブ、種類別アイコン。
- `tests/Test-Thumbnails.ps1`: Downloadsに専用BMPを生成し、実際のWindows APIによる取得とキャッシュ再利用、ネットワーク・クラウド等の除外を確認。システム設定の変更なし。
- ARM64ビルド成功（警告0・エラー0）。この環境では取得結果はC:のみ。

実機で残る確認: USB挿抜後の一覧、左右それぞれの切替、大量画像を高速スクロールした際の画像の取り違えや応答性、画像変更後のF5。GUIの表示と実際の速度は未検証。EXE固有アイコン、Shellのオーバーレイ、動画・PDFプレビュー、一覧からタイル表示への切替は未実装。

## カラー表示の修正

種類別アイコンが既定の文字色を継承して白黒になっていたため、`FileItem.IconRgb` と `Views/IconPalette.cs` で色を指定した。フォルダー・お気に入りは黄、文書は青、表計算は緑、PDFは赤、画像・圧縮は紫系、ネットワークは青緑。サイドバーとナビゲーションにも配色する。ブラシはUIスレッドで共有し、ファイルI/Oや追加の画像抽出は行わない。

サムネイルの白黒化は確認されていない。`Test-Thumbnails.ps1` にカラー画像のデコード後のRGB差を検査する確認を追加し、色の保持を確認した。`FilePreview` は画像に着色・グレースケール効果を適用していない。実画面の配色は別途確認が必要。

File Pilotの公式公開画面（https://filepilot.tech/）も配色の参考として確認。コードや画像素材は流用していない。
