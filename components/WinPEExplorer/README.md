# WinPEExplorer

The GeckoFE file manager: tabs, navigation, search, copy/move/rename/delete, and MD5,
SHA-1, SHA-256 and SHA-512 hashing with exportable manifests. .NET 10 WinForms, published
self-contained for win-x64 or win-arm64 ([Create-Deployment.ps1](Scripts/Create-Deployment.ps1)
`-Runtime`) and merged by the GeckoFE build into `X:\Tools\GeckoFE`, where it shares one
.NET runtime with the GeckoFE programs.

## Evidence protection

Protection follows the volume, not a launch switch
([ForensicAccessPolicy](src/WinPEExplorer.Core/ForensicAccessPolicy.cs)). A volume is
treated as evidence when Windows reports it read-only — which is how Disk Tool
mounts evidence — or when its state cannot be read.

| | Read-only (evidence) volume | Writable volume (X:\, destination) |
|---|---|---|
| Create, rename, delete, paste into, export a manifest | Blocked | Allowed |
| Copy from | Allowed | Allowed |
| Move from | Blocked (a move deletes its source) | Allowed |
| Open text files | In Notepad | In Notepad |
| Run programs and scripts (`.exe .bat .cmd .lnk .hta .ps1 .vbs .reg` and others) | Blocked | Only from X:\ |
| Open other files in their program | Blocked | Allowed |
| Drag files to another program | Blocked | Allowed |

The window shows **READ-ONLY VOLUME** while such a folder is open. This is an
application control; other programs are not restricted by it. In This PC, read-only
volumes are marked **read-only**, and a drive Windows reports as not ready is checked for
a BitLocker boot sector and shown as **BitLocker encrypted (locked, read-only)** if it has one.

## Layout

| Project | Contents |
|---|---|
| `src/WinPEExplorer.Core` | Access policy, volume queries, navigation history. |
| `src/WinPEExplorer.FileSystem` | Directory listing and the file-operation engine (copies through short `.partial` files, optional verification, case-only renames). |
| `src/WinPEExplorer.Hashing` | Hashing (unreadable folders are skipped and reported), manifest export and verification. |
| `src/WinPEExplorer.App` | The window: `ExplorerForm.cs` (layout), `.Navigation.cs`, `.Operations.cs`, `.Hashing.cs`. |
| `tests/WinPEExplorer.Tests` | Console tests of the policy and the file-operation engine. |

## Build and test

```powershell
cd components\WinPEExplorer
dotnet build tests\WinPEExplorer.Tests\WinPEExplorer.Tests.csproj -c Release
tests\WinPEExplorer.Tests\bin\Release\net10.0-windows\WinPEExplorer.Tests.exe
.\Scripts\Create-Deployment.ps1 -ArtifactDirectory artifacts\manual   # self-contained package in artifacts\manual\deployment
```

[global.json](../global.json) pins the SDK feature band (10.0.402 or a later patch), because
warnings are errors and newer analyzers can add warnings.

## Command line

`WinPEExplorer.exe [folder]` or `WinPEExplorer.exe --path <folder>`. Folders and drives
opened by other programs arrive this way (the image registers it for Folder, Directory
and Drive).
