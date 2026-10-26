# サイドバーの展開とお気に入り

## 原因と参考実装

従来の `Views/FolderTree.xaml.cs:FollowPath` は、ペインのアクティブ化ごとに PC / Network と現在地までの全祖先を展開していた。Downloads の tree_events ログでも ExpandSection / ExpandNode の反復を確認した。ホーム・お気に入りにも未読込の子を設定していたため、同じ場所の階層を重複して表示できた。

参考リポジトリは読み取りのみ。いずれも MIT ライセンスを確認し、ソースを転記せず既存の TreeView 構造で実装した。

- Files: `../Files/src/Files.App/ViewModels/UserControls/SidebarViewModel.cs` の `UpdateSidebarSelectedItemFromArgs` → `FindDeepestVisibleAncestor` → `FindDeepestVisibleAncestorRecursive`。展開済みの範囲から最も近い祖先を選ぶ。
- Waydir: `../Waydir/lib/features/navigation/sidebar.dart` の `_favoriteEntries` / `_bookmarkEntries`。ショートカット一覧とセクションの折りたたみを分けている。
- EdenExplorer: `../EdenExplorer/src/gui/windows/containers/sidebar.rs` の favorites 描画。階層ではなく一覧で表示し、登録解除・並べ替えを扱う。

## 今回の変更

- `FollowPath` は `Services/SidebarSelection.cs:Find` で表示中の最も近い祖先を選択するだけに変更。ディスク読込や展開を行わない。同一パスの項目が複数ある場合、現在の選択を優先する。
- ナビゲーションは `Tree_ItemInvoked` で行い、自動選択と分離する。すでに選択されている祖先もクリックで開ける。
- 明示的な「現在の場所をツリーに表示」でのみ祖先を読み込み、展開する。途中で移動・ペイン切替・折りたたみが発生したら古い要求を中止する。
- ホームとお気に入りは階層を持たないショートカット。左右の展開状態は別々に保持する（アプリ実行中のみ）。ネットワークは起動時に閉じる。
- お気に入りの右クリックから解除・上へ移動・下へ移動。ほかのフォルダーも右クリックから登録可能。ネットワーク共有には登録解除を追加。
- 設定保存に成功してから一覧を更新。既存の文字列配列 JSON 形式を維持し、一時ファイルから置換する。失敗時は警告を表示する。

## 確認

`tests/Test-SidebarSelection.ps1` は、閉じた枝を読まないこと、最も深い表示中の祖先、手動折りたたみ、同一パスの優先選択、パスの境界、UNC、左右別のルートを検証する。

実機での確認項目:

1. 深いフォルダーへ移動してもツリーが勝手に開かない。
2. 左右を切り替えても各ペインで手動設定した展開状態が維持される。
3. 「現在の場所をツリーに表示」でのみ祖先が開く。「すべて折りたたむ」で閉じる。
4. お気に入りの追加・解除・順序変更が両ペインに反映され、再起動後も残る。
5. 共有フォルダーの登録・解除、アクセス不能時の応答を確認する。

ビルド・自動テストは GUI 操作の成功を保証しない。今回の表示・操作は実機での確認が必要。
