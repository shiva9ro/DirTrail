# Application localization

English | [日本語](localization.ja.md)

English fallback strings live in `Localization/Strings.resx` and Japanese strings in `Localization/Strings.ja.resx`. C# uses `UiText.Get` or `UiText.Format` and XAML uses `{loc:Text Key=...}`. In Settings → Startup → Language, choose system, Japanese, or English. Exit through the notification area and restart to apply. System mode uses Japanese when appropriate and English otherwise. Date and number culture stays independent.

Keep file names, internal keys, and persisted values intact. Translate application errors when displayed via `UiText.ErrorMessage`, preserving variable arguments. Unknown exceptions and messages from Windows or external tools retain their source language. Explorer extensions and the recovery launcher follow Windows language.

```powershell
pwsh -NoProfile -File ./tests/Test-LocalizationResources.ps1
```

This checks resource keys, placeholders, references, and XML syntax. After building, validate language switching and MSIX resources in both languages. Check toolbar, pane sorting, history, favorites, search and CSV, context menu and clipboard commands, and operation status.
