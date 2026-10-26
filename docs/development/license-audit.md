# 公開前のライセンス確認（2026-10-26）

## 判断
作者の了承により本体はMIT、著作権者表示は既存Git履歴と同じshiva9roとする。参考OSS・SDK・外部ツールの条件は別に維持する。これは調査範囲内の記録であり、権利上の問題が一切ないことの証明ではない。

## 参考リポジトリ
- Filesフォーク: 558fc87c9eca521ecbf00fca1e9b77c44808c01a
- EdenExplorer: 13389c383e739a613d0737f79ef865354a16e790
- Waydir: b718884fc8aa61c4e02247dd707f52ad3bd08a13

Files側には未コミットの計測変更もあったため、その作業ツリーも比較した。

## 比較方法と結果
DirTrailのServices / Views / Modelsのソースを対象に、空白除去後30文字以上の行を抽出し、5行連続で一致する箇所を参考ソースと照合した。比較先はFiles 1,322、Eden 49、Waydir 368ファイル（C# / XAML / Rust / Dart / C++ / header、rgで列挙される範囲）。ルートのMainWindow等や、意味的に同じ翻訳コードの網羅比較はしていない。

Filesとの一致:
- Services/DropOperationPolicy.cs ↔ src/Files.App/Utils/Shell/DropOperationPolicy.cs
- Services/FileDropData.cs ↔ src/Files.App/Utils/Storage/FileDropData.cs
- Services/FileDropPayload.cs ↔ src/Files.App/Utils/Storage/FileDropPayload.cs
- Services/NavigationMeasurement.cs ↔ src/Files.App/Helpers/NavigationMeasurement.cs

最初の3つはFilesフォークのf8cbd3128で追加され、bccdcc18aで2026 shiva9ro / MITが明記された。上流Files由来のMPLコードと断定する根拠は見つからなかった。計測ファイルは会話で両アプリへの追加が承認された比較コードで、Files側では未追跡。DirTrailの過去コミットはまとめて保存されているため、コミット日だけでは原始作成日・移植方向を確定しない。

Eden・Waydirではこの条件の一致は0。これだけで転載・翻案がないと断定しない。調査資料の独自実装との記録も確認した。PortableWpdNative.csにはWindows SDKのAPI定義が出所として記載されている。

Filesのライセンスは一律MITではない。MPLコードを今後コピー・改変した場合は、対象ファイルに表示とソース提供条件を維持する。[Mozilla公式FAQ](https://www.mozilla.org/en-US/MPL/2.0/FAQ/)参照。

## 依存物
obj/project.assets.jsonから復元済みの16パッケージを一覧化した。AI/ML除外指定があるため、復元済み一覧は最終配布物の内容とは一致しない。各nuspecのlicenseまたはlicenseUrlを記録した。WindowsAppSDK 2.5.1のlicense.txtとNOTICE.txtは改変せず保存した。

## 素材
作者が青いフォルダー画像をAI生成と確認。Assetsの全9ファイルは09acd35で追加・更新された。生成サービス名、元プロンプト、第三者入力素材の有無は未確認。AI生成という理由だけで第三者の権利が存在しないと断定しない。

## 公開・配布前の残件
- 今回の機械比較は限定的。新たに転載が判明した場合は出典と条件を追記する。
- バイナリ配布時には、実際のMSIX/ZIP内の.NET・WinUI・WebView2等のDLLと通知の対応を確認し、必要なライセンス・NOTICEを同梱する。今回はビルド・配布物変更は行っていない。
- 外部検索ツールは未同梱を維持。採用版ごとの依存物と再配布条件を確認してから同梱する。
- 個人情報・組織パス・署名設定の公開チェックは、ライセンス確認と別工程。

ソースのMIT整備と、バイナリ配布の適法性確認を同じ完了扱いにしない。


## 関数単位の追加照合（2026-10-26）

今回は文字列一致に加え、主要4領域のデータ構造・分岐・処理順序・寿命管理を読み比べた。以下は法的な翻案判定ではなく、実装上の観察。参照版は上記と同じ。

### 一括リネーム：参考関係が明確
- DirTrail: Services/MultiRenamePlan.cs / Create
- Waydir: lib/ui/dialogs/multi_rename_dialog.dart / _applyFindReplace, _expandTokens, _stem, _ext
- Files: src/Files.App/ViewModels/Dialogs/BulkRenameDialogViewModel.cs / DoCommitRenameAsync

Waydirの5トークン [FILENAME], [EXT], [N], [INDEX], [DATE] と展開順が一致し、Nは1始まり・INDEXは0始まり、日付はyyyy-MM-dd、先頭ドットを拡張子として扱わない規則も一致。単なるWindows APIの制約ではない。コード内にもWaydirに従う旨のコメントがあるため、Waydirを参考にした互換実装として出典・MIT本文を保存する。

一方、DirTrailはRegex.EscapeとMatchEvaluator、100msの正規表現タイムアウト、計画全体1.5秒制限、親子同時変更禁止・重複・入れ替え拒否を持つ。Waydirはテンプレートモードと置換モードを分け、大小文字無視の独自探索を行い、正規表現例外では元の名前を返す。Filesは指定した共通名＋元の拡張子をRenameAsyncへ渡し、GenerateUniqueNameを使用する。これらの全体構造は異なる。

Edenについて、この調査で同等の一括置換計画関数は特定していない。「存在しない」とは断定しない。

### MTP：WPD APIは共通、識別子・列挙設計は異なる
- DirTrail: Services/PortableWpdReader.cs / Read, Next, ReadEntry、PortableWpdListing.cs / Read、PortableLocation.cs / Child, Parts
- Eden: src/core/portable.rs / open_device, enumerate_portable_children, make_portable_path, cache_object_info
- Files: src/Files.App/Utils/Storage/Enumerators/UniversalStorageEnumerator.cs / GetItemsAsyncを使う列挙

Edenと共通するOpen→Content→Properties→EnumObjects→Next→GetValuesはWPDのAPI構成に沿う。Nextで1件ずつ取得し、CoTaskMemFreeで返却文字列を解放する点も共通。これだけでソース翻訳とは判定しない。

相違: EdenはPortableDevice、全プロパティ取得、オブジェクトIDを仮想パスへ保持、名前・親IDキャッシュ、pending/storage_onlyの2リストを使う。DirTrailはPortableDeviceFTM＋読み取りアクセス、5プロパティに限定、名前列をパスへ保持して接続ごとにIDを再解決、部分表示・重複検出・全件失敗の明示・キャンセルと処理枠保持を備える。Eden固有の2リストと永続的なIDパスの構成は移していない。

FilesはStorageFolderのバッチ列挙で、DirTrailの現在のWPD列挙とは経路が違う。WaydirのMTP対応関数は今回特定していない。

### プレビュー：表示方針は参考、実装骨格は異なる
- DirTrail: Views/FilePane.QuickLook.cs / ShowQuickLookAsync内のOpenRenderInputAsync, RenderAsync, LoadAsync, MoveFileAsync
- Files: ViewModels/UserControls/Previews配下のImagePreviewViewModel.LoadPreviewAndDetailsAsync、PDFPreviewViewModel.LoadPagesAsync、MediaPreviewViewModel.LoadPreviewAndDetailsAsync（確認した各ファイルはMIT）
- Waydir: lib/features/quick_look/image_preview.dart / _readRemoteImage, build、pdf_preview.dart
- Eden: src/gui/windows/containers/itemviewer_gallery.rsのpreview_rect / fit_rectを使うギャラリー描画（同等の文書プレビュー全体を特定したわけではない）

Filesと共通のStorageFile→ストリーム→BitmapImage/PdfDocument、MediaSource.CreateFromStorageFileはWindows APIの利用経路。FilesのPDFはページ上限までループしてPagesコレクションへ追加、DirTrailは現在ページ1枚を最大1600pxで描画し、閉じた画面への反映を防ぐ。クラス構成・状態管理・サイズ制限・ページ送りは一致しない。

Waydirの画像はFlutter InteractiveViewer / TransformationController、SFTPではBytesBuilderで読み込む。DirTrailはWinUI ContentDialog、MTPストリーム、Office外部抽出を使い、Waydirのジェスチャーやズーム処理を移していない。Edenのギャラリー描画もWinUIのストリームプレビューとは異なる。

### D&D：共通の標準契約と独自処理を分離
- DirTrail: Services/OleFileSender.cs / SendCore, Source.QueryContinueDrag、OleFileReceiver.cs、OleDragInputBridge.cs
- Eden: src/gui/windows/dragdrop.rs / FileDropSource.QueryContinueDrag, GiveFeedback, begin_file_drag, WindowDropTarget
- Waydir: lib/features/files/file_view.dart / _dragItemForPaths, _expandDragConfiguration、super_drag_and_drop依存
- Filesフォーク: 前節のDropOperationPolicy / FileDropData / FileDropPayload

EscでCancel、左ボタン解放でDrop、GiveFeedbackで既定カーソル、DoDragDropを呼ぶ順序はIDropSourceの標準的な契約。Edenとの一致点はここに集中する。DirTrailには入力補完、二重起動抑止、Performed DropEffectの保持、WinUI登録の引き継ぎがあり、Edenのグローバルなドロップ対象管理とは異なる。

WaydirはlocalDataとfileUriで複数項目を提供し、追加項目へ透明なドラッグ画像を割り当てる。DirTrailはCF_HDROPのIDataObjectを直接提供し、このFlutter側の構成は移していない。依存super_drag_and_dropの全ネイティブソースは今回の追加調査で再照合していない。過去の調査資料に記録された参照と、今回確認したWaydir本体を区別する。

## 追加照合後の扱い
Waydirのトークン展開は参考関係を明記し、MIT本文を保存。Eden・FilesのMIT本文も参考実装の出典として保存し、転載義務の有無を断定せず表示を保持する。これらの表示で未知のMPL流用が解決するわけではない。

今回読んだ範囲では、FilesのMPLファイル固有の実装を移植した証拠は特定していない。ただし全UI・設定・履歴・外部依存を意味的に照合したものではなく、非流用の保証とはしない。コードの機能変更は行わず、公開資料の出典を補強した。
