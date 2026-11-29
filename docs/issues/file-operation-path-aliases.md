# File operation conflicts through path aliases

English | [日本語](file-operation-path-aliases.ja.md)

This investigation identified potential conflict-detection gaps. Impact through usual GUI operations was unverified.

The same SMB location can have both a drive-letter path and a UNC path. A copy through one alias and a delete or rename through the other may evade conflict checks. A descendant expressed through another alias can also pass a preflight parent/child check. Mixing a conventional path with an extended-length path can cause the same problem when the long-path prefix is added after validation.

See `Conflicts()`, `ExecuteCore()`, and `IsSameOrChild()` in `Services/ShellCopyService.cs`. Record the two spellings, operations, and observed result if reproduced. Evaluate prefix normalization and resolving the underlying target separately.
