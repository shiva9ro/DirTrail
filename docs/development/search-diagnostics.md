# Search implementation and diagnostics

English | [日本語](search-diagnostics.ja.md)

Name search uses .NET directory enumeration, including empty directories. The same enumeration discovers Office and PDF files and queues them for workers with bounded concurrency. Office uses a child process per search. PDF workers can be reused within a search. Text search uses one ripgrep process for the folder scope and delegates file traversal, encoding detection, binary exclusion, and matching to ripgrep. Name-only and document-only searches do not launch ripgrep.

Each search has a `searchId`. Normal logs contain start/end, elapsed time, and counters. Enable detailed logging under Diagnostics for `search-timing` and `search-benchmark` records. These can contain paths and query length. Record the query separately for comparisons.

| Field | Interpretation |
|---|---|
| `elapsedMs`, `enumerationEndMs` | Wall-clock time relative to search start. An enumeration end of -1 means enumeration did not finish. |
| `enumerationIncludingQueue`, `queueWrite` | Traversal and publishing to the work queue; the second includes waits for capacity. |
| `enumerationGate`, `contentGate`, `globalContentGate` | Waits for concurrency slots. |
| `rg`, `office`, `pdf`, `officeExtract`, `pdfExtract`, `pdfMatch` | Search, extraction, and matching phases. |
| `pdfRoundTrip`, `pdfWorkerStart` | Worker request/response and process-start timing. |
| `publish` | Result notification, excluding rendering completion. |
| `rgFilesSearched`, `textCandidates` | ripgrep's measured search count and .NET's extension-based candidate count. A value of -1 for the first means no statistic was available. |
| `cumulativeMs`, `maxMs`, `lastEndMs` | Total work including parallel overlap, maximum per operation, and latest completion relative to start. |

Use `tests/Test-FullTextSearch.ps1 -BenchmarkRoot '<path>'` for local or UNC runs. Add `-CompareSearchAllocation` to compare initial 4+8 and 8+4 slot splits while checking match-set equality. Use `-BaselineRef` for the old CLI implementation, with `-Office` and `-Pdf` for legacy tool locations. For UNC troubleshooting, first compare name-only and content search, then concurrency levels 4, 8, and 12. Hold query, folder, and cache conditions constant while varying one setting.
