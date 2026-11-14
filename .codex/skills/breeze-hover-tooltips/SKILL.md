---
name: breeze-hover-tooltips
description: Implement or review delayed explanatory popups for Market Breeze chart lines and markers. Use when a plotted value needs hover semantics without disrupting the shared cursor, zoom, panning, or chart calculations.
---

# Breeze Hover Tooltips

Follow the interaction already accepted for the orange and blue Trading Ensemble
position lines:

- wait 400 ms while the pointer remains over the target;
- keep the popup open without an automatic timeout;
- close it immediately when the pointer leaves the target;
- make the popup non-interactive so it cannot steal the mouse from its owner;
- close pending or open popups when the chart is hidden, unloaded, or redrawn.

Use a transparent hit area wider than a thin line or small marker, while leaving
the visible geometry unchanged. Position the popup from its measured size so it
stays inside the chart where practical. Do not let tooltip handling alter the
shared cursor date, pin state, wheel zoom, drag panning, pane resizing, loaded
series, inference, or trading calculations.

Write the explanation in the user's terminology and identify the date/value it
describes. For an aggregate marker, show the aggregate first and then its actual
components. Group equal lot-level values within each ensemble as `value × N`,
retain distinct levels, keep the established ensemble order, and reuse package
colors for package names.

Before handoff, verify delayed opening, persistence while hovered, immediate
closing on leave, edge placement, and absence of navigation or recalculation
side effects.
