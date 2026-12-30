# nanomigrate

Converts .NET nanoFramework solutions and projects from the old `.nfproj` format to SDK-style `.csproj` projects that use `nanoFramework.NET.Sdk`.

## Install

It needs the .NET 10 SDK.

```console
dotnet tool install -g nanomigrate
```

## Before you start

Commit your work. The tool has no undo: version control does that.

## Use

```console
nanomigrate [<path>] [options]
```

`<path>` is a `.sln`, a `.nfproj` or a folder. It defaults to the current folder.

```console
nanomigrate --dry-run          # show what would happen, change nothing
nanomigrate                    # migrate the solution in this folder
nanomigrate src/MyApp.sln      # migrate one solution
nanomigrate --all              # migrate every solution under this folder
nanomigrate --preview          # take preview packages
```

| Option | What it does |
|:--|:--|
| `--preview` | Takes the newest package version, even if it's a preview. Without it: the newest stable version in the new format, else the newest preview |
| `--dry-run` | Works everything out and prints the report. Writes nothing |
| `--all` | Migrates every solution found under the folder |
| `--no-build` | Restores, but skips the build at the end |
| `--source <url or folder>` | Package source, instead of the ones of `NuGet.Config`. Can be repeated |
| `--report <file>` | Where the report goes. Defaults to `MIGRATION-REPORT.md` beside the solution |
| `--verbosity <quiet, normal or detailed>` | Console output |

## What it does

- Converts each `.nfproj` to a `.csproj`, and the `.sln` to `.slnx`.
- Moves `packages.config` to `PackageReference` items, with package versions in the new assembly format.
- Moves the values of `AssemblyInfo.cs` to the project.
- Moves a `.nuspec` into the project when it packs that project only.
- Converts test projects to `nanoFramework.Test.Sdk` and updates the `.runsettings` (or `nano.runsettings`).
- Replaces old APIs where the new one does the same, such as `SpanByte` with `Span<byte>`.
- Builds the result.
- Writes a report of everything it couldn't do, or that you should check.

Only safe changes are made. If something blocks the migration, nothing is written.

It doesn't run tests, and it doesn't check that your firmware is compatible with the new packages.

## Exit codes

| Code | Meaning |
|--:|:--|
| 0 | Done, or nothing to do |
| 1 | Done, and there are things to check |
| 2 | Blocked. No file was changed |
| 3 | Migrated, but the build fails |
| 4 | Wrong arguments, or an error |

## Report codes

A report has the details of each entry. Blockers stop the migration.

| Code | Meaning |
|:--|:--|
| NM0101 | No version of a package in the new format |
| NM0102 | A package version went down |
| NM0105 | `StyleCop.MSBuild` removed |
| NM0106 | **Blocker:** package not found |
| NM0108 | Package restore problem |
| NM0201 | Unknown property, copied |
| NM0202 | Unknown nanoFramework property, left out |
| NM0203 | Property removed |
| NM0204 | Property left out, because of its condition |
| NM0205 | Files that weren't compiled are still left out |
| NM0206 | Projects share a folder |
| NM0207 | Resource designer file isn't generated |
| NM0208 | Reference kept |
| NM0209 | Reference removed |
| NM0210 | Excluded types |
| NM0211 | Load hints removed |
| NM0212 | Import copied |
| NM0213 | Build logic copied |
| NM0214 | Unknown item, copied |
| NM0215 | `AssemblyNativeVersion` removed |
| NM0216 | Part of `AssemblyInfo.cs` kept |
| NM0217 | `AssemblyInfo.cs` left as it was |
| NM0218 | Copyright text changed |
| NM0219 | Documentation file path changed |
| NM0220 | **Blocker:** CoreLibrary |
| NM0221 | **Blocker:** a file can't be read |
| NM0222 | **Blocker:** a referenced file doesn't exist |
| NM0223 | **Blocker:** the new file already exists |
| NM0224 | **Blocker:** a referenced project isn't migrated |
| NM0225 | **Blocker:** central package management |
| NM0226 | **Blocker:** a solution that shares projects with this one is blocked |
| NM0227 | Missing file left out |
| NM0301 | Another solution uses a migrated project |
| NM0302 | Solution filter |
| NM0303 | **Blocker:** both `.sln` and `.slnx` exist |
| NM0402 | Nuspec for several projects, left as it was |
| NM0403 | Nuspec left as it was |
| NM0404 | Several nuspecs for one project, left as they were |
| NM0405 | New package dependency |
| NM0406 | Package layout changed |
| NM0407 | The `nfnc` tag of a package would be wrong |
| NM0408 | Dependency only in the nuspec |
| NM0409 | Nuspec element not moved |
| NM0410 | Package version not set |
| NM0501 | Test calls left as they were |
| NM0502 | Run settings file kept by name |
| NM0503 | Local path in the run settings |
| NM0504 | No `.runsettings` file |
| NM0510 | Compare the test results |
| NM0601 | .NET SDK older than 10 |
| NM0602 | MSBuild file that the new projects read |
| NM0604 | Files that mention removed files |
| NM0605 | Lock file left as it was |
| NM0606 | Not under version control |
| NM0607 | Uncommitted changes |
| NM0608 | Deleted file that git doesn't track |
| NM0609 | Shared `AssemblyInfo` file kept |
| NM0701 | Source code changed |
| NM0702 | Index checks with spans |
| NM0703 | Old API left as it was |
| NM0900, NM0901 | Build error |

## Build and test

```console
dotnet test nanomigrate.slnx
dotnet pack nanomigrate -c Release
```

## Credit

[nf-tools PR 111](https://github.com/nanoframework/nf-tools/pull/111), by danielmeza, came first. These ideas come from it: a core library with no console output, dry run, the solution library, a build at the end, a Markdown report, and `packages.config` as the source of truth. No code is taken from it.
