# Default DWM window capture with explicit legacy selection

The normal build captures the selected game's DWM shared window surface rather
than the desktop. The existing WGC borderless-package experiment stays behind
`BORDERLESS_CAPTURE_PREVIEW`; normal builds do not open a WGC session, request
borderless permission, alter game window styles, restore/focus the game or change
graphics registry settings. No automatic desktop/BitBlt fallback is used.

`DwmWindowCapture` is an independent implementation using the undocumented
`DwmGetDxSharedSurface` export. Its shared-resource handle is borrowed, not closed.
The D3D11 device is created on the adapter identified by the returned LUID.
Device/context/staging resources are released on pause, game/window replacement,
adapter change, D3D failure and application exit. Cached HWNDs are checked against
their PID and fresh client/window bounds; a browser title alone is not accepted.

Screen-coordinate requests map to client, outer-window or extended-frame textures
only when their dimensions identify a known layout. Unknown layouts and HDR/other
unsupported formats fail explicitly. BGRA/RGBA 8-bit data is copied to BGR24 using
the GPU row pitch. Requests partially outside the client use black padding, while
requests entirely outside it fail. Existing frame-batch ownership and output-size
contracts remain intact. Scaled analysis currently reads the necessary native ROI
before CPU downscaling; no speedup over GDI StretchBlt is claimed.

Dark-screen, option and automatic-region searches use the current game client
rectangle instead of monitor bounds, so windowed games do not analyze surrounding
desktop content. Capture failures are logged and shown once per changed failure
in the existing hint/activity channel; successful captures clear the failure.
Diagnostics identify the backend as `dwm-shared-surface`.

Validation covers mapping client/decorated/extended textures, negative monitor
origins, partial/outside requests, unsupported geometry, padded GPU row pitches,
BGRA/RGBA channel order and explicit missing-game failures. Native GPU capture,
fullscreen/driver compatibility and performance remain for real-game testing.
Use windowed/borderless-windowed SDR first. This experiment is left uncommitted
at the user's request.

## User-selectable legacy capture

After real-game verification, DWM remains the default. Settings offers DWM game
window and legacy desktop capture, persisted as `UseLegacyScreenCapture` (false
when absent). Switching invalidates pending work, clears frame buffers and resumes
recognition only if it was running. There is no automatic backend fallback.
Legacy capture preserves CopyFromScreen, StretchBlt downscaling, desktop monitor
bounds and debug-overlay filtering. StretchBlt failure is explicit instead of
returning an incorrectly sized frame. Only legacy frames need subtitle-overlay
edge cropping; DWM frames exclude the separate overlay windows.
Performance logs identify the selected backend as `dwm-shared-surface` or
`gdi-desktop`. This setting does not change the separately compiled WGC experiment.
