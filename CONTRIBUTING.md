# Contributing

Thank you for helping. Problem reports, ideas and pull requests are all welcome. For a larger change, please open an issue first.

**Never add private files.** Use generated samples in tests, issues and pictures, and leave out file names and folders of real people.

## Get started

You need Windows or a Mac, and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet test OneToKeep.slnx
dotnet run --project tools/MakeSamples -- C:\OneToKeepSamples
dotnet run --project src/OneToKeep.App
```

The second line makes sample files with copies to try the app on.

| Folder | Contents |
| --- | --- |
| `src/OneToKeep.Core` | Scanner, suggestion rules, choices, move, check, restore and the video trimmer |
| `src/OneToKeep.App` | Window, local server and the page in `wwwroot` (plain HTML, CSS and JavaScript) |
| `tests/OneToKeep.Tests` | Automated tests |
| `tests/MacCheck` | A program that runs the same tests on a computer without the .NET SDK |
| `tools` | Sample file maker and release packaging |

Options of `OneToKeep.exe`:

| Option | Effect |
| --- | --- |
| `--data folder` | Keeps the app's own data somewhere else. Use it to test without touching your real list. |
| `--open file` | Opens a saved list. |
| `--serve port` | Opens no window, and prints an address to open in a browser. Only for development. |

The page is served on `localhost` with a new secret at each start, so other programs and websites can't use it.

## The Mac version

The same code makes both versions: files that end in `.Mac.cs` or `.Windows.cs` hold what differs, and `MAC` marks small differences in shared files. On a Mac everything below builds the Mac version. On Windows, add `-p:Mac=true` to build it, but it only runs on a Mac.

```bash
dotnet test tests/OneToKeep.Tests
dotnet run --project src/OneToKeep.App
dotnet run --project tools/PackageMac -- artifacts
```

macOS can't lock a file against other programs, so the Mac version compares the state of a file right before and after each step. `Native.Mac.cs` explains this, and `MacTests.cs` tests it.

## Rules for the code

These protect people's files, and a pull request must keep them:

1. Nothing is deleted or overwritten while files are moved, checked or trimmed.
2. The last copy of a file can't be marked for removal, moved or deleted.
3. Files are compared again right before each change. When in doubt, the app leaves the file alone and says why.
4. Every change to a file is written to the move log first, and can be put back.
5. The app does not contact the internet.

Changes to `OneToKeep.Core` need a test. Builds treat warnings as errors. Please use short, plain words in the app.

## Make a release

1. Change `Version` in `Directory.Build.props`, and add the version to `CHANGELOG.md`.
2. Push a tag such as `v0.1.0`. GitHub tests it on Windows and on Macs, builds the files for both, and makes a draft release.
3. Check the draft, then publish it.

To build the Windows files on your PC, run `powershell -ExecutionPolicy Bypass -File tools/package.ps1`. They appear in `artifacts`.
