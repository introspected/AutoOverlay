# AutoOverlay AviSynth plugin

**ENG** | [RUS](README_rus.md)

AutoOverlay combines different versions of the same video in AviSynth+. You can use one version as the base, recover parts of the frame from another, and use a third source where it has better coverage or quality. You can also match colors between synchronized sources.

[Workflow](#workflow) · [Three-source example](#three-source-example) · [Color matching modes](#color-matching-modes) · [Filter reference](#filters)

### Requirements
- AviSynth+ 3.7+: https://github.com/AviSynth/AviSynthPlus/releases/
- AvsFilterNet plugin https://github.com/Asd-g/AvsFilterNet (included)
- SIMD Library https://github.com/ermig1979/Simd (included)
- warp plugin v0.1b by wonkey_monkey https://forum.doom9.org/showthread.php?t=176031 (included)
- Avsresize based on z.lib: https://codeberg.org/StvG/avsresize/releases (for ColorMatchChain, not included)
- ResampleMT by jpsdr: https://github.com/jpsdr/ResampleMT/releases (for better performance, not included)
- MVTools https://github.com/pinterf/mvtools/releases (for aoInterpolate, not included)
- RGTools https://github.com/pinterf/RgTools/releases (for aoInterpolate, not included)
- .NET framework 4.8+
- Windows 7+
- For editing and debugging scripts, it is recommended to use AvsPmod: https://github.com/gispos/AvsPmod

### Installation
- Copy the files from the x86/x64 folders to the AviSynth plugins folders.
- In the properties of the DLL files in Windows Explorer, it may be necessary to "Unblock" the files.
- It is recommended to use the x64 version for better performance.

### Loading the Plugin
    LoadPlugin("%plugin folder%\AvsFilterNet.dll")
    LoadNetPlugin("%plugin folder %\AutoOverlay_netautoload.dll")
AviSynth+ supports automatic plugin loading if the .NET plugin file name contains the `_netautoload` suffix, which is present by default.

## Two-image example
    portrait = ImageSource("Lenna.portrait.jpg")
    landscape = ImageSource("Lenna.landscape.jpg")

    OverlayEngine(portrait, landscape)
    OverlayRender(portrait, landscape, colorAdjust = 1, preset = "fitscreenblur", width=500, height=500)

<details> 
    <summary><b>Two source images and the resulting composite</b></summary>
    <p>
        <img src="https://github.com/introspected/AutoOverlay/blob/master/sample/Lenna.portrait.jpg"/>
        <img src="https://github.com/introspected/AutoOverlay/blob/master/sample/Lenna.landscape.jpg"/>
        <img src="https://github.com/introspected/AutoOverlay/blob/master/sample/Lenna.AutoOverlay.png"/>
    </p>
</details>

## Workflow

Build the project from scripts that cover the entire video. Choose one base source and use its timeline throughout. As you work, record timing adjustments, scene boundaries, masks, and source choices in the scripts. You can then reopen the final script and reproduce the same edit.

| Example file | Role |
| --- | --- |
| `Base.avs` | Base source and project timeline |
| `Wide.avs`, `Tall.avs` | Additional sources synchronized to `Base.avs` |
| `IndexWide.avs`, `IndexTall.avs` | Alignment passes for each source against `Base.avs` |
| `wide.stat`, `tall.stat` | Saved alignment for each pair |
| `Hybrid.avs` | Final compositing, color matching, and edits |

### 1. Synchronize sources frame by frame

Find the same frame in each version. Cuts and distinct movements make good reference points. Check the beginning, middle, and end, as well as the frames after inserts or missing scenes. If the offset changes after a cut, record a timing adjustment there.

Use AviSynth's `Trim`, `DeleteFrame`, and `DuplicateFrame` or the helpers in [OverlayUtils.avsi](#user-functions). `aoDelay` adds or removes frames at the start, `aoShift` shifts frames from a given point, and `aoDelete` removes a range. Save the adjustments in each source script. Crop black bars with `Crop` and prepare both clips for analysis in the same color space type (YUV or RGB) and at the same bit depth. Their resolutions can differ.

### 2. Preview the alignment

Open the following script in AvsPmod. With `statFile` omitted, the trial results stay in memory.

```avisynth
base = Import("Base.avs")
wide = Import("Wide.avs")
config = OverlayConfig()
engine = OverlayEngine(base, wide, configs = config)
engine.OverlayRender(base, wide, preset = "Difference", debug = true)
```

Step through consecutive frames in a static shot, during motion, and across several cuts. In `Difference` mode, a well-aligned overlap looks relatively even. Double edges usually indicate a geometry mismatch or a timing offset. If the edges line up but the overlap still stands out, compare color and brightness. A lower `diff` indicates a closer measured match. Use the preview to judge the result.

Start with the defaults. These are usually the most useful [OverlayConfig](#overlayconfig) settings to adjust:

| Parameter | How to choose a value |
| --- | --- |
| `aspectRatio1`, `aspectRatio2` | Allowed width-to-height range for the **overlay after alignment**. If it should stay close to 2.40:1, try `aspectRatio1 = 2.38, aspectRatio2 = 2.42`. A narrow range reduces the search and helps prevent visible stretching. |
| `minSourceArea` | Minimum percentage of the **base** covered by the overlap. For example, `70` requires the overlay to cover at least 70% of the base. Lower this threshold if much of the base is absent from the other source. |
| `minOverlayArea` | Minimum percentage of the **overlay** inside the overlap. For example, `80` requires at least 80% of the overlay to overlap the base. Lower this threshold if the overlay adds a large area beyond the base. |

Both area thresholds refer to the same overlap and measure it against different frames. A threshold that is too high can rule out the correct match. A threshold that is too low can admit a coincidental match in a small area.

Use `sourceMask` or `overlayMask` in [OverlayEngine](#overlayengine) to exclude logos or other unwanted elements from the comparison. Make a full-range mask with the same dimensions and bit depth as its clip. Use black (`0`) for the excluded area and full white (`255` at 8 bits, `1023` at 10 bits) for the area to keep. `OverlayEngine` measures only pixels with the maximum mask value. `ColorMatch` uses the same rule for its histograms. `OverlayRender` uses intermediate values for partial opacity, so soften the mask edge for a smooth seam. Expand the black area before blurring so the entire logo stays under it. See the [logo removal tip](#practical-tips).

If the sources differ noticeably in color or brightness, try `OverlayEngine(..., colorAdjust = 0)`. This matches the overlay toward the base during the alignment search. Use `1` for the reverse direction or `-1` to disable it. Set the color of the final composite separately in `OverlayRender`.

If the sources differ substantially in geometry and the distortion stays constant throughout the video, tune a fixed `Quad` or `Warp` transform while viewing the `Difference` preview. Check it in several places, then apply it in the source preparation script. Use that prepared clip for both the alignment pass and the render. `OverlayEngine` can then solve for the remaining shift, scale, and other changes.

### 3. Collect alignment statistics for the full video

Copy the settings you verified into `IndexWide.avs`, set `statFile`, and return `OverlayEngine` directly. In AvsPmod, use **Video → Tools → Run analysis pass** to request every frame in order. Comment out the preview `OverlayRender` to avoid compositing each frame during analysis. Replace the sample aspect ratio and overlap thresholds below with the values you verified. Carry over any masks and `OverlayEngine.colorAdjust` settings too.

```avisynth
base = Import("Base.avs")
wide = Import("Wide.avs")
config = OverlayConfig(aspectRatio1 = 2.38, aspectRatio2 = 2.42, minSourceArea = 70, minOverlayArea = 80)
engine = OverlayEngine(base, wide, configs = config, statFile = "wide.stat")
# engine.OverlayRender(base, wide, preset = "Difference", debug = true)
return engine
```

**Scene boundaries.** If you know where the cuts are, pass `sceneFile = "scenes.txt"`. The predictor rechecks alignment at the start of each scene and keeps its neighboring-frame checks within scene boundaries. This makes alignment more reliable around cuts. List the zero-based frame number of each scene start on its own line.

If your source contains Dolby Vision metadata, you can get the list from its RPU with `dovi_tool`. These commands extract the RPU from an HEVC track in an MKV file and export frame numbers marked with `scene_refresh_flag`. Check the cuts in the video and map the frame numbers back to the base timeline if you shifted or edited the source used for the export. [dovi_tool documentation](https://github.com/quietvoid/dovi_tool#dolby-vision-metadata-utilities)

```text
dovi_tool extract-rpu input.mkv -o RPU.bin
dovi_tool export -i RPU.bin -d scenes=scenes.txt
```

**Parallel analysis.** One to four AvsPmod instances are usually enough. Open the same indexing script in each instance with a separate, non-overlapping range. For example, return `engine.Trim(0, 59999)` in the first instance and `engine.Trim(60000, 0)` in the second to process the rest. Put `Trim` after `OverlayEngine` so the entries in the shared `.stat` retain their original frame numbers.

When possible, split at known scene boundaries and use the same `sceneFile` in every instance. The predictor uses neighboring frames and can revise earlier statistics, so a range starting mid-scene may produce different results near the split. Use one instance if there are no suitable boundaries or you need the result of a continuous pass. When all ranges are done, check that the statistics cover the entire timeline.

### 4. Review the statistics in OverlayEditor

Open the full indexing script and add `editor = true` to `OverlayEngine`. Review cuts, motion, frames with a high `diff`, and the joins between parallel ranges. Use **Defective only** to find candidates, then inspect them visually. Save any edits to the `.stat` file.

### 5. Repeat for each additional source

Follow the same process for `Tall.avs` to produce `tall.stat`. Pass the same `Base.avs` as the first argument of each `OverlayEngine`. All layers will then share the base coordinate system, and you can adjust framing and seams in the final script.

### 6. Build the final script

Open the verified `.stat` in `READONLY` mode and pass the engine to [OverlayRender](#overlayrender). `FullFrame` is useful when you want to retain more of the picture, and `colorAdjust = 0` matches the additional material to the base. Check colors and seams across several scenes. If you need more control, use [ColorMatchChain](#colormatchchain) to prepare the color separately.

```avisynth
base = Import("Base.avs")
wide = Import("Wide.avs")
engine = OverlayEngine(base, wide, statFile = "wide.stat", mode = "READONLY")
engine.OverlayRender(base, wide, preset = "FullFrame", colorAdjust = 0)
```

Rebuild the statistics for the affected pair if you change the timing or framing of an indexing input. You can adjust the final compositing and color settings using the existing alignment.

### 7. Record edits for individual ranges

If a section needs a different layer order, mask, or color treatment, build that version on the same timeline and record the affected range in `Hybrid.avs`.

- `main.aoReplace(other, 12480, 12959)` takes the specified range from the full-length, synchronized `other` clip.
- `main.aoOverwrite(patch, 12480)` places the short clip `patch` starting at frame `12480`, using `patch` from its first frame.
- `main.aoTransitionScene(other, 12480, 12959, length = 8)` adds smooth transitions around the range. Both versions need enough frames before and after the replacement for those transitions.

### Practical tips

- If denoising or other expensive filtering slows down indexing, save the prepared source to an intermediate lossless file. Keep the same frame order and framing.
- Make a separate copy of the `.stat` file before comparing settings or recalculating many frames. You can then return to the verified alignment and any manual edits.
- If the overlay is mainly there to fill the edges, try `opacity = 0` in `OverlayRender`. The base stays visible in the overlap, while the additional source can fill areas around it.
- If the sources have the same framing, try combining them with [ComplexityOverlay](#complexityoverlay) or [ComplexityOverlayMany](#complexityoverlaymany). If you also need to match colors, generate the mask first with `ComplexityOverlay(clip1, clip2, steps = 2, smooth = 0.5, mask = true)`, then correct the color and use the mask with `Overlay`.
- To convert between HDR and SDR, try [ColorMatchChain](#colormatchchain) with `HdrConversion` or `HdrConversionHQ`. If the framing changes over time, supply the alignment through `engine`.
- For a stationary logo in 8-bit YUV, load a white mask with a black region using `ImageSource("logo.png", end = 0, pixel_type = "Y8")`. Expand and soften the edge with `mask.aoExpand(3, "darken", 1.5)` so the gray transition stays outside the logo. For a moving logo, synchronize the mask with its source. Use it in `OverlayEngine` and `OverlayRender`, or as `sampleMask` or `referenceMask` for standalone color matching. Check that another layer covers the logo area.
- To find timing offsets or damaged frames in clips with the same framing, resize them to the same resolution and collect statistics with a high `maxDiff`, such as `1024`, and `sceneDiffTolerance = 10000`. Reopen the same `.stat` with `editor = true`, lower `maxDiff` to a suitable threshold, such as `5`, and turn on **Defective only**.

## Three-source example

Suppose the full video is available in three framings. Use a 16:9 clip as the base, a 21:9 clip to extend the sides, and a 4:3 clip to extend the top and bottom where it shows more than the base. Aspect ratio alone does not determine coverage. Check a few frames to see what each version actually adds.

Compute `wide.stat` and `tall.stat` against the same base. Pass the 21:9 version as the main overlay and add the 4:3 version through [OverlayClip](#overlayclip). Both alignments apply across the full timeline.

```avisynth
base = Import("Base.avs")
wide = Import("Wide.avs")
tall = Import("Tall.avs")

wideEngine = OverlayEngine(base, wide, statFile = "wide.stat", mode = "READONLY")
tallEngine = OverlayEngine(base, tall, statFile = "tall.stat", mode = "READONLY")
tallLayer = OverlayClip(tallEngine, tall)

wideEngine.OverlayRender(base, wide, extraClips = tallLayer, preset = "FullFrame", width = 1920, height = 1080, colorAdjust = 0)
```

Check colors and seams in the overlaps and confirm which parts of the outer frame the sources cover. For a logo or damaged area, use `OverlayClip(..., mask = mask)` and apply the mask during indexing if needed. Set `minor = true` if the extra layer should fill part of the composite without influencing the overall framing.

## Color matching modes

Start with the built-in color matching in `OverlayRender` if the layers show a visible color seam. It compares histograms from the overlap and applies the adjustment to the whole layer. Use `colorAdjust = 0` to match additional layers toward the base, `1` to use the main overlay as the reference, or `-1` to disable correction. For two clips with the same bit depth, values between `0` and `1` blend the two targets. With extra layers, use `-1`, `0`, or `1`.

| Mode | When to use it | Settings |
| --- | --- | --- |
| Current frame | The adjustment needs to follow changes in color. This is a good starting point. | Leave `colorFramesCount = 0` and omit `colorFrames` and scene keyframes. |
| Neighboring frames | Color at the seam flickers from frame to frame. | Start with a small `colorFramesCount`, such as `2`. `colorFramesDiff` limits changes in histogram mismatch, and `colorMaxDeviation` limits changes in alignment geometry. |
| Selected frames | You want one adjustment for a section or a whole clip and know which frames to use. | Pass frame numbers to `OverlayRender.colorFrames` or `ColorMatch.frames`. Pick representative frames with a well-aligned overlap. |
| Per scene | Color varies between scenes and the adjustment should stay consistent within each one. | Pass `sceneFile` and `sceneClips` to the `OverlayEngine` used for rendering. When it finds keyframes for a scene, those frames take precedence over a manual list and neighboring frames. |

One lightweight clip synchronized with the base across the entire timeline is usually enough for `sceneClips`. Keep the source loading and timing edits in this branch and skip expensive filtering, warping, and color matching. `OverlayEngine` reads the clip at project frame numbers to select frames with extreme pixel values and a wide signal range. The color measurements themselves come from the aligned images. Here is how to set it up for a pair of sources:

```avisynth
base = Import("Base.avs")
wide = Import("Wide.avs")
sceneGuide = Import("BaseTiming.avs") # Base timeline with no additional processing
engine = OverlayEngine(base, wide, statFile = "wide.stat", mode = "READONLY", sceneFile = "scenes.txt", sceneClips = sceneGuide)
engine.OverlayRender(base, wide, preset = "FullFrame", colorAdjust = 0)
```

Tune the other parameters according to what you see in the preview.

- `adjustChannels` in `OverlayRender` and `channels` in `ColorMatch` limit the adjustment to selected channels. In YUV, `"y"` adjusts luma and `"uv"` adjusts chroma.
- `gradientColor` / `gradient` can help when different parts of the frame need different corrections. Gradient mode estimates color with emphasis on each corner. Try it where the mismatch varies noticeably across the frame.
- `colorBuckets` / `length` set the histogram size. `colorDither` / `dither` control dithering with a full-length histogram, and `colorExclude` / `exclude` reduce the effect of rare values when matching without dithering. Start with the defaults and adjust if you see banding or outliers.
- In standalone `ColorMatch`, use `intensity` to reduce the strength of the adjustment, and `frameBuffer` and `frameDiff` to control which neighboring frames contribute. Use [ColorMatchChain](#colormatchchain) for multi-step correction, color space changes, or HDR/SDR conversion. If you have already prepared the color with a separate chain, check the final render with `colorAdjust = -1`.

### Color matching without auto-alignment

To match the color of one version to another, start with [ColorMatch](#colormatch). The input clip is **what you want to correct**, `reference` provides **the colors you want to match**, and `sample` is **the part of the input you use to measure its original colors**. `sample` and `reference` must show the same part of the image at the same time. Their resolutions can differ because the filter compares histograms.

For identical framing, use `target.ColorMatch(reference)`. If the target is wider, crop only `sample` to the shared area. The adjustment still applies to all of `target`. In this example, the target has 240 extra pixels on each side:

```avisynth
target = Import("Wide.avs")
reference = Import("Base.avs")
sample = target.Crop(240, 0, -240, 0)
return target.ColorMatch(reference, sample = sample)
```

Use the same color space type (YUV or RGB) for all three clips, and keep `sample` at the same bit depth as `target`. Use masks to exclude titles, logos, or bars from the measurements. For multi-step correction or HDR/SDR conversion, see [ColorMatchChain](#colormatchchain). If the overlap moves from frame to frame, compute the alignment with `OverlayEngine` and use the built-in correction in `OverlayRender`, or pass the alignment to `ColorMatchChain` through `engine`.

## Filters
### OverlayConfig
    OverlayConfig(string preset, float minOverlayArea, float minSourceArea, float aspectRatio1, float aspectRatio2,
                  float angle1, float angle2, float minAngleStep, float maxAngleStep, float angleStepCount,
                  clip warpPoints, int warpSteps, int warpOffset, int minSampleArea, int requiredSampleArea,
                  float maxSampleDiff, int subpixel, float scaleBase, int branches, float branchMaxDiff,
                  float acceptableDiff, float correction, float rotationCorrection, int minX, int maxX,
                  int minY, int maxY, int minArea, int maxArea, bool fixedAspectRatio, bool debug)

The filter describes the auto-alignment configuration for OverlayEngine. It contains the boundary values of overlay parameters such as the coordinates of the top-left corner of the overlaid image relative to the base image, the width and height of the overlaid image, and the rotation angle. The configuration also includes parameters for the operation of OverlayEngine. 
The filter's result is a fake frame in which the parameters are encoded, allowing them to be read by OverlayEngine. 
It is possible to combine multiple configurations into chains using standard clip concatenation: `OverlayConfig(…) + OverlayConfig(…)`. In this case, OverlayEngine will sequentially test each configuration at each step until an acceptable *diff* value is achieved.

#### Parameters
- **preset** (default medium) - preset for the main parameters. The *low*, *medium*, *high*, and *extreme* presets adjust quality and performance. *low* is the fastest and least accurate, while *extreme* is the opposite. The *fixed* preset is intended for cases where one image is clearly inscribed within the boundaries of the base clip.

| Parameter / Preset  |   Low   |  Medium  |   High   |  Extreme  |   Fixed   |
| ------------------- | ------- | -------- | -------- | --------- | --------- |
| Subpixel            | 0       | 1        | 2        | 3         | 0         |
| Branches            | 1       | 2        | 3        | 4         | 1         |
| MinSampleArea       | 1000    | 1500     | 1500     | 2000      | 1500      |
| RequiredSampleArea  | 1000    | 3000     | 4000     | 5000      | 3000      |
| RequiredSampleArea  | 1000    | 3000     | 4000     | 5000      | 3000      |
| RotationCorrection  | 0.5     | 0.5      | 1        | 1         | 0.5       |
| FixedAspectRatio    | false   | false    | false    | false     | true      |
| MinOverlayArea      | default | default  | default  | default   | 100       |

- **minOverlayArea** - the minimum ratio of the used portion to the total area of the overlaid image, in percent. By default, it is calculated so that the overlaid clip can fully cover the base clip (panscan mode). For example, if the base clip resolution is 1920x1080 and the overlaid clip is 1920x800, the parameter value will be 800/1080=74%. 
- **minSourceArea** - the minimum ratio of the used portion to the total area of the base image, in percent. By default, it is calculated so that the base clip can fully include the overlaid clip (panscan mode). For example, if the base clip resolution is 1920x1080 and the overlaid clip is 1440x800, the parameter value will be 1440/1920=75%. 
- **aspectRatio1** and **aspectRatio2** - the range of acceptable aspect ratios for the overlaid image. By default, it is the aspect ratio of the overlaid clip. It can be specified in any order: `aspectRatio1=2.35, aspectRatio2=2.45` is the same as `aspectRatio1=2.45, aspectRatio2=2.35`. By default, it equals the aspect ratio of the overlaid clip if *FixedAspectRatio = true*; otherwise, a tolerance is added as *minDimension + (Correction + rotationShift) × 2) / minDimension - 1*, where *minDimension* is the smaller side of the overlaid clip, and *rotationShift* equals *RotationCorrection* if the angles are non-zero, otherwise 0. 
- **angle1** and **angle2** (default 0) - the range of acceptable rotation angles for the overlaid image. Can be specified in any order. Negative values indicate clockwise rotation, positive values indicate counterclockwise rotation.
- **minAngleStep** (default 0.05) - the minimum rotation step of the image, in degrees.
- **maxAngleStep** (default 1) - the maximum rotation step of the image, in degrees.
- **angleStepCount** (default 2) - the number of rotation steps at each overlay parameter selection step.
- **warpPoints** (default empty) - a sequence of Rect-type clips describing the initial points of warp transformations and possible deviations along the X and Y axes, which will be passed to the warp filter. Example: `Rect(0,0,3,3) + Rect(1920,800,3,3) + Rect(1920,0,3,3) + Rect(0,800,3,3) + Rect(960,400,3,3)`. This describes warp transformations with a maximum range of 3 pixels at the corners and center of an image sized 1920x800.
- **warpSteps** (default 3) - the number of warp transformation iterations. Higher values are better but slower.
- **warpOffset** (default 0) - the magnitude of the warp transformation shift from the last step to the first (at a lower resolution). Lower values are better but slower.
- **minSampleArea** (default 1500) - the minimum area in pixels of the base image at the first step. Smaller values are faster but increase the risk of incorrect results. Recommended range: 500-3000. 
- **requiredSampleArea** (default 3000) - the maximum area in pixels of the base image at the first step. Smaller values are faster but increase the risk of incorrect results. Recommended range: 1000-5000.
- **maxSampleDiff** (default 5) - the maximum allowable *diff* value of the reduced base image between steps. If this value is exceeded, the previous step will not be performed. Used to select the initial image size between *minSampleArea* and *requiredSampleArea* and the corresponding step.
- **subpixel** (default 0) - the level of subpixel overlay precision. 0 - one-pixel precision, 1 - half-pixel, 2 - quarter-pixel, and so on. Zero is recommended if one clip has significantly lower resolution than the other. 1-3 is recommended if both clips have roughly the same resolution. Negative values are also supported, in which case the overlay will be performed with reduced precision but faster. 
- **scaleBase** (default 1.5) - the base for calculating the reduction coefficient using the formula `coef=scaleBase^(1 - (maxStep - currentStep))`. Lower values result in more steps. 
- **branches** (default 1) - the number of best overlay parameters from the previous step to use for the search in the current step. Higher values are better but slower. Essentially, this is the branching depth.    
- **branchMaxDiff** (default 0.2) - the maximum difference at the current step between the *diff* values of the best search parameters and others. Used to discard unpromising search branches.
- **acceptableDiff** (default 5) - the acceptable *diff* value, after which subsequent configurations in the OverlayConfig chain are not tested.
- **correction** (default 1) - the magnitude of correction for a certain parameter from the previous step to the current step. Higher values test more parameter variations but take longer.
- **rotationCorrection** (default 0.5) - additional correction if the image rotation angle is non-zero.
- **minX**, **maxX**, **minY**, **maxY** - the allowable range of coordinates for the top-left corner of the overlay, unlimited by default. 
- **minArea**, **maxArea** - the range of allowable area for the overlaid image, in pixels. Unlimited by default.
- **fixedAspectRatio** (default false) - a mode for exact aspect ratio of the overlaid clip, applicable only when *aspectRatio1=aspectRatio2*.
- **debug** (default false) - display of configuration parameters.

### OverlayEngine                  
    OverlayEngine(clip source, clip overlay, clip sourceMask, clip overlayMask, string statFile,
                  string preset, int sceneBuffer, int shakeBuffer, bool stabilize, bool scan, bool correction,
                  int selfCheckInterval, float frameDiffTolerance,
                  float frameAreaTolerance, float sceneDiffTolerance, float sceneAreaTolerance,
                  float frameDiffBias, float maxDiff, float stickLevel, float stickDistance,
                  clip configs, string presize, string resize, string rotate, bool editor, string mode,
                  int colorAdjust, string sceneFile, clip[] sceneClips, bool SIMD, bool debug, string debugLog)

The filter takes two clips as input: the base clip and the overlaid clip, and performs an auto-alignment procedure by resizing, rotating, and shifting the overlaid clip to find the minimum *diff* value. The optimal overlay parameters are encoded into the output frame so they can be read by other filters. The sequence of such frame-by-frame overlay parameters (statistics) can be accumulated in memory or in a file for reuse without needing to repeat the costly auto-alignment procedure. The statistics file can be analyzed and edited in the built-in graphical editor. Statistics are accumulated as the clip is navigated in any direction, provided the movement is frame-by-frame sequential; otherwise, neighboring frames will not be considered.

#### Parameters
- **source** (required) - the first, base clip.
- **overlay** (required) - the second, overlaid clip. Both clips must be in the same color space type (YUV or RGB) and bit depth.
- **sourceMask**, **overlayMask** (default empty) - masks for the base and overlay. The `diff` calculation includes only pixels with the maximum value in each supplied mask. RGB channels are analyzed separately. For YUV, the calculation uses luma. Match the dimensions and bit depth of the corresponding clip and use full-range values. If a YUV mask was saved in limited range, convert it with `ColorYUV(levels="TV->PC")`.
- **statFile** (default empty) - the path to the file with overlay parameter statistics. If not specified, statistics are accumulated only in memory within a single session. Recommended usage scenario: for initial manual parameter tuning, do not use a statistics file; use it for a test run to gather statistics, analyze, and adjust them in the editor.
- **preset** (default medium) - preset for the filter's main parameters, affecting the balance of quality and performance.

| Parameter / Preset |   Low   |  Medium  |   High   |
| ------------------ | ------- | -------- | -------- |
| SceneBuffer        | 10      | 30       | 50       |
| ShakeBuffer        | 1       | 2        | 3        |
| FrameDiffTolerance | 10      | 7        | 5        |
| SceneDiffTolerance | 75      | 50       | 25       |
| MaxDiff            | 20      | 15       | 10       |
| SelfCheckInterval  | 0       | 50       | 30       |

- **sceneBuffer** (medium: 30) - diff history and trend window, clip cache size, and maximum lookahead. There is no hidden 8..64 clamp or separate 12-observation trend window. Statistics need at least 6 observations; shorter windows still permit jump checks and independent checks. Zero disables history and neighboring-frame analysis. Following an unproductive diagnostic search, a directed sequence of changing optima can confirm its weak beginning for first-pass tracking. Such probes run at most once per window, reuse cached results, and stop at known cuts.
- **shakeBuffer** (medium: 2) - target number of observations for ordinary geometry confirmation, including the current frame. Supporting evidence is checked backward within `sceneBuffer` until improvement ends, then forward when needed. ShakeBuffer confirmation itself does not rewrite stored results; correction controls Scan onset recovery. Zero aligns every frame independently.
- **debugLog** (unset by default) - optional UTF-8 TSV diagnostics containing frame, duration, geometry, diff, and the same decision text shown in the frame. AlignKey/ScanKey/DraftKey/RepeatKey rows describe actual operations only; cache hits are not searches. Frame rows measure alignment-info computation, excluding subsequent OverlayRender work. Existing files are appended; use a different path for each simultaneous graph. Timers and file writes are disabled when unset.
- **stabilize** (default true) - retain exact geometry until diff evidence warrants a search; return to holding geometry when movement stops.
- **scan** (default true) - allow local searches when movement is suspected. False uses independent alignment instead. Disabling both stabilize and scan aligns every frame independently. Motion confirmation requires an interval of at least three steps. A stop requires at least five observations without directed motion within the current scene. Confirmed motion includes small steps within the frame tolerances.
- **correction** (default true) - permits the predictor to replace existing statistics when saving a recalculated result. False preserves existing geometry and diff, while allowing missing frames to be saved. Applies to both memory and StatFile. After Scan is confirmed, it also restores the weak beginning in previously saved statistics by searching each earlier frame and independently validating the recovered endpoints. Without statFile this reverse recovery is limited to sceneBuffer; with statFile it can extend beyond the buffer through contiguous saved observations. A stationary sequence, reversal, missing history or known scene boundary ends recovery. Already returned frame values are not mutated; corrected file statistics are available to subsequent reads and fresh graphs. It does not force rendering of already cached output frames. READONLY remains read-only; explicit UPDATE, ENHANCE and ERASE modes retain their existing behavior.
- **selfCheckInterval** - infrequent independent verification without subpixel refinement. Agreement within frameAreaTolerance and frameDiffTolerance preserves the exact held geometry. A periodic check is due only if no independent Align or Draft lies less than this interval away in either direction, including lookahead. Scan and Repeat do not postpone it; an existing independent result for the current frame is reused. Zero disables periodic checks, but sceneFile boundaries still request verification. A static correction must favor the same pose through Repeat over the entire available contiguous window, with at least 5 observations. Outside frameAreaTolerance, a positive diff gain on every frame suffices; within that tolerance, each gain must exceed frameDiffTolerance. A worse fit or isolated outlier is insufficient. Failure of a fixed pose does not prevent independent Scan confirmation, including at a known scene boundary. Low/Medium/High defaults without sceneFile: 0/50/30; with sceneFile: 0/0/100.
- **frameDiffTolerance** (medium: 7%) - relative diff improvement threshold and statistical noise floor. Gain is `(oldDiff-newDiff)/(newDiff+frameDiffBias)`, guarded against a zero denominator. Confirmed motion and static corrections outside the geometry tolerance have the exceptions described here.
- **sceneDiffTolerance** (medium: 50%) - abrupt relative diff rise threshold for independent reacquisition after neighboring-frame confirmation; not a geometry tolerance.
- **frameDiffBias** (default 1.5) - diff offset used in relative comparisons and log-residual statistics.
- **maxDiff** (medium: 15) - exceeding this threshold warrants a diagnostic search. If no improvement is found, retain the previous geometry with its current diff; subsequent searches may be delayed by backoff. If independent alignment brings a displaced frame back into the neighboring residual range, its measured geometry may be used for that frame without replacing the stable scene anchor. This also applies to runs of deviations; a neighboring displaced frame is independently checked and its search reused. Persistent confirmed changes still follow ordinary scene/motion handling.
- **sceneAreaTolerance** (default 1%) - bounds local search through `OverlayEngine.ScanImpl`: translation radius is approximately `max(sourceWidth,sourceHeight)*sceneAreaTolerance/100*1.2`, and relative area range is `sceneAreaTolerance/100*1.2`. Used indirectly through the search cache.
- **frameAreaTolerance** (default 0.2%) - geometry tolerance independent of frameDiffTolerance, used for SelfCheck, static correction confirmation and Scan stopping. Also controls geometric agreement required between a proposed motion trajectory and independent alignment at its first strong observation and confirmation endpoint. Prevents a restricted local search walking toward a distant optimum after a cut from being treated as motion.

A validated directed trajectory may accept small positive per-frame improvements below frameDiffTolerance at its weak beginning. Every accepted geometry has been searched and evaluated on its own frame; it is not extrapolated. Lookahead remains bounded by sceneBuffer; correction can retrospectively restore the previously saved beginning of confirmed motion as described above.
- **stickLevel** (default 0) - the maximum allowable difference between *diff* values for the best overlay parameters and those that would cause the overlaid image to stick to the base clip's boundaries.
- **stickDistance** (default 1) - the maximum allowable distance between the edges of the overlaid image for the best overlay parameters and those that would cause the overlaid image to stick to the base clip's boundaries.
- **configs** (default OverlayConfig with default values) - a list of configurations as a clip. Example: `configs=OverlayConfig(subpixel=1, acceptableDiff=10) + OverlayConfig(angle1=-1, angle2=1)`. If, during auto-alignment, the first configuration yields a *diff* value less than 10 after its run, the next configuration with "heavier" parameters (rotation) will be skipped.
- **presize** (default *BilinearResize*) - the image resizing function for the initial scaling steps.
- **resize** (default *Spline36Resize* or *Spline36ResizeMT* if available) - the image resizing function for the final scaling steps.
- **rotate** (default *BilinearRotate*) - the image rotation function. Currently, the default implementation is from the AForge.NET library.
- **editor** (default false) - if *true*, the visual editor will launch when the script is loaded.
- **mode** (default "default") - the mode of working with statistics:  
  - DEFAULT - default mode
  - UPDATE - same as the previous mode, but the current frame’s *diff* is always recalculated
  - ENHANCE - refine the overlay parameters for each specific frame based on previously collected statistics, losing stabilization
  - ERASE - erase statistics (used to clear information about specific frames in conjunction with the *Trim* function)
  - READONLY - use but do not update the statistics file
  - PROCESSED - include only already processed frames
  - UNPROCESSED - include only unprocessed frames
- **colorAdjust** - color correction of clips during overlay for more accurate alignment: 0 - towards the base clip, 1 - towards the overlaid clip.
- **sceneFile** - the path to a file with scene keyframes. A boundary limits neighboring checks and requests SelfCheck on the new scene, while retaining the preceding geometry unless a change is confirmed. Scenes are not aligned independently. The file also supplies scene boundaries for color correction.
- **sceneClips** - one or more synchronized clips used to choose keyframes per channel. One clip on the base timeline with a compatible set of color planes usually suffices. Use it with `sceneFile`. For rendering, choose a lightweight clip with no extra filtering. See [color matching modes](#color-matching-modes).
- **simd** (default true) - use of the SIMD Library to improve performance in some cases.
- **debug** (default false) - display of overlay parameters, reduces performance.

#### Operating Principle
*OverlayEngine* searches for optimal overlay parameters: the coordinates of the top-left corner of the overlaid clip relative to the base clip, the rotation angle in degrees, the width and height of the overlaid image, and the crop values of the overlaid image edges for subpixel positioning.  
The *OverlayConfig* chain, provided as a clip, defines the boundaries of acceptable values and the algorithm for finding the optimal parameters. The engine processes each configuration sequentially until overlay parameters with an acceptable *diff* are found. The auto-alignment process for each configuration consists of several steps. In the first step, all possible combinations of overlay parameters are tested at a low resolution. A certain number of the best combinations, specified by the *OverlayConfig.branches* parameter, are passed to the next step. At each subsequent step, the overlay parameters are refined at a higher resolution, with the search area defined by the *correction* parameter.  
Image scaling is performed by the functions specified in the *presize* and *resize* parameters. The former is used in the preliminary auto-alignment steps, while the latter is used in the final steps when working at full resolution. For the final steps, it is recommended to use a filter with good interpolation. The scaling function must have the following signature: `Resize(clip clip, int target_width, int target_height, float src_left, float src_top, float src_width, float src_height)`. Additional parameters are allowed. This signature is used in standard AviSynth functions. It is highly recommended to use the ResampleMT plugin, which provides the same results as built-in filters but operates significantly faster due to parallel computations.

##### Visual Editor
Launched if *OverlayEngine.editor=true*.  
On the left is a frame preview. At the bottom, there is a trackbar for the number of frames and a field to input the current frame. On the right is a table displaying frames with identical overlay parameters grouped into episodes. You can switch between episodes. Below the grid is a control panel.  
*Overlay settings* - overlay parameters for the current episode.

Below is the *Frame processing* section:  
- *Align* - auto-overlay "from scratch" without considering other frames.  
- *Adjust* - correction of each scene relative to the current frame (or the first frame of the scene if the current frame is not part of the scene) considering *Distance* (X and Y deviation), *Scale* (deviation of the product of Width and Height), and *Max deviation* (deviation of the intersection area from the union area of frames).  
- *Scan* - sequential scanning mode relative to the previous frame, starting from the first frame of the scene, considering *Distance*, *Scale*, and *Max deviation*.  

Buttons:
- *Frame* - processing of the current frame (in the case of *Align*, if the scene is *Fixed*, the parameters of the entire scene will change).  
- *Single* - processing of the current frame; if the scene is *Fixed* and the overlay parameters change, the frame will be separated into a new scene.  
- *Scene* - processing of the current scene (the current row in the table).  
- *Clip* - processing of all scenes in the table.  

Modified and unsaved episodes are highlighted in yellow in the grid. The *Save* button saves changes. *Reset* discards changes and reloads the data. *Reload* reloads the characteristics for the current frame, applying them to the entire episode.  
*Separate* - isolates the frame. *Join prev* - merges with the frames of the previous episode. *Join next* - merges with the frames of the next episode. *Join to* - merges frames up to and including the specified frame.

**Hotkeys**:  
- *Ctrl + S* - save  
- *Ctrl + R* - reload  
- *D* - enable/disable difference  
- *P* - enable/disable preview  
- *Ctrl + arrow keys* - move overlay image  
- *Ctrl + add/subtract* - scale overlay image  
- *A, Z* - next/previous frame  

### OverlayRender
    OverlayRender(clip engine, clip source, clip overlay, clip sourceMask, clip overlayMask,
                  clip sourceCrop, clip overlayCrop, string sourceChromaLocation, string overlayChromaLocation,
                  clip extraClips, string preset, clip innerBounds, clip outerBounds,
                  float overlayBalanceX, float overlayBalanceY, bool fixedSource, bool IgnoreAspectRatio,
                  int overlayOrder, float stabilizationDiffTolerance, float stabilizationAreaTolerance,
                  int stabilizationLength, string overlayMode, int width, int height, string pixelType,
                  int gradient, int noise, int borderControl, float borderMaxDeviation, clip borderOffset,
                  clip srcColorBorderOffset, rectangle overColorBorderOffset, bool maskMode, float opacity,
                  float colorAdjust, int colorBuckets, float colorDither, int colorExclude,
                  int colorFramesCount, float colorFramesDiff, float colorMaxDeviation,
                  float gradientColor, int[] colorFrames, clip colorMatchTarget,
                  string adjustChannels, string matrix, string sourceMatrix, string overlayMatrix,
                  string upsize, string downsize, string chromaResize, string rotate, bool preview,
                  string sourceName, string overlayName, int legend, bool debug, bool invert,
                  string background, clip backgroundClip, int blankColor,
                  float backBalance, int backBlur, float backCoef, bool fullScreen, string edgeGradient, int bitDepth, int[] skipLayers)

The filter renders the result of combining two or more clips with specific settings.

#### Parameters
- **engine** (required) - a clip of type *OverlayEngine* that provides the overlay parameters.
- **source** (required) - the first, base clip.
- **overlay** (required) - the second clip overlaid onto the first. 
- **sourceMask** and **overlayMask** (default empty) - masks for the base and overlay. Compositing uses them like `Overlay`. Zero hides the layer, the maximum value shows it fully at `opacity = 1`, and intermediate values give partial opacity. Match the bit depth of the corresponding clip. Color matching calculations use the fully open areas of the masks.
- **sourceCrop** and **overlayCrop** (default 0) - Rect-type clips that allow accounting for cropping differences between the statistics (OverlayEngine) and the *source* and *overlay* clips. Positive values indicate cropping, negative values indicate the opposite.
- **sourceChromaLocation** and **overlayChromaLocation** - offset of UV channels relative to the luma channel. Possible values: left, center, top_left, top, bottom, bottom_left. Defaults to the frame property *_ChromaLocation*, or left if not specified. The value of *sourceChromaLocation* is used for the output clip.
- **extraClips** (default empty) - a clip composed of concatenated OverlayClip-type clips describing additional clips for overlay.
- **preset** (default not set) - presets are used for batch pre-setting of other parameters (if not explicitly specified).

| Parameter / Preset  |  FitSource  |  FitScreen  | FitScreenBlur | FitScreenMask |  FullFrame  | FullFrameBlur | FullFrameMask |  Difference  |
| ------------------- | ----------- | ----------- | ------------- | ------------- | ----------- | ------------- | ------------- | ------------ |
| FixedSource         | true        | false       | false         | false         | false       | false         | false         | true         |
| OverlayBalance      | -1          | 0           | 0             | 0             | 0           | 0             | 0             | -1           |
| InnerBounds         | 0           | 1           | 1             | 1             | 1           | 1             | 1             | 0            |
| OuterBounds         | 0           | 0           | 0             | 0             | 1           | 1             | 1             | 0            |
| Gradient            | 50          | 50          | 50            | 0             | 50          | 50            | 0             | 0            |
| EdgeGradient        | none        | none        | inside        | none          | none        | inside        | none          | none         |
| Background          | blank       | blank       | blur          | blank         | blank       | blur          | blank         | blank        |
| MaskMode            | false       | false       | false         | true          | false       | false         | true          | false        |
| OverlayMode         | blend       | blend       | blend         | blend         | blend       | blend         | blend         | difference   |
| Debug               | false       | false       | false         | false         | false       | false         | false         | true         |

- **innerBounds** (default 0) - a Rect-type clip limiting the length of gaps within the union of clips. Values from 0 to 1 are interpreted as a coefficient, while values above 1 are treated as an absolute pixel value relative to the combined area.
- **outerBounds** (default 0) - a Rect-type clip limiting the length of fields relative to the resulting clip. Values from 0 to 1 are interpreted as a coefficient, while values above 1 are treated as an absolute pixel value.
- **overlayBalanceX** (default 0) - horizontal centering of the image relative to the base clip (-1) or overlaid clip (1) in the range from -1 to 1.
- **overlayBalanceY** (default 0) - vertical centering of the image relative to the base clip (-1) or overlaid clip (1) in the range from -1 to 1.
- **fixedSource** (default false) - fixed centering of the resulting clip relative to the base clip.
- **ignoreAspectRatio** (default false) - stretch the image to full screen, ignoring the original clip's aspect ratio.
- **overlayOrder** (default 0) - the layer number for the overlaid clip. Allows overlaying the clip after additional clips.
- **stabilizationDiffTolerance** (default 200) - the allowable *diff* difference between neighboring frames during scene rendering stabilization.
- **stabilizationAreaTolerance** (default 1.5) - the allowable difference in percent between the intersection areas of neighboring frames during scene rendering stabilization.
- **stabilizationLength** (default 0, max 20) - the number of neighboring frames on each side for scene rendering stabilization. Stabilization is disabled by default. It makes sense to enable this if *innerBounds > 0* and the clips are not originally stabilized relative to each other (i.e., statistics were collected with *stabilize = false*). Enabling it will result in a slight cropping of the output frame, but the image will be stabilized. The *sceneFile* from OverlayEngine is also taken into account.
- **overlayMode** (default `blend`) - the overlay mode for the built-in *Overlay* filter. For evaluating the overlay result, it is recommended to use `difference`.
- **width** and **height** - the width and height of the output image. Defaults to the base clip’s dimensions.
- **pixelType** - the color space of the resulting clip, must match the color space type of the overlaid clips (YUV or RGB). Defaults to the base clip’s color space.
- **gradient** (default 0) - the length of a transparent gradient in pixels at the edges of the overlaid area. Makes the transition between images smoother.
- **noise** (default 0) - adds noise to the intersection boundaries to make transitions less noticeable. If greater than 0 then *gradient* applies only at the edges.
- **borderControl** (default 0) - the number of neighboring frames on both sides analyzed to determine which sides of the overlay mask should be included for the current frame, considering the *borderOffset* parameter.
- **borderMaxDeviation** (default 0.5) - the maximum deviation of the total area between the current and neighboring frames for use in a frame sequence when creating the overlay mask.
- **borderOffset** (default empty) - a Rect-type clip specifying "empty" image borders (left, top, right, bottom) that will be ignored when calculating the gradient mask.
- **srcColorBorderOffset** (default empty) - (not implemented) a Rect-type clip for determining "empty" borders of the base clip (left, top, right, bottom) that will be ignored during color correction.
- **overColorBorderOffset** (default empty) - (not implemented) a Rect-type clip for determining "empty" borders of the overlaid clip (left, top, right, bottom) that will be ignored during color correction.
- **maskMode** (default false) - if *true*, replaces all clips with a white mask.
- **opacity** (default 1) - the opacity level of the overlaid image, from 0 to 1.
- **colorAdjust** (default -1, disabled) - a float value between 0 and 1. 0 - towards the base clip’s color, 1 - towards the overlaid clip’s color, 0.5 - averaged color. With additional clips, only values -1, 0, and 1 are supported. Color correction is based on comparing histograms of the intersection area.
- **colorBuckets** (default 1024) - see *ColorMatch.length*.
- **colorDither** (default 0.95) - see *ColorMatch.dither*.
- **colorExclude** (default 0) - see *ColorMatch.exclude*.
- **colorFramesCount** (default 0) - the number of neighboring frames on both sides whose information is included in building the color correspondence map for color correction.
- **colorFramesDiff** (default 0.1) - the largest allowed change in histogram mismatch between the current frame and a neighboring frame used for color matching.
- **colorMaxDeviation** (default 0.5) - the maximum deviation of the total area between the current and neighboring frames for use in a frame sequence during color correction.
- **gradientColor** - see *ColorMatch.gradient*.
- **colorFrames** - see *ColorMatch.frames*.
- **colorMatchTarget** - used for complex color correction scenarios within the *ColorMatchChain* filter.
- **adjustChannels** (default empty) - the channels in which to adjust color. Examples: "yuv", "y", "rgb", "rg".
- **matrix** (default empty) - if specified, the YUV image is converted to RGB using the specified matrix during processing.
- **sourceMatrix** and **overlayMatrix** (default empty) - options to override the matrix for the base or overlaid clip, used in conjunction with the *matrix* parameter.
- **downsize** and **upsize** (default *Spline36Resize* or *Spline36ResizeMT* if available) - functions for downsizing and upsizing images. If only one parameter is specified, the other takes the same value.
- **chromaResize** - UV channel resampling function in the same format as *downsize* and *upsize*, defaults to the value of *downsize*.
- **rotate** (default *BilinearRotate*) - the function for rotating the overlaid image.
- **preview** - output preview.
- **sourceName** and **overlayName** - names of the main and overlay clips for the legend.
- **legend** (default disabled) - text size in pixels; enables the legend if *preview = true*.
- **debug** - output overlay parameters and preview.
- **invert** - swap the base and overlaid clips, "inverting" the overlay parameters.
- **background** (default blank) - background fill method: *blank* (solid fill), *blur* (stretched image with fill), *inpaint* (not implemented).
- **backgroundClip** (default empty) - if specified, this clip is used as the background and must have the same resolution as the resulting clip.
- **blankColor** (default `0x008080` for YUV and `0x000000` for RGB) - the color in HEX format for filling empty areas.
- **backBalance** - a float value from -1 to 1 specifying the source of the blurred background if *background* is set to *blur*. -1 - base clip, 1 - overlaid clip.
- **backBlur** (default 15) - the blur strength if *background* is set to *blur*.
- **backCoef** (default 3) - the background downscaling factor when *background* is set to *blur*.
- **fullScreen** (default false) - the background image fills the entire image area, not just the combined image area.
- **edgeGradient** (default none) - gradient at image edges. *none* - disabled, *inside* - only within the combined area, *full* - everywhere.
- **bitDepth** (default unused) - the bit depth of the output image.
- **skipLayers** (default empty) - zero-based layer indices to skip during compositing. The source is 0, the main overlay is overlayOrder + 1, and extra clips occupy the remaining positions in composition order. Skipped layers still participate in geometry calculation and background preparation.

### ColorMatch
    ColorMatch(clip, clip reference, clip sample, clip sampleMask, clip referenceMask, bool greyMask,
               float intensity, int length, float dither, string channels,
               int frameBuffer, float frameDiff, bool limitedRange,
               int exclude, float gradient, int[] frames, int seed, string plane, string cacheId)
			   
Automatic color matching using histograms. The input clip, `sample`, and `reference` must use the same color space type (YUV or RGB). The input and `sample` must have the same bit depth. The output takes the bit depth of `reference`. For the comparison, `sample` and `reference` must contain the same part of the frame. `OverlayRender` selects that shared area using the alignment. For standalone use, see [color matching without auto-alignment](#color-matching-without-auto-alignment).

#### Parameters
- **clip** (required) - the input clip whose color will be corrected.
- **reference** (required) - the reference clip with the same content as the *sample* clip.
- **sample** - the clip compared to the reference clip. If not specified, the input clip will be used without cropping.
- **sampleMask** and **referenceMask** (default empty) - masks for including only pixels with the maximum value in the specified bit depth in processing, i.e., 255, 1023, etc.
- **greyMask** (default true) - mask based only on luma or all channels (used only for YUV).
- **intensity** (default 1) - the intensity of color correction.
- **length** (default 1024, max 1000000) - the histogram length; higher values improve quality but slow performance. The actual length is limited by the bit depth (256 for 8-bit, 1024 for 10-bit, etc.).
- **dither** (default 0.95) - dithering level from 0 (disabled) to 1 (aggressive). Applied only if the actual histogram length equals the bit depth. Adds ordered noise if one source color must be split into multiple colors based on their weights.
- **channels** (default yuv or rgb) - the planes or channels to process. Any combination of y, u, v or r, g, b is allowed (e.g., y, uv, r, br).
- **frameBuffer** (default 0) - the number of neighboring frames on both sides whose information is included in building the color correspondence map.
- **frameDiff** (default 1) - the maximum mean squared deviation of color difference histograms between the sample and reference from the current frame to neighboring frames.
- **limitedRange** (default false) - TV range. Generally, there is no need to enable this even if the source clips are in TV range.
- **exclude** (default 0, max 100) - The minimum number of pixels of a single color used in color correction. Helps avoid random outliers. Not applied in dithering mode.
- **gradient** (default 0, max 1000000) - if greater than zero, activates gradient color correction mode, where four histograms are generated per frame, emphasizing different corners of the image. This allows uneven color correction across the image. Suitable primarily for clips with different original mastering. Higher values increase the effect.
- **frames** (default empty) - сalculate an averaged LUT based on specified frames instead of the current frame and apply it to all frames of the input clip.
- **seed** (default is constant) - seed for dithering if the filter is used multiple times for rendering a single frame. Typically, there is no need to change it.
- **plane** and **cacheId** - used internally by *OverlayRender*.

### ColorMatchChain
    ColorMatchChain(clip, clip reference, string sampleSpace, string referenceSpace, clip chain,
                    string preset, clip sample, clip sampleMask, clip referenceMask, bool greyMask,
                    clip engine, clip sourceCrop, clip overlayCrop, bool invert, int iterations,
                    string space, string format, string resize, int length, float dither,
                    float gradient, int frameBuffer, float frameDiff, float frameMaxDeviation,
                    int exclude, int[] frames, bool matrixConversionHQ,
                    string inputChromaLocation, string outputChromaLocation)
					
Multi-step automatic color correction with support for statistics from *OverlayEngine*. Allows flexible color correction of clips before combining them via *OverlayRender*.  
For example, for YUV clips, first convert their color space to RGB HDR, correct the color, then convert to YUV HDR and correct the color again.  
Color space conversions can be performed using built-in AviSynth filters or z.lib. The latter can be used for SDR 709 to HDR 2020 conversions and vice versa.  
The transformation chain is defined using concatenated *ColorMatchStep* filters (see below). Built-in presets generate a ready-made chain.

#### Parameters
- **clip** (required) - the input clip whose color will be corrected.
- **reference** (required) - the reference clip. If the *engine* parameter is not specified, it must have the same content as the *sample* clip; otherwise, it must match the content in *OverlayEngine*.
- **sampleSpace** and **referenceSpace** (required) - the color spaces (matrices) of the source and reference, respectively, in z.lib or AviSynth terms, e.g., *2020ncl:st2084:2020:f* or *PC.2020*.
- **chain** (required) - concatenated *ColorMatchStep*-type clips defining the transformation chain.
- **preset** - preset for the filter’s main parameters to perform common transformation types:  
  - *HdrConversion* - single-step conversion of SDR 709 to HDR PQ 2020 or vice versa, depending on the input clips’ bit depth, with intermediate conversion to RGB 32-bit.  
  - *HdrConversionHQ* - two-step conversion of SDR 709 to HDR PQ 2020 or vice versa, depending on the input clips’ bit depth, with intermediate conversion to RGB 32-bit, then YUV 32-bit.  
  - *RgbYuv32* - two-step conversion of clips in any color space to RGB 32-bit, then YUV 32-bit.  
  - *YuvRgb32* - two-step conversion of clips in any color space to YUV 32-bit, then RGB 32-bit.  
  - *RgbYuv10* - two-step conversion of clips in any color space to RGB 10-bit, then YUV 10-bit.  
  - *YuvRgb10* - two-step conversion of clips in any color space to YUV 10-bit, then RGB 10-bit.
- **sample** - the clip compared to the reference clip. If not specified, the input clip will be used without cropping. When using *engine*, it must be the same clip used to collect statistics as the base.
- **sampleMask** and **referenceMask** (default empty) - masks for including only pixels with the maximum value in the specified bit depth in processing, i.e., 255, 1023, etc.
- **greyMask** (default true) - mask based only on luma or all channels (used only for YUV).
- **engine** - an *OverlayEngine*-type clip where the overlaid clip corresponds to the *reference* clip. For inversion, use *invert=true*.
- **sourceCrop** and **overlayCrop** - see *OverlayRender.sourceCrop* and *OverlayRender.overlayCrop*.
- **iterations** (default 1) - the number of chain transformation repetitions. Higher values may yield better results but reduce performance.
- **space** - the resulting clip’s color space, e.g., *2020ncl:st2084:2020:f* or *PC.2020*. Defaults to the last color space in the transformation chain.
- **format** - the resulting clip’s format, e.g., *YUV420P10*. Defaults to the last format in the transformation chain.
- **resize** (default BilinearResize) - the filter for resizing images when using the *engine* parameter; high quality is not required. If specified, it is also used for UV channel resampling, otherwise spline16 is used.
- **length** (default 1024) - see *ColorMatch.length*.
- **dither** (default 0.95) - see *ColorMatch.dither*.
- **gradient** (default 0) - see *ColorMatch.gradient*.
- **frameBuffer** (default 0) - see *ColorMatch.frameBuffer*.
- **frameDiff** (default 1) - see *ColorMatch.frameDiff*.
- **frameMaxDeviation** (default 0.5) - see *OverlayRender.colorMaxDeviation*.
- **exclude** (default 0) - see *ColorMatch.exclude*.
- **frames** - see *ColorMatch.frames*.
- **matrixConversionHQ** (default false) - high-quality color matrix conversion in YUV space with conversion to 32-bit.
- **inputChromaLocation** and **outputChromaLocation** - offset of UV channels relative to the luma channel for input and output clips. Possible values: left, center, top_left, top, bottom, bottom_left. Defaults to the frame property *_ChromaLocation*, or left if not specified.

### ColorMatchStep
    ColorMatchStep(string sample, string reference, string space, float intensity, clip merge,
                   float weight, float chromaWeight, string channels, int length, float dither,
                   float gradient, int frameBuffer, float frameDiff, int exclude, bool debug)
				   
A helper filter for defining the transformation chain within *ColorMatchChain*.

#### Parameters
- **sample** - the target format of the corrected clip, e.g., YV12.
- **reference** - the target format of the reference clip.
- **space** - the target color space in z.lib format or AviSynth matrix.
- **intensity** - overrides *ColorMatchChain.intensity*.
- **merge** - a child *ColorMatchStep*. If specified, the conversion result will be blended with weights from the *weight* and *chromaWeight* parameters.
- **channels** - see *ColorMatch.channels*.
- **length** - overrides *ColorMatchChain.length*.
- **dither** - overrides *ColorMatchChain.dither*.
- **gradient** - overrides *ColorMatchChain.gradient*.
- **frameBuffer** - overrides *ColorMatchChain.frameBuffer*.
- **frameDiff** - overrides *ColorMatchChain.frameDiff*.
- **exclude** - overrides *ColorMatchChain.exclude*.

### ComplexityOverlay
    ComplexityOverlay(clip source, clip overlay, string channels, int steps, float preference,
                      bool mask, float smooth, bool invert, int threads, bool debug)

An independent filter for combining the most complex sections of two clips. Suitable for combining two low-quality sources. Clips must have identical framing, color, resolution, and color spaces.

#### Parameters
- **source** and **overlay** - input clips.
- **channels** (default yuv or rgb) - the planes or channels to process. Any combination of y, u, v or r, g, b is allowed (e.g., y, uv, r, br).
- **steps** (default 1) - the number of steps for forming the overlay mask.
- **preference** (default 0) - if greater than zero, the second clip is preferred; otherwise, the first clip is preferred. Recommended range: -1 to 1.
- **mask** (default false) - output the overlay mask instead of the combination.
- **smooth** (default 0) - blur the overlay mask to reduce sharpness.
- **invert** (default false) - invert the mask, i.e., prefer the least complex image sections.
- **threads** (.NET default) - the maximum number of threads.

### ComplexityOverlayMany
    ComplexityOverlayMany(clip source, clip[] overlays, string channels, int steps, bool invert, int threads, bool debug)
	
Similar to *ComplexityOverlay*, but allows combining an arbitrary number of clips.

### OverlayCompare
    OverlayCompare(clip engine, clip source, clip overlay, string sourceText, string overlayText, int sourceColor,
                   int overlayColor, int borderSize, float opacity, int width, int height, bool debug)
				   
A filter for visualizing the combination of two clips.

#### Parameters
- **engine** (required) - an *OverlayEngine* clip.
- **source** (required) - the first, base clip.
- **overlay** (required) - the second, overlaid clip.
- **sourceText** (default "Source") - the name of the source clip.
- **overlayText** (default "Source") - the name of the overlay clip.
- **sourceColor** (default 0x0000FF) - the border color of the source clip.
- **overlayColor** (default 0x00FF00) - the border color of the overlay clip.
- **borderSize** (default 2) - the border size.
- **opacity** (default 0.51) - the opacity of the overlay clip.
- **width** (source clip width by default) - the output width.
- **height** (source clip height by default) - the output height.
- **debug** (default false) - print alignment settings.

### StaticOverlayRender
    StaticOverlayRender(clip source, clip overlay, float x, float y, float angle, float overlayWidth, float overlayHeight,
                        string warpPoints, float diff, clip sourceMask, clip overlayMask, clip sourceCrop, clip overlayCrop,
                        string sourceChromaLocation, string overlayChromaLocation, clip extraClips, string preset,
                        clip innerBounds, clip outerBounds, float overlayBalanceX, float overlayBalanceY, bool fixedSource, bool ignoreAspectRatio,
                        string overlayMode, int width, int height, string pixelType, int gradient, int noise, clip borderOffset,
                        clip srcColorBorderOffset, clip overColorBorderOffset, bool maskMode, float opacity,
                        float colorAdjust, int colorBuckets, float colorDither, int colorExclude, int colorFramesCount,
                        float colorFramesDiff, string adjustChannels, float gradientColor, int[] colorFrames, clip colorMatchTarget,
                        string matrix, string sourceMatrix, string overlayMatrix, string upsize, string downsize,
                        string chromaResize, string rotate, bool preview, string sourceName, string overlayName, int legend,
                        bool debug, bool invert, string background,
                        clip backgroundClip, int blankColor, float backBalance, int backBlur, float backCoef,
                        bool fullScreen, string edgeGradient, int bitDepth, int[] skipLayers)

Similar to *OverlayRender*, but without *OverlayEngine*; the clip overlay parameters are specified manually.

### CustomOverlayRender
    CustomOverlayRender(clip engine, clip source, clip overlay, string function, int width, int height, bool debug)
	
A filter that allows visualizing the overlay result using a user-defined function with parameters `clip engine, clip source, clip overlay, int x, int y, float angle, int overlayWidth, int overlayHeight, float diff)`.

#### Parameters
- **engine** (required) - an *OverlayEngine* clip.
- **source** (required) - the first, base clip.
- **overlay** (required) - the second, overlaid clip.
- **function** (required) - the name of the user function. The function must have the following parameters:
- **width** (source clip width by default) - the output clip width.
- **height** (source clip height by default) - the output clip height.
- **debug** (default false) - debug mode.

### OverlayClip

    OverlayClip(clip engine, clip clip, clip mask, clip crop, float opacity,
                string chromaLocation, string matrix, bool minor, int color,
                string name, bool debug, float cropStabilization)

Pairs an additional source with its `OverlayEngine` for `extraClips` in `OverlayRender`. You can supply a mask and opacity, and set `minor = true` to keep the layer from affecting the overall framing.

### Rect
    Rect(float left, float top, float right, float bottom, bool debug)

A helper filter that allows specifying parameters for the left, top, right, and bottom parts of the image, respectively. If only *left* is specified, its value is applied to all. If *left* and *top* are specified, *right* and *bottom* will equal them, respectively.

### ColorRangeMask
    ColorRangeMask(clip, int low, int high, bool greyMask)
A support filter that provides a mask clip based on a color range: white if the pixel value is between the *low* and *high* arguments. For YUV clips, only the luma channel is used. For RGB clips, all channels are processed independently. The output is a clip in the same color space. Limited range is not supported.

#### Parameters
- **input** (required) - the input clip.
- **low** (default 0) - the lower bound of the color range.
- **high** (default 0) - the higher bound of the color range.
- **greyMask** (default true) - mask based only on luma or all channels.

### BilinearRotate
    BilinearRotate(clip, float)
A support filter for rotation by angle with bilinear interpolation.

#### Parameters
- **input** (required) - the input clip.
- **angle** (required) - the rotation angle.

### OverlayMask
    OverlayMask(clip template, int width, int height,
                int left, int top, int right, int bottom,
                bool noise, bool gradient, int seed)
A support filter that provides a mask clip for overlay with a gradient or noise at the borders.

#### Parameters
- **template** (default empty) - if specified, the width, height, and color space will be taken from the template clip for the output.
- **width** - the output clip width if *template* is not specified.
- **height** - the output clip height if *template* is not specified.
- **left**, **top**, **right**, **bottom** - the border size.
- **noise** - noise generation on borders.
- **gradient** - gradient borders.
- **seed** - seed for noise generation.

### ExtractScenes
	ExtractScenes(string statFile, string sceneFile, int sceneMinLength, float maxDiffIncrease)
A filter to extract and save scene keyframes to a text file based on the statistics file of aligning the target clip to the *target.Trim(1,0)* clip.

#### Parameters
- **statFile** - the statistics file path.
- **sceneFile** - the scene file path.
- **sceneMinLength** (default 10) - the minimum scene length.
- **maxDiffIncrease** (default 15) - the scene detection *diff* value.

## User Functions
In addition to the filters listed above, user functions are defined in the *OverlayUtils.avsi* file.  
They are intended to simplify the process of synchronizing two clips and preparing sources for auto-alignment.

### aoShift
    aoShift(clip clp, int pivot, int length)
Shifts frames starting from the *pivot* frame number, removing previous frames or inserting blank ones depending on the direction.  
Positive *length* value - shift right with blank frames inserted before *pivot*.  
Negative *length* value - shift left with frames removed before *pivot*.

### aoDelay
    aoDelay(clip clp, int length)
A common case of *aoShift* for inserting or removing frames at the beginning of the clip.  
Positive *length* value - the number of blank frames to insert.  
Negative *length* value - the number of frames to remove.

### aoDelete
    aoDelete(clip clp, int start, int end)
Deletes a sequence of frames from *start* to *end* inclusive.

### aoReplace
    aoReplace(clip clp, clip replace, int start, int "end")
Replaces a sequence of frames with a similar one from another (synchronized) clip.  
The *end* parameter defaults to *start*, convenient for replacing a single frame.  
An explicitly specified zero in *end* is replaced with the last frame.

### aoOverwrite
    aoOverwrite(clip clp, clip scene, int frame)
Inserts another clip *scene* starting from the *frame* in the current clip with overwriting.

### aoInsert
    aoInsert(clip clp, clip insert, int start, int "end")
Inserts a segment from another clip without overwriting, starting at position *start* in both clips, ending at *end* in the inserted clip.  
The *end* parameter defaults to *start* (inserting a single frame).  
An explicitly specified zero in *end* is replaced with the last frame.

### aoTransition
    aoTransition(clip prev, clip next, int transitionStart, int transitionEnd,
	             int "reverseTransitionStart", int "reverseTransitionEnd")
Smooth transition between synchronized clips.  
- *transitionStart* - the starting frame of the transition, inclusive.  
- Positive *transitionEnd* value - the last frame of the transition, inclusive.  
- Negative *transitionEnd* value - the transition duration in frames, inclusive.  
- *reverseTransitionStart* - the starting frame of the reverse transition; by default, there is no reverse transition.  
- *reverseTransitionEnd* - the last frame or duration of the reverse transition; by default, it equals the forward transition duration.

### aoTransitionScene
    aoTransitionScene(clip prev, clip next, int start, int end, int "length")
Smooth transition of a specified *length* between synchronized clips from *start* to *end* to replace a segment in the source clip, a specific case of *aoTransition*.

### aoBorders
    aoBorders(clip clp, int left, int "top", int "right", int "bottom", float "recover", bool "gradient",
	          int "refLength", int "segments", float "blur", float "dither")
Corrects color levels near frame borders using the *ColorMatch* filter.  
- *left*, *top*, *right*, *bottom* - determine how many pixels from the borders to process.  
- *right* and *bottom* default to *left* and *top*, respectively.  
- *refLength* (default 1) - sets the width/height of the area immediately adjacent to the corrected area to be used as a color reference.  
- *segments* (default 1) - allows splitting borders into segments and processing each separately with smooth transitions to avoid color correction errors over a larger frame area, especially if the frame contains many objects.  
- *blur* (default 0, max 1.5) - blurs pixels closest to the borders to reduce noise.  
- *dither* - the dithering level for the *ColorMatch* filter.
- *top* defaults to *left*.
- *recover* (default 0) - first blend the damaged border with the stretched adjacent reference area; 0 disables replacement, 1 fully replaces it.
- *gradient* (default false) - enable gradient color matching in ColorMatch.

### aoInvertBorders
    aoInvertBorders(clip clp, int left, int top, int "right", int "bottom")
Inverts colors at frame borders, suitable for creating masks.  
In a YUV clip, only luma is processed.  
*right* and *bottom* default to *left* and *top*, respectively.

### aoInterpolate
    aoInterpolate(clip clp, int length, int "start", int "end", int "removeGrain")
Interpolates a sequence of clip frames from *start* to *end* inclusive, reducing or increasing their number using the *MVTools* plugin.

### aoInterpolateScene
    aoInterpolateScene(clip clp, int inStart, int inEnd, int outStart, int outEnd, int "removeGrain")
Interpolates a sequence of clip frames from *inStart* to *inEnd* inclusive, overwriting the result onto frames from *outStart* to *outEnd* using the *MVTools* plugin.

### aoInterpolateOne
    aoInterpolateOne(clip clp, int frame, bool "insert", int "removeGrain")
Inserts (by default) or replaces a single frame interpolated from neighboring frames using the *MVTools* plugin.

### aoDebug
    aoDebug(clip clp)
A debugging function for other package functions.  
For the *aoReplace* function, all frames except the replaced ones will be removed.

### aoExpand
    aoExpand(clip mask, int pixels, string mode, float "blur")
	
Expands the black mask (*mode=darken*) or white mask (*mode=lighten*).

## Changelog

### 18.12.2026 v0.8.0
1. Fixed occasional crashes when using color correction.
2. Improved overall stability and performance.
3. *OverlayEngine*: improved the algorithm for predicting overlay parameters over time; adjusted the default values of some parameters.
4. *OverlayEngine*: added the *selfCheckInterval* parameter for periodic validation of overlay parameters.
5. *OverlayEngine*: Scan onset and stop detection are independent of shakeBuffer.
6. *OverlayEngine*: correction controls saved-statistics corrections; the old algorithms and their parameters have been removed.
7. *OverlayRender*: enabled the *minor* parameter in *OverlayClip*, allowing the clip to be ignored when composing the merged frame.
8. *OverlayRender*: fixed issues in RGB mode.
9. *OverlayRender*: added backCoef and skipLayers.

### 23.11.2025 v0.7.12
1. *OverlayEngine*: updated editor UI: tabs, preview scaling, configuration property overrides.
2. *OverlayRender*: new parameter *ignoreAspectRatio* to stretch the image to full screen, ignoring the original aspect ratio.
3. *OverlayRender*: fixed color correction when using multiple masks.

### 12.05.2025 v0.7.11
1. *OverlayRender* and *ColorMatchChain*: fixed performance degradation when using *colorAdjust* in simple mode.

### 11.05.2025 v0.7.10
1. *ComplexityOverlay* and *ComplexityOverlayMany*: the I420 and YV12 color spaces can now be used simultaneously.
2. *OverlayRender*: fixed interaction with *OverlayEngine* in *PROCESSED* and *UNPROCESSED* modes.
3. *OverlayRender*: new parameters *legend*, *sourceName*, *overlayName*, and *OverlayClip.name* for displaying a legend in preview mode.
4. *OverlayRender*: fixed support for the *overlayBalanceX* and *overlayBalanceY* parameters.

### 07.05.2025 v0.7.9
1. *OverlayEngine*: improved auto-alignment in subpixel mode.
2. *OverlayEngine*: fixed auto-alignment issues when the resolution difference between clips exceeds twofold.
3. *OverlayEngine*: for improved performance, mask resizing uses the filter specified in the *presize* parameter or its multithreaded equivalent if set.
4. *OverlayRender*: due to unstable performance, the internal filter *CombinePlanesMT* is no longer used by default. It can be enabled by setting the environment (script) variable *AO_MT_RENDER = true*.
5. Fixed support for interleaved color spaces.

### 05.03.2025 v0.7.8
1. *OverlayEngine*: new parameter *sceneClips*, which, when paired with the *sceneFile* parameter, enables automatic selection of keyframes in a scene for more accurate color correction.
2. *ColorMatchChain*: added control over the output clip's _ColorRange property.
3. *ColorMatch* and *ColorMatchChain*: The *frame* parameter has been renamed to *frames* and now supports specifying *multiple* frames, based on which an averaged LUT will be applied to the entire output clip.
4. The *bufferedExtrapolation* parameter has been removed from all filters where it was present due to its unpredictable results.
5. *OverlayRender*: new parameter *colorFrames* - the same as *ColorMatch.frames*.
6. *OverlayRender*: new internal filter *CombinePlanesMT* - a multithreaded equivalent of the system *CombinePlanes*. It does not require explicit use and is used within *OverlayRender* to improve performance.

### 21.04.2025 v0.7.7
1. *OverlayEngine*: Fixed auto-alignment when source resolutions differ significantly.
2. The *exclude* parameter for color correction is now an integer, specifying the minimum number of pixels of a single color instead of their proportion in the entire image, as its operation should not depend on resolution.

### 17.04.2025 v0.7.6
1. *ComplexityOverlay* and *ComplexityOverlayMany* bugfixes.

### 16.04.2025 v0.7.5
1. *OverlayEngine*: improved auto-alignment in subpixel mode.
2. *OverlayRender*: added *chromaResize* parameter for explicit selection of UV channel resampling algorithm, defaults to the value of the *downsize* parameter.
3. *OverlayRender*: added *sourceChromaLocation*, *overlayChromaLocation*, and *OverlayClip*.*chromaLocation* parameters for explicit specification of UV channel offset relative to the luma channel. Valid values: left, center, top_left, top, bottom_left, bottom. Defaults to the frame property *_ChromaLocation*, or left if not specified.
4. *ColorMatchChain*: added *inputChromaLocation* and *outputChromaLocation* parameters for explicit specification of UV channel offset relative to the luma channel. Defaults to the frame property *_ChromaLocation*, or left if not specified.
5. *ColorMatchChain*: UV channel resampling now uses the same algorithm specified in the *resize* parameter, or spline16 by default.
6. Filters now propagate input clip frame properties whenever possible.
7. Updated version of the AvsFilterNet library.

### 06.04.2025 v0.7.4
1. *ColorMatchChain*: improved color extrapolation.
2. *OverlayEngine*: fixed prediction when *sceneFile* is present.
3. *OverlayEngine*: fixed the functionality of the *colorAdjust* parameter in certain cases.

### 04.04.2025 v0.7.3
1. *OverlayEngine*: increased default values for the *frameDiffTolerance* parameter.  
2. *OverlayEngine*: improved scene stabilization.
3. *OverlayRender*: fixed color correction stabilization when using the *colorFramesCount* parameter.  
4. *OverlayRender*: the *noise* parameter has been made integer-based again and is now applied within the frame instead of *gradient* when specified, while *gradient* in this case is applied only to the edges.  
5. *OverlayRender*: fixed gradient overlay on frame edges.  
6. *OverlayRender*: improved support for certain color spaces.  
7. *OverlayRender*: fixed functionality of the *overlayCrop* parameter.  
8. *OverlayRender*: fixed handling of masks.  
9. *ColorMatch**: improved performance when using the *frameBuffer* parameter.

### 25.03.2025 v0.7.2
1. *OverlayEngine*: scan prediction fix.
2. Overall performance increased.

### 24.03.2025 v0.7.1
1. *OverlayEngine*: fixed bugs in auto-alignment and prediction

### 15.03.2025 v0.7.0
1. All functions of the *ColorAdjust* filter have been moved to the *ColorMatch* filter. The *ColorAdjust* filter has been discontinued.
2. *OverlayEngine*: new prediction and stabilization algorithm with presets.
3. *OverlayRender*: new overlay algorithm using the helper *LayerMask* filter.
4. *OverlayRender*: parameters *StabilizationDiffTolerance*, *StabilizationAreaTolerance*, *StabilizationLength* for image stabilization.
5. *OverlayConfig*: presets.
6. *OverlayConfig*: additional image rotation parameters.
7. *ComplexityOverlay* and *ComplexityOverlayMany* - HDR support and overlay mask inversion parameters.
8. Significantly improved performance in most filters.
9. New *ColorMatchChain* and *ColorMatchStep* filters for multi-step color correction.
10. *OverlayRender*: parameters for correcting clip cropping after applying *OverlayEngine*.
11. *OverlayEditor*: UI improvements, accounting for the latest filter changes.
12. The *simd.dll* library has been discontinued and is now embedded in *AutoOverlayNative.dll*.
13. Support for RGBP and 32-bit HDR in most filters.
