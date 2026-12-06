# NIS preview

How **Preview NIS as Chart** draws an S-57 Nautical Information System
(NIS), the geodatabase Esri's ArcGIS Maritime keeps a hydrographic office's
production chart data in, as a SoundCharts chart that follows edits. It is
the add-in half of EncDotNet.S100's NIS work
([philliphoff/EncDotNet.S100#1758](https://github.com/philliphoff/EncDotNet.S100/issues/1758),
follow-up 4).

## The problem

EncDotNet.S100 reads an NIS file geodatabase with its own managed reader
and translates it to S-57 cells (`NisToS57Translator`), and `s100 tiles
serve` opens a `.gdb` directly
([#1778](https://github.com/philliphoff/EncDotNet.S100/pull/1778)). That
covers a file geodatabase's saved state only. In Pro, an NIS is also
mobile or enterprise, versioned, and edited: the chart a cartographer
wants to see is the one their unsaved edits make.

Pro's geodatabase API (`ArcGIS.Core.Data`) reads all of those as Pro sees
them, but only inside Pro's process. The chart server runs outside it.

## What the preview does

1. The user selects a feature layer of the NIS in **Contents** and
   chooses **Preview NIS as Chart**, on the **SoundCharts** tab or the
   layer's context menu. The command is enabled when one feature layer is
   selected (`esri_mapping_singleFeatureLayerSelectedCondition`).
2. On the MCT, `ProNisReader` opens the layer's geodatabase and reads every
   NIS feature class (the tables with `FCSubtype` and `LNAM` fields, and
   `PLTS_COLLECTIONS`) and `PLTS_FREL` into EncDotNet.S100's NIS model, in
   memory. Geometry is projected to WGS 84 when it isn't, and curves are
   densified.
3. Off the MCT, `NisPreviewCells.Write` translates each source cell
   (`DSNM`) with `NisToS57Translator` and writes it as an S-57 base cell to
   `%LOCALAPPDATA%\SoundCharts\ArcGIS\nis-previews\{key hash}\`. The key
   is the geodatabase's connection string and, for a versioned one, its
   current version.
4. The cells are added like any other data, through
   `AddSoundChartsData.AddAsync`, so the chart server, palettes, mariner
   settings and Object information all work unchanged. They go into a map
   of the preview's own, named after the NIS (`NisPreviewNames`, for
   example "TUTORIAL_NIS (SoundCharts preview)"), with the editing map's
   spatial reference. The map opens in a new view at the editing view's
   camera, and the add-in links Pro's views by center and scale
   (`MapView.LinkMode`) unless they're already linked. Starting the preview
   again activates the open view, or opens the map again if its view was
   closed. The new view isn't zoomed to the chart: with the views linked,
   that would move the editing view too. Pro zooms an empty map's view to
   the first layer added to it, so after adding a new chart the add-in
   puts the editing view's camera back.
5. The features selected in the editing map, in layers of the same NIS
   (same geodatabase and version), are drawn over the chart as graphic
   overlays in the preview's view (`NisSelectionOverlay`), in Pro's
   selection cyan: areas outlined, lines drawn, points as translucent
   circles. `MapSelectionChangedEvent` redraws them 0.2 seconds after the
   last change, and so does each edit, so a moved or deleted feature shows
   in the overlay at once, before the chart's rebuild catches up. At most
   2,000 features are drawn (`NisSelectionLimit`); the log says how many
   were left out.
6. `EditCompletedEvent` reports each edit operation, undo, redo, discard,
   reconcile and post. For the previews whose geodatabase an edit touched,
   the add-in waits a second for more edits, reads and translates the NIS
   again, and rewrites only the cells whose bytes changed. If any changed,
   it restarts the preview's chart server. The new render key
   (`DataRevision` covers the cell files) gives the layer a new URL, so
   Pro's tile cache doesn't show the old chart.

Row mapping lives in `NisRows` in `EncDotNet.ArcGIS.SoundCharts.Core`,
without the Pro API. It follows EncDotNet.S100's `FileGdbNisSource`: a row's
object class is its subtype name's S-57 acronym (`BOYSPP_BuoySpecialPurpose`
gives `BOYSPP`), and values are normalized to the types that source gives.
A test translates Esri's sample NIS through `NisRows` and through
`FileGdbNisSource` and checks that the cells are byte-for-byte the same.

## Decisions

- **Cells as files, not a `.gdb` path.** The server could open a file
  geodatabase itself, but not unsaved edits, mobile or enterprise data.
  Writing cells keeps the server on its ordinary S-57 path.
- **Translate in Pro's process.** The translation is light, managed work,
  like Object information. Reading has to be in Pro; translating there too
  avoids a second format between the two.
- **Read everything on each rebuild.** An edit can move features between
  cells or change relationships, and `EditCompletedEventArgs` doesn't
  always say which rows changed. A rebuild of Esri's sample (12,000
  features) took 12 to 15 seconds after the edit on the development VM.
  Rewriting only changed cells keeps the server's tile cache for the rest.
- **A view of its own.** The NIS layers and the chart are different
  portrayals of the same features. In separate, linked views, the
  cartographer edits in Pro's view and sees the chart beside it, and
  neither covers the other. The add-in doesn't choose where the new pane
  docks, so it opens as a tab; the user drags it beside the editing view
  once.
- **Link views only when they aren't linked.** `MapView.LinkMode` applies
  to every view in Pro. The add-in turns it on when it's off and leaves a
  setting the user chose; **Link Views** on the **View** tab turns it off.
- **Overlays, not a selection.** The chart is tiles from the chart server,
  so Pro can't select or highlight its features. Overlays of the editing
  map's selected shapes need nothing from the server and follow edits at
  once. They're the shapes as Pro stores them, not as the chart portrays
  them.
- **Restart, don't refresh.** The add-in runs servers with `--refresh 0`
  and restarts them when their data changes, as for any chart.

## Packaging

`EncDotNet.S100.Datasets.Nis` isn't in an EncDotNet.S100 release yet, so
the chart server pin lists it under `packages` and `tools/build-server.ps1`
packs it from the pinned commit. See
[Building](https://github.com/philliphoff/EncDotNet.ArcGIS/blob/main/CONTRIBUTING.md#the-chart-server).

## Checked in Pro

Pro 3.8.1 on an Arm64 VM, with Esri's sample NIS (`TUTORIAL_NIS.gdb`,
downloaded by EncDotNet.S100's `tools/nis-fixtures/fetch-tutorial-nis.sh`):

- Starting the preview from `AidsToNavigationP` wrote `US5CA98M` and
  `US5NY1DM` and drew Lake Tahoe as a SoundCharts chart.
- Deleting two aids to navigation rebuilt one cell, restarted the server,
  and the chart no longer showed them. Two attribute edits each rebuilt
  one cell.
- Starting the preview again from the layer's context menu added no second
  chart.
- The preview's view opened at the editing view's center and scale, and
  Pro's link mode became **Center and Scale**. Zooming with the mouse
  wheel and panning by dragging, in either view, moved the other to the
  same center and scale.
- Selecting the 158 aids to navigation drew them in the preview in under a
  second. Moving them drew the overlay at the new places at once, over the
  chart's old symbols, until the rebuild about 25 seconds later. Deleting
  two selected aids removed their overlays half a second after the edit.
- Selecting 2,736 features drew 2,000 and logged the 736 left out. Drawing
  them took about 3.5 seconds, during which the MCT was busy; panning with
  them drawn stayed smooth.
- Pro's **Refresh** on a map view (and `MapView.Redraw(true)`) raises
  `EditCompletedEvent` as `Unknown`, with no members and `Invalidated`
  set. The add-in first read that as an edit to every NIS and rebuilt each
  preview, holding the MCT about 4 seconds for the sample to find no
  change. `NisEditScope` now ignores an `Unknown` event with no members.
  Calculate Field, run as a geoprocessing tool, raises an `Operation` with
  its layers as members, so it still rebuilds.
- The chart draws nothing at 1:37,566 and smaller: the server's minimum
  zoom is 13, and its zoom 13 tiles over Lake Tahoe are empty.
- A project saved with a preview, opened again after Pro restarted, showed
  both views at the scale they were saved at, and the preview's chart drew
  from its saved cells. Starting the preview again found the map by name:
  it created no map, added no second chart, activated the view and
  followed selection and edits again. With the preview's view closed,
  starting the preview opened the map in a new view with the overlay.
- A project saved seconds after the preview started had no **Coverage**
  layer, which is created a few seconds after the chart. Opening it again
  doesn't create one, as for a Coverage layer the user removed. Add
  SoundCharts Data used to sync Coverage only when it added datasets, so
  starting the preview again, which adds none, left the layer missing. It
  now syncs, and creates the layer, when every dataset is already in the
  chart (`CoverageSyncPlan.SyncsOnAdd`). Starting the preview again in that
  project created the layer and wrote both footprints.
- That project also opened with both views at 1:20,690,698, centred on
  both cells together, because it was saved that way. When a new preview
  added its chart, Pro zoomed the preview's empty map to the chart, and
  the link moved the editing view there too, about 10 seconds after the
  preview opened at the editing view's camera. With the camera put back
  after the add, both views stayed at 1:18,783 over Lake Tahoe, and a
  project saved straight away stored that camera.

## Open questions

- **After Pro restarts**, a saved preview draws its cells as last written
  and doesn't follow edits until the preview is started again.
- **A new source cell** added while previewing is written, but not added
  to the chart; start the preview again.
- **Once, a rebuild after a delete found no change**; it didn't happen
  again in later runs. Watch for it.
- **Large NIS.** A production NIS is far larger than the sample. Reading
  only the edited cell's rows (a `DSNM` where clause) would make rebuilds
  cheaper.
- **Enterprise and versioned** geodatabases are untested: no sample was at
  hand.
