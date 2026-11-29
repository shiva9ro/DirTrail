# Directory enumeration benchmark

English | [日本語](README.ja.md)

This standalone .NET 11 tool compares enumeration without rendering, icons or content search. Requirements are Windows, PowerShell 7, the .NET 11 SDK/runtime, and ripgrep.

```powershell
pwsh -NoProfile -File ./tests/Compare-Enumeration.ps1 -Root 'C:\TestData' -Ripgrep 'C:\Tools\bin\rg.exe'
```

Use the same command for UNC. Options include `-Threads 4` (1–32), `-Repeats 8`, `-Query` and `-TimeoutSeconds 120`. Keep the dataset unchanged during runs. Each trial starts a new process. Results exclude the first uncontrolled trial from the repeated-run median. Cache is never flushed.

Modes are `net-serial`, `net-parallel`, `rg-serial` and `rg-parallel`. Naming and ancestor sets are checked for equality. Failed access, mismatched architectures or datasets invalidate the comparison. Output includes environment metadata, raw CSV/JSON, summary CSV and failure logs. Keep the output outside the search scope. `FirstFileMs` measures first result, `EnumerationMs` full enumeration, `TotalMs` also includes deriving ancestors and matching names, and `ProcessMs` includes full process overhead.

Use `./tests/New-EnumerationFixtures.ps1` for 10,000 files in flat and nested layouts. The October 29, 2026 ARM64 validation checked agreement on a small fixture; it did not establish performance on UNC or large datasets.
