---
name: synchronized-chart-navigation
description: Implement or review synchronized navigation for multiple time-series charts, including cursor-anchored wheel zoom, drag panning, shared date ranges, sliders, crosshairs, and efficient redraws. Use for desktop or web chart windows whose panels and tabs must navigate as one viewport.
---

# Synchronized Chart Navigation

Implement one shared horizontal viewport controller for every related time-series chart in the window. Keep navigation state separate from source data, calculations, and chart-specific rendering.

If the repository contains `docs/chart-navigation.md`, read it before changing code. Treat that file as the project-specific configuration and this skill as the reusable interaction contract.

## Shared state

Maintain one authoritative state containing:

- visible start and end dates or equivalent bar indices;
- visible bar count;
- current cursor date;
- slider position and limits;
- active drag state and drag origin.

All participating charts and tabs use the same horizontal date interval. Each chart retains its own vertical scale and computes it from its visible values unless the project specification explicitly says otherwise.

Switching tabs, resizing the window, or redrawing a chart must preserve the viewport and cursor date.

## Mouse-wheel zoom

Use the wheel to expand or contract the time range around the date under the pointer. Preserve the pointer's relative horizontal position: data expands or contracts on both sides of that date. If no usable pointer or cursor date exists, anchor the zoom at the viewport center.

Clamp the result to the available history and the configured minimum and maximum visible-bar counts. Mark the wheel event handled when appropriate so a parent scroll container does not also move.

Wheel zoom is a view operation. It must not reload market data, recalculate indicators, rerun exports, or mutate the underlying time series.

## Discrete navigation steps

When the project defines a bar increment, keep one shared constant as the
authoritative value for wheel, plus, and minus actions. One ordinary user action
must change the visible range by exactly one increment; do not copy the numeric
literal into individual charts or let different tabs accumulate separate step
sizes. The horizontal slider may retain its own documented small and large
changes.

After changing the visible count, clamp it first and then update every chart,
the slider, range label, and bar-count label through the common viewport path.
Verify the exact increment at the minimum, middle, and maximum of history as
well as after switching tabs.

## Drag panning

Pressing and horizontally dragging with the left mouse button pans the shared viewport like the horizontal slider.

- Capture the mouse when a valid drag begins.
- Convert horizontal pixel displacement to a bar or date displacement using the chart width and current viewport.
- Clamp movement at both ends of the history.
- Release drag state on button-up and on lost mouse capture.
- If the left button is no longer pressed, terminate the drag safely.
- Do not let vertical mouse movement alter the vertical scale.
- Preserve ordinary click behavior until movement exceeds the UI framework's drag threshold when click selection also matters.

## Synchronization

After any wheel, drag, slider, button, or programmatic navigation change, update together:

- every participating visible chart;
- charts on inactive tabs so they open at the same range;
- the horizontal slider;
- visible-range and visible-bar labels;
- the vertical crosshair or cursor date;
- values displayed for the selected date.

Support charts with missing dates or different series lengths by synchronizing on dates and locating nearest available observations. Do not assume identical array indices across series.

Avoid feedback loops when a programmatic slider update raises its change event. Keep one authoritative update path or use a reentrancy guard.

Date-aligned regime ribbons and other categorical strips participate in the
same viewport and cursor synchronization as their parent chart. Reuse one dated
state series and one palette when the same ribbon appears in multiple tabs.
Map by date rather than array position; render a documented neutral/missing
color when no state exists, without shifting later bars. Zooming, panning, and
resizing may select and redraw loaded ribbon values but must not recalculate the
underlying classification.

## Performance

Navigation operates exclusively on already loaded and calculated series.

- Coalesce repeated pointer, wheel, slider, and resize events into at most one viewport redraw per UI frame.
- Use binary search or maintained indices for date lookup rather than scanning complete histories on every event.
- Redraw only elements whose viewport or cursor actually changed.
- Avoid copying full series, allocating large temporary collections, or performing provider calls in input handlers.
- Keep expensive calculations off the UI thread.
- Skip rendering work for hidden charts when the framework can restore them correctly on activation.

Do not parallelize UI-object access. Parallelism is appropriate only for independent data calculations before UI presentation.

## Multi-panel chart presentation

When matching an established chart window, inspect a visual reference as well
as the data contract. Keep panel titles inside the upper-left of their own plot
areas and reuse the established title font, weight, and placement. Do not add a
duplicate legend above the chart when selectors already identify the visible
series.

For every vertically stacked pane, preserve the reference chart's horizontal
guides and axes. When the requested layout has three internal horizontal guide
lines, render five scale levels (top, 25%, 50%, 75%, bottom); panel borders do
not count as internal guides. Show integer scale labels on both left and right
when requested, including fixed-percentage and count panes rather than only the
price pane. Reserve axis padding so labels cannot overlap curves or titles.

For a four-pane chart, expose three independently draggable horizontal
dividers. Vertical divider drag changes only the two adjacent pane heights,
enforces useful minimum heights, preserves the overall chart height, and must
take precedence over the shared horizontal-pan gesture. Release resize state on
button-up and lost mouse capture.

A draggable divider must have a persistent visible affordance, not only a
hidden hit area or a cursor change on hover. Reuse the established muted
splitter color and thickness from the surrounding application so the divider
is visible against the plot background without competing with data lines.

Collapsing a pane must not remove the divider strips around its compact header.
Use a downward triangle for an expanded pane and an upward triangle for a
collapsed pane. When a collapsed pane lies between expanded panes, either
adjacent divider remains draggable and redistributes height between the nearest
expanded pane above and below without reopening the collapsed pane. Keep the
collapsed header at its fixed compact height and persist the resulting expanded
pane weights. A divider with no expanded pane on one side remains visible but
must not pretend to be draggable.

When the visual reference uses separately framed panes, render every pane as
its own card with its own fill and thin border on a shared background. Place
the visible splitter inside a contrasting gutter between the cards, rather
than drawing it over either pane's data area or frame.

Match the reference chart's plot-axis treatment as a unit: axis line, label
font and color, title header, last-value annotation, and padding between the
last sample and the axis. Do not substitute an outer card border for an inner
plot-axis line, and do not wrap an already framed pane stack in a redundant
second frame.

If one tab requires a reduced shared navigation strip, hide only the specified
readouts while that tab is selected. Preserve the authoritative viewport
controls and restore the readouts when another tab is selected. Treat the
visible-bar count between minus and plus as part of the standard viewport
control group; do not hide or reposition it unless the user explicitly asks.

When a chart has a configurable research-window boundary, place its dedicated
minus/value/plus group next to, but outside, the authoritative viewport group.
Match the control accent to the boundary so the relationship is visible. A
change must update the boundary and every dependent period label or cached
statistic together without restarting data loading or model inference. Persist
the value only when the project specification requests persistence; otherwise
restore the specified default on every new application start.

Distinguish line semantics deliberately. Package or scenario aggregates may use
one color per package, while ranked members such as deciles use a stable
multi-color rank palette. Changing opacity within one hue does not satisfy a
request for individually colored ranks.

Controls above a chart should earn their space. Remove a manual calculate
button when calculation is defined to start automatically on first tab
activation. When the user asks to browse directories, use a real lazily loaded
directory tree rather than a flat combo-box list or a recursive whole-drive
scan. Keep the current path compact and readable. Match established surfaces:
put selectors and checkboxes on a white control strip while the plot area keeps
its specified ivory background, and use consistent spacing between controls.

When a costly chart is explicitly lazy-loaded, start its calculation once on
the first activation after prerequisites are ready. Returning to the tab,
changing visibility, resizing, or using shared navigation must not restart it.
If the tab was selected before prerequisites completed, start it once when they
become ready and the tab is still selected.

## Configurable project values

Read these from the project specification or existing implementation rather than inventing them:

- default, minimum, and maximum visible bars;
- wheel zoom increment or factor;
- plus/minus button increment;
- slider small and large changes;
- research-window default, increment, bounds, accent, and persistence policy;
- participating charts and master timeline;
- whether the plus/minus buttons preserve the right edge or use another anchor;
- cursor and crosshair behavior.

When no project values exist, choose conservative defaults and make them easy to adjust.

## Verification

Verify behavior at the beginning, middle, and end of the available history. Check cursor-anchored zoom, centered fallback zoom, both pan boundaries, slider equivalence, tab changes, missing trading dates, different series lengths, lost mouse capture, rapid wheel input, and window resizing.

Confirm through instrumentation or code inspection that navigation does not trigger data-provider requests, indicator recalculation, or export. Confirm that vertical auto-scaling remains independent for each chart.

For a lazy-loaded tab, also verify that the main calculation does not run the
tab-specific workload, first activation runs it once, and repeated activation
does not run it again. Compare titles, axes, horizontal guides, palettes, and
toolbar density against the supplied visual reference.

For duplicated regime ribbons, confirm that the same cursor date has the same
category and color in every tab before and after zoom, pan, resize, and tab
changes. When a discrete bar increment is configured, verify that one wheel or
plus/minus action changes the visible count by exactly that amount.
