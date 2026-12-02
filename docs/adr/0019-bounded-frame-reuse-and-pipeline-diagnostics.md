# Bounded same-tick frame reuse and opt-in pipeline diagnostics

The sampling worker owns a `FrameCaptureBatch`. Crops returned to consumers are
independently owned; shared snapshots are disposed before the worker returns.
Nothing is reused across ticks, games, pause/resume or settings epochs.

## Capture policy

- A single ordinary ROI goes directly to the existing capture backend, without an
  extra snapshot clone or a full-screen staging capture.
- Multiple ordinary ROIs share a full-resolution union only when the union area
  does not exceed the summed source areas and is at most eight million pixels.
  Sparse regions remain independent, including regions on distant monitors.
- When dialogue-option analysis is already due to capture a screen, stage its
  scaled frame only if another due detector or full-resolution ROI can reuse it.
  Priming does not advance scan schedules or force otherwise-disabled probes.
- Dark-screen analysis may crop and downscale that screen frame. A full-resolution
  OCR ROI may reuse it only when the stored pixel density is sufficient. A scaled
  4K screen is never upscaled to stand in for full-resolution OCR.
- Independent sources remain necessary when coverage or density is insufficient.
  This is a planned capture decision, not error recovery. Missing/malformed frames
  fail explicitly, without silently substituting another backend or stale frame.
- Existing desktop/window-capture modes and debug-overlay masking are retained.

This deliberately does not replace small ROI captures with unconditional whole
screen captures, or precompute whole-frame grayscale images without a consumer.
Full-resolution crops preserve exact pixels; scaled analysis crops can differ in
interpolation from independent desktop StretchBlt reads.

## Diagnostics

Diagnostics run automatically, independently of the visible debug panel. The UI
thread keeps a 256-record ring and forwards a rate-limited sample to a bounded
background queue. Routine records are limited to one per kind/outcome every five
seconds; a changed outcome is eligible immediately. Related sampling context is
included when still available. Serialization and IO run on one background worker,
with a 16 KiB stream buffer and a five-second flush interval. No export button or
new setting is added. No subtitle text, candidate text or screenshots are stored.

Files live under `%APPDATA%/GI-Subtitles/Diagnostics`, in UTC-hour partitions with
process/session suffixes. Startup and hourly cleanup remove only owned diagnostic
filenames older than 72 hours; the oldest partial hour may be removed at the
retention boundary. Cleanup is not recursive and does not touch app.log or user
assets. Disk failures are reported in the application log and retried after 30
seconds; queue loss is reported rather than concealed. Shutdown requests a flush
without waiting more than 200 ms on the UI thread. The diagnostic worker and OS
buffering mean abrupt termination can lose the latest buffered records.

Sampling entries contain physical capture count, captured output pixels, reused
requests, physical-capture failures, queue/preparation/UI timings and skipped tick
counts. Preparation includes crop/copy/scaling and detector work outside the physical
backend call. Ordinary/dark OCR entries link to sampling by SampleId; option OCR
links to its held frame. Forced refresh and automatic region searches are separate
requests and may have SampleId zero. Independent searches have their own records.

Each entry carries game and recognition epoch. Records include capture backend, OCR backend and model snapshots.
Durations are milliseconds. Zero can mean a cached/skipped stage, not proof that
work was instantaneous. Option OCR timing includes its Task.Run scheduling interval.
Apply timing includes matching, so it must not be added to MatchMs again.
Queue time may precede the interval measured by OCR TotalMs.

`LargestMeasuredStage` reports a relative stage, not an absolute slowness judgement.
Outcomes distinguish match misses, no text, OCR/application failures and stale
results, while automatic-region search reports search completion separately from
successful matching. A shared frame does not guarantee that all independent regions
in a batch came from the same instant.

## Validation and limits

Deterministic capture tests verify:

- direct single-ROI capture, with the same returned bitmap and no extra copy;
- two overlapping 100×50 ROIs use one 150×50 capture: 7,500 instead of 10,000 output pixels;
- a 1080p screen, dark probe and subtitle ROI use one backend read instead of three;
- insufficient-resolution snapshots do not replace full-resolution OCR;
- distant ROIs do not trigger a large union;
- negative-monitor coordinate cropping preserves individual pixels;
- independent crop ownership survives batch disposal;
- missing and wrong-sized backend frames produce errors;
- a generated 4K dark-screen replay retains subtitle detection after shared cropping.

Ring-buffer tests verify bounded retention, stable snapshots, correlation and stage
classification. These establish resource/behavior properties, not a real-game
latency improvement. Native read cost, crop copies and scaling can vary by hardware
and capture mode. Use automatic diagnostic files to compare live capture counts and end-to-end
latency; do not infer a speedup solely from fewer native calls.


## Automatic logging overhead check

On this machine, seven rounds of 100,000 producer calls gave median times of
10.662 ms for the existing ring and 18.151 ms with the background-log observer and
throttle. Incremental producer cost was about 0.075 microseconds per call (total
0.182 microseconds per call). This measures producer/ring/throttle overhead, not
all added stage timing or real-game FPS. Background file IO is tested for correct
flush, bounded retention, producer-thread isolation and visible errors.
