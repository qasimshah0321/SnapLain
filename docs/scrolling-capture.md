# Snagit 13 scrolling capture — `ScrollingCapture.dll` (decompiled)

Target: `ScrollingCapture.dll` sha256 `02c64b2b…1fbe` (117 KB, x86, OpenCV 3.0). Ghidra 12.1.4 via REA, static only.
Exported C++ names survive, so class/method names below are **observed**; the algorithm reading is
**derived** from Ghidra pseudocode (Evidence `ev_fb3ab7f0…` names, `ev_032435cc…`, `ev_213a335c…`, `ev_4315e6f9…` pseudocode).

## Class map (O)

| Class | Role |
|---|---|
| `IImageProvider` → `BasicImageProvider`, `MemoryEfficientImageProvider` | Frame list. The memory-efficient one spills `cv::Mat`s to temp files (`SaveMat/LoadMat/UnloadMat`, `GetMemoryUsage`). |
| `ITranslationDetector` → `PhaseCorrelationTranslationDetector` | Finds the (dx, dy) offset between consecutive frames. |
| `IStitcher` → `BasicStitcher`, decorated by `BorderDetection` / `BasicBorderDetection` | Builds the tall image; border detection strips static chrome first. |
| `StitcherFactory::CreateBasicStitcher` / `CreateStitcherWithBasicBorderDetection` | Entry points used by Snagit32. |
| `PreviewImage` (`AddCapture`, `UpdatePreview`, `GetPreview`) | Live preview while scrolling. |
| `IStitcherListener` | Progress (vtbl+4, returns false to cancel), done (vtbl+8), error code (vtbl+0xC). |
| `Translation` | `{rows, cols}` int pair. |
| `Utilities` | `CalculateSimilarity`, `CropCaptureImage`, `ClipCorner`, `BlendImages`, `Make{Row,Column}Transparent`. |

## Algorithm (D)

1. **Per-pair translation by phase correlation** (`CalculateCorrelationMatrix`):
   both frames → grayscale (`cvtColor` code 11 = BGRA2GRAY) → zero-padded to
   `getOptimalDFTSize(2·h)` (and/or `2·w`, depending on a direction field: 0 = vertical,
   1 = horizontal, 2 = both) → `dft` (flag 0x10 = complex output) → `mulSpectrums(A, B, conjB=true)`
   → divide by `abs()` (normalised cross-power spectrum) → inverse DFT.
2. **Peak → shift** (`ConvertFrequencyCoordinatesToTranslation`): `minMaxIdx` peak location;
   if peak < size/2 shift = −peak, else shift = size − peak (wrap-around).
3. **Second-peak fallback** (`DetectTranslationWithAlternative`): zero the first peak, take the
   next max; if `secondMax > 0.5 · firstMax` it is kept as an alternative translation.
   After all pairs: if pair *i*'s primary equals pair *i−1*'s and the alternative differs,
   the alternative is substituted (guards against repeated-content false matches).
4. **Parallelism**: `DetectTranslation(provider,…)` runs one pair per `std::thread`, bounded by a
   worker count at `this+0xC`, with a mutex/condvar queue; progress is reported through the listener.
5. **Border detection** (`BasicBorderDetection::FindContent`): for every consecutive pair,
   `absdiff` of the grayscale frames; scan for pixels whose diff > threshold (`this+0xC`) that are
   confirmed by `CheckNearestNeighbors` → shrink a content box (top/left, bottom/right).
   Everything outside the box (sticky headers, footers, scrollbars) is treated as static border and
   is cut out before stitching, then re-attached once (`ExtractBorders / ApplyBorders / AddBorders`).
6. **Compose** (`BasicStitcher::BuildResultImage`): `SizeResultImage` sums the translations into a
   canvas rect; frame 0 copied in; for each next frame accumulate offsets, skip if (0,0)
   (no movement), `CropCaptureImage` keeps only the newly-revealed part — it cuts at the **midpoint
   of the overlap** (`shift + (h − shift)/2`) so seams land in the middle of shared content, not at
   the edge — then `BlendImages` copies it in using the alpha channel as mask.
7. **Similarity metric** (`Utilities::CalculateSimilarity`): `1 − Σ|grayA − grayB| / (w·h·255)`.
8. Stitch reports a 0.9 progress split: translations are the first 90 % of progress, compositing the rest.

Error strings (O): "Not enough images in the IImageProvider", "Failed to detect translations",
"Failed to size the resulting image", "Bad content box created".

## Notes for Pixora (design choices, not copied code)

- Phase correlation is easy to reimplement without OpenCV (FFT via `System.Numerics.Complex`
  or OpenCvSharp). Compute only the vertical shift for the common case (direction 0).
- Do a cheap row-hash match as a first pass; fall back to phase correlation on repetitive content.
- Static-border detection via frame differencing is the key quality feature — implement it.
- Seam at overlap midpoint.

## Snagit32.exe side (O — import names, `ev_2dcc97b9…`)

Snagit32 imports `StitcherFactory::CreateBasicStitcher`, `MemoryEfficientImageProvider`, `PreviewImage`,
`CalculateSimilarity`, a WPF `IAutoScrollHUD` (CaptureInterop) and `CSelectionSettingsScrollingWindow`,
plus user32 `GetScrollInfo` / `SetScrollPos` / `GetScrollPos`. U: whether it scrolls targets by
scrollbar messages, wheel input or both — call sites not yet decompiled.

## Pixora implementation (v0.2) — original design

`src/Pixora/Capture/Scrolling/`:
- `ScrollingCapture` — user picks an area; cursor parked at its centre; `SendInput` wheel notches;
  each frame grabbed only once two consecutive grabs match (smooth-scroll settled). Step size adapts
  to ~60 % of the moving band; an overshoot (no overlap) scrolls back and halves the step. Ends after
  two steps with no movement, Esc, 80 frames or 30 000 px.
- `Stitcher` — shift found by **row-hash voting** (exact rows, blank rows ignored, top-3 candidates
  verified by mean grey error) with a sampled brute-force fallback for resampled content — not phase
  correlation. Moving band = rows changed between frames (static header/footer kept once). Seam at
  overlap midpoint. Edge columns that disagree under the matched shift (scrollbar thumb) are trimmed.
- `ScrollingHud` — click-through, no-activate, `WDA_EXCLUDEFROMCAPTURE` status badge.

Verified with a synthetic 3 000-px page (header, footer, moving thumb, repeated block, ±3 noise):
all 15 shifts exact, 0 content-pixel mismatches.
