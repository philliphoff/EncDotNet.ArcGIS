---
name: pro-evaluation
description: |
  Procedure for checking a SoundCharts change inside a real ArcGIS Pro on
  this machine: start Pro with the Debug add-in, drive its ribbon, panes
  and dialogs through Windows UI Automation (tools/pro-driver.psm1), take
  screenshots, and read SoundCharts state (chart servers, WMTS Time, map
  time) through the add-in's Debug-only agent probe.
  USE FOR: "does it look and work right in Pro?" for any change that only
  Pro can show: ribbon controls, panes, dialogs, chart layers drawing,
  the features plugin datasource, map time, palettes, export.
  DO NOT USE FOR: logic you can test without Pro (write an xunit test in
  tests/EncDotNet.ArcGIS.SoundCharts.Tests); CI (Pro isn't on CI).
---

# Pro evaluation loop

Pro is a Windows WPF app, so it's driven the way a user drives it, through
Windows UI Automation, from outside its process. Pro's ribbon tabs,
buttons and dock panes use their **DAML ids as automation ids**, so the
ids in `src/EncDotNet.ArcGIS.SoundCharts/Config.daml` (such as
`SoundCharts_AboutButton`) find SoundCharts controls, and Pro's own
(`esri_mapping_homeTab`, `esri_core_contentsDockPane`) find Pro's.

The Debug add-in adds an **agent probe**: a localhost JSON endpoint,
compiled into Debug builds only and on only when Pro starts with
`SOUNDCHARTS_AGENT_PROBE_PORT`. It reports what the UI doesn't show and
runs the steps a UI makes slow or flaky (adding data without the file
dialog, setting map time exactly, waiting for chart servers and draws).
Its code is in `src/EncDotNet.ArcGIS.SoundCharts/AgentProbe/`.

## Pick the right tool first

- Logic in `EncDotNet.ArcGIS.SoundCharts.Core`: an xunit test.
- What Pro shows, or Pro API behaviour: this loop. When a finding comes
  from logic, back it with an xunit test too.

## 1. Start a session

Close any Pro first; the session needs a Pro started with the probe on.

```powershell
Import-Module ./tools/pro-driver.psm1
Start-ProSession
```

It builds Debug with Visual Studio's MSBuild, installs the add-in and
plugin (`tools/deploy-addin.ps1 -Configuration Debug`), starts Pro, waits
until the probe says Pro is ready, and chooses **Start without a
template** for an untitled project with nothing to save. `-NoBuild` skips
the build; `-NoProject` stays on the start page; `-RestoreConfigFile`
restores through another `NuGet.Config`, such as a package mirror's.
While `tools/s100-server.json` lists `packages`, run `tools/build-server.ps1`
first, and give a mirror's config the `artifacts/s100-packages` source for
`EncDotNet.S100*` too.

For an S-57 NIS, Esri's sample `TUTORIAL_NIS.gdb` comes from EncDotNet.S100's
`tools/nis-fixtures/fetch-tutorial-nis.sh` (into
`~/.cache/encdotnet-nis-fixtures`); its feature classes are in the
`Nautical` feature dataset.

The session is kept in `artifacts/pro-session/session.json`, so each
command can run in a new PowerShell process: import the module in each.
EncDotNet.S100's test datasets come from `SOUNDCHARTS_S100_TEST_DATASETS`,
or the checkout `tools/build-server.ps1` makes in
`artifacts/s100-src/tests/datasets`.

## 2. Drive it

| Command | Use |
|---|---|
| `Get-ProUiTree [-Root id\|name] [-Depth n] [-Filter text]` | What's on screen: each element's type, `#id`, `'name'`, class and patterns (`Invoke`, `Toggle`, `Value`, `ExpandCollapse`, `SelectionItem`). `-Filter` prints matches with their paths. Start here. |
| `Invoke-ProControl -Id id \| -Name name [-Within id\|name] [-Expand] [-Click] [-RightClick]` | Click: invoke a button, select a tab or item, toggle a check box, expand a menu. `-Expand` opens a split button's menu instead of running its main action. `-Click` and `-RightClick` click the mouse at the control's centre, for controls whose patterns don't act as a click does (below). |
| `Set-ProValue -Id id -Value text` | Type into an edit box, such as a file dialog's `nameEditBox`. |
| `Wait-ProElement -Id id [-TimeoutSeconds n]` | Wait for a dialog, pane or control to appear. |
| `Get-ProWindow` | Pro's windows and open dialogs (`BrowseDialogWindow` for **Add Data**). |
| `Save-ProScreenshot [-Id id\|-Name name] [-Scale 0.5]` | PNG of Pro, or cropped to one element; returns the path. Read it to see it. |
| `Invoke-SoundChartsProbe <action> @{...}` | Run a probe action (below). |
| `Get-SoundChartsState` | Project, active view (extent, scale, map time), each layer with its SoundCharts marker, chart server (state, endpoint, failure) and WMTS (`time`, `style`), and the time layers' status. |
| `Get-SoundChartsLog [-Tail n] [-Pattern 'ERROR\|WARN'] [-SinceStart]` | The SoundCharts log, with chart server output. |
| `Stop-ProSession` | Stop Pro without saving. |

Probe actions (`Get-SoundChartsProbeAction` lists them):

| Action | Arguments |
|---|---|
| `new-map` | `{name?}`: a map without a basemap, open in the active view. |
| `add-data` | `{paths: [...]}`: as **Add SoundCharts Data**, without its dialogs; returns warnings and failures. |
| `add-layer` | `{path}`: a geodatabase feature class, table or layer file as an ordinary Pro layer. A feature class in a feature dataset needs the dataset in its path (`x.gdb\Nautical\AidsToNavigationP`). |
| `edit-features` | `{layer, where, delete?, attributes?, move?}`: deletes, sets attributes on, or moves (`move: [dx, dy]`, map units) the features matching `where`, in one edit operation, as an editor would. |
| `select-features` | `{layer, where?, method?}`: selects the features matching `where` (all without one); `method` is `new` (default), `add`, `remove` or `clear`. |
| `run-tool` | `{tool, parameters: [...]}`: runs a geoprocessing tool (`management.CalculateField`) and returns whether it failed and its messages. |
| `save-project` | `{path}`: saves the project as `path`, leaving edits unsaved. Pro may make a folder of `path` and save inside it: read the returned path. |
| `open-project` | `{path}`: opens a saved `.aprx`, such as after `Start-ProSession -NoProject`. A view Pro restores in a background tab has no camera until its tab is shown. |
| `activate-view` | `{map}`: makes the open view of the named map the active one, for actions on the active view. |
| `preview-nis` | `{layer}`: **Preview NIS as Chart** on a feature layer of an S-57 NIS, without its dialogs. `Get-SoundChartsState` lists every map view (`mapViews`), `linkMode` and each preview's overlay count (`nisPreviews`). |
| `wait-servers` | `{timeoutSeconds?}`: until every SoundCharts layer's chart server runs (or failed). |
| `wait-draw` | `{timeoutSeconds?, quietMs?}`: redraw and wait until Pro finishes drawing and starts no new pass for `quietMs` (1000): late WMTS tiles start another pass. |
| `zoom` | `{xmin, ymin, xmax, ymax, wkid?}`, `{scale}` or `{layer}`. |
| `set-map-time` | `{time: "2025-12-17T13:00:00Z"}` or `{time: null}`. |
| `export-map` | `{path, resolution?}`: the map view alone, as a PNG. |
| `execute-command` | `{id}`: run a DAML command, such as one in a collapsed ribbon group. |
| `check-features` | `{path}`: open a dataset through the features plugin datasource and count and query each table. |

## 3. The loop

```powershell
Invoke-SoundChartsProbe new-map
Invoke-SoundChartsProbe add-data @{ paths = @("$datasets\S101\S-101\DATASET_FILES\101AA00DS0003.000") }
Invoke-SoundChartsProbe wait-servers
Invoke-SoundChartsProbe wait-draw
Save-ProScreenshot -Scale 0.5
```

Then act on the UI or the probe, wait (`wait-draw`, `Wait-ProElement`),
screenshot, and read state, until the change looks and behaves right.
Always wait before a screenshot, or you race Pro's draw.

To check a ribbon control, select its tab first:

```powershell
Invoke-ProControl -Id SoundCharts_Tab
Invoke-ProControl -Id SoundCharts_PaletteSplitButton -Expand   # opens the palette menu
Invoke-ProControl -Id SoundCharts_PaletteNight
Invoke-SoundChartsProbe wait-draw
(Get-SoundChartsState).layers | Select-Object name, @{ n = 'style'; e = { $_.wmts.style } }
```

A layer in **Contents**: its tree item is `mappingTOCItem_<type>_<name>`
(`mappingTOCItem_FeatureLayer_AidsToNavigationP`), deeper than
`Get-ProUiTree`'s default depth (use `-Root esri_core_contentsDockPane
-Depth 14`). UI Automation's select doesn't change Pro's layer selection,
so click the item's name text; the item's centre can be a legend row.

```powershell
Invoke-ProControl -Id ReadOnlyText -Within mappingTOCItem_FeatureLayer_AidsToNavigationP -Click
Invoke-ProControl -Id ReadOnlyText -Within mappingTOCItem_FeatureLayer_AidsToNavigationP -RightClick   # its context menu
```

A file dialog: set its name box to the path and press OK.

```powershell
Invoke-ProControl -Id esri_mapping_addDataSplitButton
Wait-ProElement -Id nameEditBox | Out-Null
Set-ProValue -Id nameEditBox -Value 'C:\path\to\cell.000'
Invoke-ProControl -Id BrowseDialog_OpenButton
```

## Known behaviour

- `Save-ProScreenshot` brings Pro to the front and copies the screen, so
  the map, dialogs and menus show. `-Background` draws Pro's windows
  without bringing it forward, but the map, drawn with DirectX, comes
  out black; use `export-map` for the map alone.
- Owned dialogs appear as children of the main window in the UI tree,
  not beside it; `Get-ProWindow` lists both.
- `Invoke-ProControl` returns as soon as the click is delivered: a button
  that opens a dialog doesn't wait for it. Follow with `Wait-ProElement`.
- Invoking a split button's menu item through UI Automation changes the
  setting but may leave the button's face showing the old choice; check
  a split button's face by hand.
- A chart can be blank at some scales because of its data's display
  range: the chart server logs its minimum zoom. Zoom in before calling
  a blank map a bug.
- `check-features` fails with "Please make sure it has been deployed"
  when Pro hasn't loaded the plugin datasource; see the plugin loading
  question in `docs/design/plugin-datasource.md`.
- A SoundCharts control without an automation id needs one: set
  `AutomationProperties.AutomationId` in its XAML, named
  `<View>.<Element>`.

## Hygiene

- Don't commit screenshots, sessions or datasets: `artifacts/` is ignored.
- Stop Pro with `Stop-ProSession` when done; its chart servers stop with it.
