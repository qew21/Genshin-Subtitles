# Follow the selected game for automatic recognition

The optional `AutoRecognizeGame` setting defaults to false and is independent of
Windows startup. A 750 ms background probe watches only the selected game's known
executables and window metadata; it requires no administrator privileges or game
memory access. A generic Unreal executable also needs the game's window title.
Closed, starting, minimized, background, foreground and detection failure are
distinct outcomes. Detection errors pause recognition and remain visible in the
settings status and activity log; later probes retry.

Automatic recognition runs only with a foreground game, a loaded engine, matching
language data and a configured capture region. Missing prerequisites are visible;
no network requests or content downloads are added by the watcher. Manual pause
survives focus changes and game restarts until the user rearms with the recognition
hotkey. Changing the setting rearms the controller. Disabling it leaves any running
session under manual control. Game selection remains manual.

Automatic suspension stops capture, hides and clears subtitle bodies, stops voice,
invalidates queued/in-flight results and resets frame baselines. Manual mode retains
the existing stop/resume display behavior. Busy OCR ownership survives invalidation
until the worker completes, so an old result cannot consume a newer worker's slot.
Capture, force-refresh and OCR continuations check a recognition epoch; foreground
is also checked before capture and result application. The window-capture preview
releases its source on suspension and rebinds when recognition resumes.

Settings show the current state and the existing activity log records transitions,
not every probe. Three UI locales share the same state resource keys.

Validation: state-policy lifecycle/pause/failure tests and session stale-result
regressions, plus existing overlay tests. Real-game foreground/minimize/relaunch,
high-DPI placement and protected/fullscreen capture still require live validation.
