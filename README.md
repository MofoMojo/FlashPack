# FlashPack

A Windows WPF (.NET 8) desktop application that copies a space-optimized, varied random assortment of files from a source folder to a destination drive or folder, taking full advantage of available destination space.

## Features

- **Space-Optimized Random Assortment**: Inspects destination free space (with configurable reserve buffer and optional max cap) and uses multi-trial stratified round-robin sampling + best-fit gap filling + local swap optimization to pack as close to 100% of usable space as possible while preserving diversity across folders and file types.
- **Must-Include Files**: Search, filter, and check any files that must be guaranteed in the copy plan (with automatic budget validation).
- **Filename Wildcard Filtering**: Limit scans to matching patterns such as `*.mp4` or `*.mp4; *.mkv`.
- **Interactive Content Deduplication**: Fast 3-stage deduplication (file size → partial first/last 4 KB hash → full SHA-256) across source files before creating a plan. Review every duplicate group, choose which copy to keep, and either delete unchecked duplicates (to the Windows Recycle Bin by default, or permanently) or exclude them from the copy only.
- **Flexible Copy Layouts**: Preserve subfolder structure or flatten all copied files into the destination root (with automatic collision renaming), plus configurable existing-file handling (`Skip`, `Auto-Rename`, `Overwrite`).
- **Smooth Progress & Taskbar Integration**: Background buffered copying with live transfer speed, ETA, per-file percentage, cancellation support, and native Windows taskbar icon progress.

## Build & Run

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows.

```powershell
# Build only
.\build.ps1

# Build and launch FlashPack
.\build.ps1 -run

# Run unit tests
dotnet test FlashPack.sln
```

## License

Licensed under the [MIT No Attribution (MIT-0)](./LICENSE) license.

