# Subtitle fitting and actual-region preview share WPF layout

Live body text and the settings preview use `SubtitleTextLayout.Apply`. WPF measures
unconstrained height with the same width, padding, font family/weight/style/stretch,
wrapping, language, flow direction and line layout. The preferred size remains
unchanged when it fits. Otherwise an integer binary search finds the largest fitting
size down to 18 DIP, or the preferred size itself when the user chose a smaller font.
Fitting never increases a user's preferred size or rewrites/truncates subtitle text.

If text cannot fit at the lower bound, live display keeps that bound and writes an
actionable hint/activity row to enlarge the display region. Repeated identical
failures for a slot are coalesced. A successful fit rearms that slot's warning.
Live text remains constrained to the user's box; the warning must not claim every
line is visible when the region is physically too small. No automatic enlargement
or movement of a configured region occurs.

Primary body, extra pairs, dark-screen text and pinned choice echoes use this fitter.
Primary speaker headers remain above the body as before. Choice echoes that follow
the primary region are height-unconstrained, so they retain preferred size.
Results are cached weakly per TextBlock and invalidated by content, box geometry or
typography changes; unchanged timer ticks avoid repeated WPF measurement.

The settings preview lists configured display regions, uses each target monitor's
DPI to convert physical pixels to DIP, and exposes editable multiline sample text
with bright, dark and gradient backgrounds. It applies the existing subtitle font,
foreground, background and shadow settings. A Viewbox scales the preview down only
when needed; physical size, DIP size, preview percentage and fitted font size are
shown explicitly. This is actual layout at the target region dimensions, not a
promise that a large region is displayed at 1:1 on a smaller settings window.
No configured display region means an actionable empty state, not invented geometry.

Validation covers preferred size, small user sizes, long English wrapping, explicit
multiline overflow, cache invalidation and 100/125/150/200 percent DPI conversions.
