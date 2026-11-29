# 検索の実装と診断

[English](search-diagnostics.md) | 日本語

## 検索処理

名前検索は.NETでフォルダーを列挙しながら行います。空フォルダーも対象です。同じ列挙でOffice・PDFを見つけ、上限付きキューを経由して処理します。Officeは検索ごとに子プロセスを1つ起動し、文書をまとめて渡して並列に抽出します。検索をキャンセルすると、その子プロセスを終了します。PDFは検索時に最大6プロセスを起動し、各プロセスで最大2件を同時処理します。子プロセスはヒット判定だけを親へ返し、同じ検索内で再利用します。

テキストは検索フォルダーをripgrepに渡し、探索・文字コード判定・バイナリ除外・検索まで任せます。rgの起動は検索ごとに1回です（名前のみ、またはOffice/PDF等のみを指定した場合は起動しません）。.NETとのディレクトリー列挙の重複はありますが、C#での先頭読み込み、ファイルのバッチ分割、失敗バッチの個別再検索は行いません。Office/PDFと未対応Office形式はrgから除外し、隠しファイルを含め、gitignoreは適用しません。ディレクトリーリンクは追跡しません。

## 工程別の検索ログ

検索ごとに `searchId` を発行します。通常ログには開始・終了と、所要時間や件数を記録します。工程を計測する場合は、設定の「診断」で詳細ログを有効にすると、対象パスを含む条件、`search-timing`、`search-benchmark` が出力されます。検索文字列や抽出本文は記録せず、詳細ログに検索文字列の長さを記録します。比較時には検索語を別途控えてください。

UNCで並列数を比較するときは、`search-benchmark` の1行を使用できます。対象パス、検索方式、列挙・本文の並列数、件数、失敗数、全体時間、列挙完了時刻と工程別時間を同じJSONに記録します。`elapsedMs` と `enumerationEndMs` は検索開始からの実時間です。各工程の `cumulativeMs` は複数作業の合計で、工程間で時間が重なるため、足し算して全体時間と比較しないでください。検索語は記録しないので、比較時には同じ語・同じ対象・同じ条件で実行したことを別途控えてください。

本文検索の完了時には `rg --stats` の `files searched` を `rgFilesSearched` として同じ記録に残します。`textCandidates` は.NETが拡張子から数えた候補数です。両者の差は画面の進捗率にはまだ使いません。`rgFilesSearched=-1` は統計を取得できなかった場合です。

| ログ項目 | 内容 |
|---|---|
| `resolve` | 外部ツールの場所の確認。 |
| `enumerationIncludingQueue` | フォルダーの列挙、メタデータ取得、名前照合、キュー投入の合計。 |
| `queueWrite` | キュー投入時間。満杯時の待ちを含みます。列挙側の時間だけを概算するには `enumerationIncludingQueue` から差し引きます。 |
| `enumerationGate` / `contentGate` / `globalContentGate` | 並列処理枠の取得待ち。 |
| `rg` / `office` / `pdf` | テキスト検索と、Office・PDFの抽出・照合にかかった時間。PDFにはワーカーへの要求と応答の待機も含まれます。 |
| `officeExtract` / `pdfExtract` / `pdfMatch` | Office・PDFの抽出時間と、PDFワーカー内の照合時間。ファイルごとの時間の合計には並列処理の重なりがあります。 |
| `pdfRoundTrip` / `pdfWorkerStart` | PDFワーカーとの往復時間とプロセス起動呼び出しの時間。最初の応答待ちは往復時間に含まれます。 |
| `publish` | 結果通知の呼び出し。画面の描画完了時間は含みません。 |
| `parentCpuMs` / `pdfCpuMs` | 検索中のDirTrail本体とPDFワーカーのCPU時間。 |
| `parentAndPdfSampledPeakWorkingSetBytes` | 本体とPDFワーカーのワーキングセットの合計を約100ms間隔で測った最大値。 |
| `scanned` / `contentCompleted/contentTotal` | `strategy=rg-directory` の終了ログではOffice・PDFのみの件数です。過去ログの `scanned` との直接比較はできません。 |
| `excludedContentFiles` / `textStatus` | 拡張子で本文検索から除外した件数と、rgの状態。 |
| `probe` | 旧ログに出る先頭8KBの事前判定。現行版では廃止しています。 |


検索サービスの回帰テストとSSD・UNCの計測は `tests/Test-FullTextSearch.ps1` で実行できます。`-BenchmarkRoot` にデータのルート（UNCパスも可）を指定すると、混在、Officeのみ、PDFのみを各3回測定します。`-BaselineRef` に旧CLI版のGit参照を指定すると、その参照から比較用の検索サービスをビルドします。旧ツールの場所は `-Office` と `-Pdf` で指定できます。

`-BenchmarkRoot` と `-CompareSearchAllocation` を指定すると、全文検索の初期配分4＋8と8＋4を交互の順序で測定します。列挙の上限は両方3枠で、ripgrepの終了後はいずれも最大12枠を共有します。結果のパス集合が一致することを検証します。ログの `initialPhase1Slots` は.NET側の初期枠数、`discoveredDocumentsRemainingAtRgEnd` はripgrep終了時点で発見済みの未処理・処理中のOffice/PDF件数です。

各工程の `cumulativeMs` は並列作業を合算した経過時間、`maxMs` は1回の最大値、`lastEndMs` は検索開始付近から最後の作業終了までの時間です。未実行は `count=0` / `lastEndMs=-1`。工程間には重複があるので全工程の合計を検索所要時間として扱わないでください。`enumerationEndMs=-1` は列挙未完了を表します。

UNCの切り分けは、まず同じ範囲で名前のみ、次に内容も検索します。上限到達・中止・失敗件数を確認し、検索並列度4・8・12を比較します。初期配分は固定し、同時に複数条件を変えません。キャッシュ条件が異なる初回と繰り返しは分けて扱います。
