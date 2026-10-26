# 復元パッケージのライセンス一覧

2026-10-26、obj/project.assets.jsonとローカルnuspecを確認。復元一覧であり、配布内容や再配布許諾の確認完了を意味しない。ファイル型のライセンスは当該パッケージ内のパス。

| パッケージ / 版 | 宣言 |
|---|---|
| Microsoft.Web.WebView2/1.0.3719.77 | file: LICENSE.txt |
| Microsoft.Windows.AI.MachineLearning/2.1.74 | file: license.txt |
| Microsoft.Windows.SDK.BuildTools/10.0.28000.2705 | URL: https://aka.ms/WinSDKLicenseURL |
| Microsoft.Windows.SDK.BuildTools.MSIX/1.7.251221100 | file: sdk_license.txt |
| Microsoft.WindowsAppSDK/2.5.1 | file: license.txt |
| Microsoft.WindowsAppSDK.AI/2.5.5 | file: license.txt |
| Microsoft.WindowsAppSDK.Base/2.0.4 | file: license.txt |
| Microsoft.WindowsAppSDK.DWrite/2.1.0 | file: license.txt |
| Microsoft.WindowsAppSDK.Foundation/2.3.12 | file: license.txt |
| Microsoft.WindowsAppSDK.InteractiveExperiences/2.1.9 | file: license.txt |
| Microsoft.WindowsAppSDK.ML/2.1.94 | file: license.txt |
| Microsoft.WindowsAppSDK.Runtime/2.5.1 | file: license.txt |
| Microsoft.WindowsAppSDK.Search/2.5.5 | file: license.txt |
| Microsoft.WindowsAppSDK.Widgets/2.0.5 | file: license.txt |
| Microsoft.WindowsAppSDK.WinUI/2.3.9 | file: license.txt |
| System.Numerics.Tensors/9.0.0 | expression: MIT |

Windows SDK BuildToolsなどのビルドツールは、NuGetの存在だけを理由に配布物へコピーしない。AI/MLはcsprojで除外されているが、最終配布物の検査は別途必要。
