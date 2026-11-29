# Directory-loading performance measurements

English | [日本語](speed-comparison.ja.md)

Use the same folder, architecture, view, sort, grouping, and refresh action across apps. Record whether the run is cold or warm and repeat runs in alternating order. Keep data enumeration, list population, and icon rendering as separate milestones.

The October 22, 2026 table covers DirTrail and the Files fork at the time of measurement. Later experiments used instrumented copies of EdenExplorer and Waydir as well. The [Japanese measurement record](speed-comparison.ja.md) preserves the original figures, commands, phase definitions, and source locations for the instrumentation.

Use `tests/New-SpeedComparison.ps1` for fixture creation. Creating a fixture warms the cache. Only describe a run as cold if the cache conditions support that claim. Use the same timing milestone when reporting ratios, and preserve the destination and raw logs when comparing local and UNC runs. Diagnostic logging can itself add overhead.
