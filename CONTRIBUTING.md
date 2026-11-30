# Contributing to EncDotNet.ArcGIS

Thanks for your interest in contributing! EncDotNet.ArcGIS is SoundCharts for
ArcGIS: an ArcGIS Pro add-in that brings S-100 portrayal from
[EncDotNet.S100](https://github.com/philliphoff/EncDotNet.S100) into ArcGIS
Pro. This guide covers how to build, test and submit changes. The
repository follows EncDotNet.S100's layout and conventions; where this guide
is silent, do what EncDotNet.S100 does.

## Prerequisites

- Windows. ArcGIS Pro and its add-ins are Windows-only.
- Visual Studio 2022 (17.14 or later) or Visual Studio 2026, or their Build
  Tools, with the .NET desktop workload.
  Esri's add-in packaging targets use `CodeTaskFactory`, which only the .NET
  Framework MSBuild in Visual Studio supports.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or
  later. `global.json` asks for 10.0.100 and rolls forward to the newest
  installed SDK, including a later major version such as .NET 11; the
  projects target .NET 10 either way, which is the runtime Pro 3.7 hosts.
- ArcGIS Pro 3.7 or later, to run the add-in. It isn't needed to build or
  test: the Pro API reference assemblies come from the
  `Esri.ArcGISPro.Extensions30` NuGet package.
- A git client.

## Building

### The chart server

The add-in draws charts with `s100 tiles serve` from EncDotNet.S100, run as
a separate process, and ships a pinned build of it (design brief D21).
The pin is a commit, in `tools/s100-server.json`, so it can run ahead of
the latest release when the add-in needs a `tiles serve` change before it
ships. Build it once, before the add-in:

```powershell
tools/build-server.ps1
```

The script fetches that commit into `artifacts/s100-src` and publishes the
CLI for `win-x64` and `win-arm64` into `artifacts/server/<rid>/`, a few
minutes the first time. The add-in project packages whatever is there as
`server/<rid>/` in the `.esriAddinX`; without it the add-in still builds
and loads, but its chart servers fail with "isn't installed". On Arm64
Windows the add-in runs the `win-arm64` server natively, although Pro
itself runs as x64.

`-RestoreConfigFile` restores through a NuGet mirror, and
`-RollForwardLatestMajor` lets the upstream build use a newer major .NET
SDK. To move the pin, change `commit` and `version` in
`tools/s100-server.json`; CI caches the build by both. For a release, use
the commit its tag points to and the release version, such as `0.30.2`;
for a commit ahead of a release, use the version upstream's nightly build
stamps on it, such as `0.30.2-main.20261123`.

When the add-in also needs EncDotNet.S100 library code that no release
has, the pin lists those packages under `packages`, and its `version` is a
`-pin` prerelease such as `0.31.0-pin.2050be0`. The script then also packs
them, and the projects they reference, into `artifacts/s100-packages`, and
`nuget.config` restores every `EncDotNet.S100.*` package from there. While
it does, run the script before the first restore or build;
`-PackagesOnly` packs without publishing the CLI. `EncDotNetS100Version` in
`Directory.Packages.props` must equal the pin's `version`. When a release
has the code, set both to the release and remove `packages`.

To try another `s100` build without rebuilding the add-in, set
`SOUNDCHARTS_S100_PATH` to its `s100.exe` before starting Pro. *About
SoundCharts* shows which server runs.

### The add-in

Build and package the add-in with Visual Studio's MSBuild, from a
**Developer PowerShell for VS** (or with the full path to `MSBuild.exe`):

```powershell
msbuild EncDotNet.ArcGIS.slnx /restore /p:Configuration=Release
```

This writes two packages:

- `src/EncDotNet.ArcGIS.SoundCharts/bin/Release/net10.0-windows/win-x64/EncDotNet.ArcGIS.SoundCharts.esriAddinX`,
  the add-in.
- `src/EncDotNet.ArcGIS.SoundCharts.Features/bin/Release/net10.0-windows/win-x64/EncDotNet.ArcGIS.SoundCharts.Features.esriPlugin`,
  the SoundCharts features plugin datasource behind **Add as Feature
  Layers**. A plugin datasource can't be part of an add-in package; see
  [the design note](docs/design/plugin-datasource.md).

`dotnet build` also works and is enough for compiling and testing, but it
skips packaging: under the .NET MSBuild, `src/ArcGISPro.DotNetBuild.targets`
replaces Esri's packaging targets, which would otherwise fail with MSB4801.

The add-in builds for `win-x64` only. Pro is an x64 process, including on
Arm64 Windows, where it runs under emulation. Building for one runtime also
keeps SkiaSharp's natives for other platforms out of the package; with all
of them the package's paths pass the Windows 260-character path limit.

> [!NOTE]
> If your clone sits in a deep folder and the build fails on long paths,
> clone it to a shorter path, or map a drive letter to it with
> `subst W: path\to\EncDotNet.ArcGIS` and build from `W:\`.

## Running the add-in in Pro

Esri's packaging targets install the add-in after each Visual Studio build
by running `RegisterAddIn.exe` from Pro's `bin` folder. That step can't run
when Pro isn't installed, under `dotnet build`, or when Windows'
`NoDefaultCurrentDirectoryInExePath` setting stops `cmd` finding the
program in its working folder. Install with the deploy script instead:

```powershell
tools/deploy-addin.ps1
```

It copies the `.esriAddinX` to
`<Documents>\ArcGIS\AddIns\ArcGISPro\{add-in id}\` and the `.esriPlugin`
to `<Documents>\ArcGIS\AddIns\ArcGISPro3.7\{plugin id}\`, where
`RegisterAddIn.exe` puts each, following a redirected Documents folder.
`-Path` and `-PluginPath` install other packages, such as those from CI, and
`-Remove` uninstalls both. Restart Pro after installing.

When Pro starts, the add-in writes a line with its versions, and one naming
the chart server it found, to the SoundCharts log,
`%LOCALAPPDATA%\SoundCharts\ArcGIS\logs\soundcharts-<yyyyMMdd>.log`, which
shows it loaded without opening the ribbon. The same log, with each chart
server's output, is in the **SoundCharts Log** pane (**SoundCharts** tab >
**Log**).

To try the add-in, open a map and choose **SoundCharts** > **Add
SoundCharts Data** (or **Add Folder**) with one of EncDotNet.S100's test
datasets, for example `tests/datasets/S57/US5MA1BO/US5MA1BO.000`. A
**SoundCharts · US5MA1BO** group appears with a **Chart** layer drawn by its
own chart server; **Object information** then picks in it. Selecting the
group or a layer shows the **SoundCharts Layer** tab, with **Zoom to Data**
and the chart's **Log**.

To work with a dataset's features rather than the chart, choose
**SoundCharts** > **Add as Feature Layers** with an S-101, S-124, S-421 or
S-57 dataset, such as EncDotNet.S100's
`tests/datasets/S101/S-101/DATASET_FILES/101AA00DS0003.000`. A
**SoundCharts features · 101AA00DS0003** group appears with a feature layer
per feature type, which you can select, open in an attribute table and use
in geoprocessing tools.

**SoundCharts** > **Route check** opens the **SoundCharts Route check**
pane. Select a line feature over the chart and choose **Check Selected
Line**, choose **Draw Route** and draw one, or choose **Open Route...** with
one of EncDotNet.S100's `tests/datasets/RTZ` or `tests/datasets/S421`
routes. The findings appear in the pane, grouped **MUST REVIEW**,
**CHECK**, **INFO**, and as a **Route check · {route}** group in the map,
over feature classes in the project's `SoundCharts.gdb`. The draft and UKC
margin come from the route, or from the **SoundCharts** Options page.

In the **Catalog** pane, right-click a folder, folder connection, cell,
HDF5 dataset or `CATALOG.XML` that holds S-57 or S-1xx data and choose
**Open with SoundCharts** > **Add to Map** for the same result. The command
appears only for items whose content is chart data; the SoundCharts log
records, at Debug level, what it found for each right-click.

The tab's **Display** group sets the project's palette (**Day**, **Dusk**,
**Night**, **Follow Pro theme**) and the **Text** toggle, and **Mariner
Settings...** opens the **SoundCharts** page of Options. A palette change
sets the layers' WMTS style; a text, scale or language change starts chart
servers with the new options, whose URLs end in a new render key, and the
log says "Mariner settings applied". Project settings are saved with the
`.aprx`; application settings in
`%LOCALAPPDATA%\SoundCharts\ArcGIS\settings.json`.

To try **Export SoundCharts Chart...**, insert a layout with a map frame
showing a SoundCharts chart, open it, and choose **SoundCharts** >
**Export SoundCharts Chart...**. It renders the chart for the export at
the layout's scale and resolution, and logs each render under the
`export` source in the SoundCharts log.

**SoundCharts** > **Library** opens the **SoundCharts Library** pane. Add a
folder, an exchange set or a `.s100collection.json` collection manifest from
its **Add** menu, by dropping it on the pane, or with **Open with SoundCharts** >
**Add to Library**; its datasets are indexed without being loaded. Select a
dataset for its details and **Add to Map** or **Show Footprint**; its ≡ menu
has **Add as Feature Layers**, **Validate** (runs `s100 validate` outside Pro)
and **Open Containing Folder**. The Library is kept in
`%LOCALAPPDATA%\SoundCharts\ArcGIS\library\`.

To try **Object information** on any map without adding data, build the
Debug configuration and start Pro with `SOUNDCHARTS_DEBUG_DATASETS` set to
dataset paths separated by `;`. The tool then looks in those datasets
whatever the map's layers. Release builds ignore the variable.

## Testing

```powershell
dotnet test EncDotNet.ArcGIS.slnx --configuration Release
```

Test conventions:

- Every bug fix and new piece of logic is accompanied by an xunit test in
  `tests/EncDotNet.ArcGIS.SoundCharts.Tests`.
- Tests run without Pro. The Pro assemblies in the build are reference
  assemblies only, so a test fails if it reaches a Pro type at runtime. Put
  logic that you want to test (settings, URL building, `.lyrx` authoring,
  the chart server) in `src/EncDotNet.ArcGIS.SoundCharts.Core`, which has no
  Pro reference, and keep the Pro-facing classes (modules, buttons, panes)
  thin.
- The chart server supervisor is tested with fake processes, and once
  against the real bundled `s100` (`BundledServerTests`), which is skipped
  when `tools/build-server.ps1` hasn't run.
- Tests that need optional external data, such as real S-100 datasets, skip
  dynamically with xunit v3's `Assert.SkipUnless(...)` /
  `Assert.SkipWhen(...)`, so CI doesn't fail without them.
- The Object information coverage tests (S-102, S-104, S-111), the
  content detection tests of Add SoundCharts Data and the route check tests
  (US5MA1BO, and the S-421 and RTZ route fixtures) use EncDotNet.S100's own
  test datasets. Set `SOUNDCHARTS_S100_TEST_DATASETS` to the
  `tests/datasets` folder of an EncDotNet.S100 clone to run them; CI checks
  that folder out at the pinned release.
- The feature tables of **Add as Feature Layers** are tested in
  `Features/` without Pro: the mapping with a fake dataset processor, and
  against EncDotNet.S100's S-57, S-101, S-124 and S-421 test datasets.
- The CIM the add-in authors is tested as `.lyrx` JSON snapshots in
  `tests/EncDotNet.ArcGIS.SoundCharts.Tests/ChartLayers/Snapshots`. After a
  deliberate change, run the tests with `SOUNDCHARTS_UPDATE_SNAPSHOTS=1`,
  review the snapshot diff, and load the new `.lyrx` in Pro (or with
  `arcpy.mp.LayerFile`) before committing it.
- The **SoundCharts Tools** Python toolbox has its own tests in
  `tests/toolbox`, run with Pro's Python (or any Python 3.9 or later):
  `"C:\Program Files\ArcGIS\Pro\bin\Python\envs\arcgispro-py3\python.exe" -I -m unittest discover -s tests/toolbox -v`.
  Keep the toolbox's logic in the arcpy-free `soundcharts_tools` package so
  it's tested on CI. Its layer file is checked against the snapshots above,
  so a change to the add-in's CIM needs the same change in
  `soundcharts_tools/layerfile.py`. See [docs/toolbox.md](docs/toolbox.md#test-the-toolbox).
- The layout export test, `tests/export/test_export_dpi.py`, exports
  layouts with arcpy at 96 and 300 dpi and compares the images
  ([design note](docs/design/chart-export.md#testing)). It needs ArcGIS
  Pro's Python, the bundled server and `SOUNDCHARTS_S100_TEST_DATASETS`, so
  CI doesn't run it; run it after changing the export:

  ```powershell
  & "$env:ProgramFiles\ArcGIS\Pro\bin\Python\envs\arcgispro-py3\python.exe" -I -m unittest discover -s tests/export -v
  ```

- **Never commit real ENC data files.** Use small synthetic fixtures, or skip
  tests that need live data.
- Check behaviour in Pro: install the add-in, restart Pro and use it, or
  drive it as below. Say in the pull request what you checked.

### Checking a change in ArcGIS Pro

`tools/pro-driver.psm1` starts Pro with the Debug add-in and drives it
from PowerShell, so you, or an agent, can check a feature in Pro and see
the result. Close Pro, then:

```powershell
Import-Module ./tools/pro-driver.psm1
Start-ProSession
```

`Start-ProSession` builds the Debug configuration with Visual Studio's
MSBuild, installs it with `tools/deploy-addin.ps1 -Configuration Debug`,
starts Pro and opens an untitled project. Then:

- `Get-ProUiTree`, `Invoke-ProControl`, `Set-ProValue` and
  `Wait-ProElement` use Pro's UI through Windows UI Automation. Ribbon
  controls and panes have their `Config.daml` ids as automation ids:
  `Invoke-ProControl -Id SoundCharts_AboutButton`.
- `Save-ProScreenshot` saves a PNG of Pro, or of one pane or dialog, under
  `artifacts/pro-session/screenshots`.
- `Invoke-SoundChartsProbe` and `Get-SoundChartsState` talk to the Debug
  add-in's agent probe, a localhost endpoint that adds data without the
  file dialog, sets map time, waits for chart servers and draws, exports
  the map, and reports each layer's chart server and WMTS time. It's
  compiled into Debug builds only, in
  `src/EncDotNet.ArcGIS.SoundCharts/AgentProbe/`.
- `Stop-ProSession` stops Pro.

For example, to see an S-101 cell drawn:

```powershell
Invoke-SoundChartsProbe new-map
Invoke-SoundChartsProbe add-data @{ paths = @('path\to\101AA00DS0003.000') }
Invoke-SoundChartsProbe wait-servers
Invoke-SoundChartsProbe wait-draw
Save-ProScreenshot
```

The `pro-evaluation` skill has the full procedure and every command and
probe action. When you add a SoundCharts control that the UI tree shows
without an id, give it one with `AutomationProperties.AutomationId`.

## Package management

All NuGet versions are managed centrally with **Central Package Management**
in `Directory.Packages.props`:

- Don't add `Version` attributes to individual `.csproj` files.
- Every `EncDotNet.S100.*` package uses the `EncDotNetS100Version` property,
  so they move together. To try another EncDotNet.S100 release locally, pass
  `-p:EncDotNetS100Version=<version>`.
- Before introducing a new dependency, check it in the
  [GitHub Advisory Database](https://github.com/advisories) and confirm the
  package has no known advisories. NuGet
  audit fails the build on a vulnerable direct or transitive package.
- The add-in runs inside Pro's process, alongside Pro's own copies of common
  assemblies. Prefer dependencies EncDotNet.S100 already brings, and check a
  new one doesn't conflict with an assembly Pro loads.

## Agent instructions and skills

Agent guidance is written for Claude Code: project instructions in
[`CLAUDE.md`](CLAUDE.md), and task skills in
`.claude/skills/<name>/SKILL.md`:

| Area | Skill |
|---|---|
| Add-in code, DAML, Pro SDK, threading, packaging | `arcgis-pro-addin` |
| Checking a change in a running Pro: UI, screenshots, chart state | `pro-evaluation` |
| Developer docs under `docs/` and READMEs | `docs-writing` |

For S-100 product semantics (feature catalogues, portrayal, a product's
encoding), use EncDotNet.S100's own product skills, in that repository's
`.github/skills/`. Product logic belongs in EncDotNet.S100, not in the
add-in.

## Coding style

The normative style rules are in the
[C# coding style guide](docs/coding-style.md); read it before submitting
code. In brief:

- `PascalCase` for types, methods and properties, `camelCase` for locals and
  parameters, `_camelCase` for private fields.
- File-scoped namespaces, 4-space indents, Allman braces.
- Nullable reference types are enabled everywhere; avoid `!` suppression.
- All public APIs carry XML doc comments.
- Code namespaces start `EncDotNet.SoundCharts`, not
  `EncDotNet.ArcGIS.SoundCharts`. Inside a namespace with an `ArcGIS`
  segment, the Pro SDK's `ArcGIS.*` namespaces stop resolving, and the WPF
  code generator doesn't qualify them with `global::`.

The formatting rules are encoded in [`.editorconfig`](.editorconfig) and
checked in CI (the **Format check** job). Before pushing, apply and verify
formatting:

```powershell
dotnet format whitespace EncDotNet.ArcGIS.slnx
dotnet format style EncDotNet.ArcGIS.slnx --diagnostics IDE0005
dotnet format EncDotNet.ArcGIS.slnx --diagnostics IDE0005 IDE1006 --severity warn --verify-no-changes
```

## Documentation

- Write pages and READMEs to the
  [documentation style guide](docs/docs-style.md): pick a page type, use its
  structure, and describe rather than promote. Agents load the
  `docs-writing` skill.
- Design notes for the add-in live in `docs/design/`.
- The pages under `docs/` are built with DocFX (`docfx.json`, the **Docs**
  workflow) into this repository's GitHub Pages site, and the user-facing
  ones into the soundcharts.app docs with EncDotNet.S100's. Build the site
  before you push a docs change; a warning fails the **Docs** check:

  ```bash
  dotnet tool install -g docfx --version 2.78.6
  docfx docfx.json --warningsAsErrors --serve
  ```

  See [Publishing](docs/docs-style.md#publishing) for where pages go and how
  they link.
- UI text is localizable: strings shown by windows and panes live in
  `src/EncDotNet.ArcGIS.SoundCharts/Resources/Strings.resx`, and ribbon
  captions and tooltips in `Config.daml`. Copy UI labels from there exactly.

## Branch and pull request workflow

1. Create a topic branch off `main`.
2. Make focused changes that fully address one concern.
3. Make sure the build, the tests and the format check pass locally.
4. Open a pull request against `main` and fill in the
   [pull request template](.github/pull_request_template.md).
5. CI must pass before review. It builds the add-in with Visual Studio's
   MSBuild, runs the tests, and uploads the `.esriAddinX` and `.esriPlugin`
   as the **addin** artifact. The **Docs** workflow builds the docs site.

## Releases

The git tag is the version. Nothing in the source tree changes for a
release: `src/Directory.Build.props` keeps `0.0.0-dev`, and `Config.daml`
and the plugin's `Config.xml` keep `0.0.0`.

1. Run the **Release** workflow from the Actions tab, and choose a
   **patch**, **minor** or **major** bump. It tags `main`'s head with the
   next version, such as `v0.2.0`.
2. CI runs on the tag. It stamps the version into `Config.daml` and
   `Config.xml` with
   [`tools/set-addin-version.ps1`](tools/set-addin-version.ps1), builds,
   tests and packages the add-in, then the **Create release** job publishes
   a GitHub release with release notes generated from the merged pull
   requests. The release has both packages and
   `SoundCharts-for-ArcGIS-<version>.zip` with them; it's the add-in's
   archive, as CI artifacts expire.
3. Edit the release notes on GitHub if they need it.

A tag with a suffix, such as `v0.2.0-rc.1`, pushed by hand, makes a
prerelease. Pro's add-in versions are numeric, so the packages carry
`0.2.0`.

The **Release** workflow pushes the tag with the `RELEASE_TOKEN` secret, a
personal access token with `contents: write` on this repository: a tag
pushed with the workflow's own token doesn't start CI.

### Sign releases

On a release tag, CI signs both packages after packaging, with
[`tools/sign-packages.ps1`](tools/sign-packages.ps1). It uses
[`tools/PackageSigner`](tools/PackageSigner/Program.cs), which makes the
same kind of package signature as Pro's `ArcGISSignAddIn.exe` without
needing Pro. The certificate is self-signed, so Pro shows the signature as
untrusted unless a user trusts the certificate
([docs/install.md](docs/install.md#trust-the-signing-certificate)). Signed
releases also have the public certificate, `SoundCharts.cer`.

Signing needs two repository secrets:

| Secret | Value |
|---|---|
| `SIGNING_PFX` | The certificate and private key, as a base64 `.pfx` |
| `SIGNING_PFX_PASSWORD` | The `.pfx` password |

Without `SIGNING_PFX`, a release builds unsigned and CI logs a warning. With
it, CI checks that the `.pfx` holds the certificate committed at
`tools/signing/SoundCharts.cer`, and fails the release if it doesn't or if
signing fails.

To create the certificate, on Windows:

1. Run
   [`tools/new-signing-certificate.ps1`](tools/new-signing-certificate.ps1)
   with a folder outside the repository, and choose a password:

   ```powershell
   tools/new-signing-certificate.ps1 -OutputDirectory D:\keys\soundcharts
   ```

   It writes `soundcharts-signing.pfx` and `soundcharts-signing.pfx.base64`
   to that folder, and the public certificate to
   `tools/signing/SoundCharts.cer`. The certificate is valid for 15 years.
2. Add the secrets:

   ```powershell
   Get-Content -Raw D:\keys\soundcharts\soundcharts-signing.pfx.base64 | gh secret set SIGNING_PFX
   gh secret set SIGNING_PFX_PASSWORD
   ```

3. Commit `tools/signing/SoundCharts.cer` in a pull request.
4. Delete the `.base64` file. Keep the `.pfx` and its password offline.

To sign packages you built locally with the same certificate:

```powershell
$env:SIGNING_PFX_PASSWORD = Read-Host -MaskInput
tools/sign-packages.ps1 -PfxPath D:\keys\soundcharts\soundcharts-signing.pfx
```

Package signatures have no trusted timestamp, so Pro checks the certificate
against the current date: when the certificate expires, every package
signed with it shows as invalid. Replace the certificate well before then.
A new certificate isn't trusted by users who trusted the old one, so say so
in that release's notes.

## Reporting bugs and requesting features

Use the issue templates under
[`.github/ISSUE_TEMPLATE/`](.github/ISSUE_TEMPLATE/). For questions and
general discussion, see [SUPPORT.md](SUPPORT.md). To report a security
vulnerability, follow [SECURITY.md](SECURITY.md); please don't open a public
issue for security problems.

## License

By contributing, you agree that your contributions will be licensed under the
[MIT License](LICENSE) that covers this project.
