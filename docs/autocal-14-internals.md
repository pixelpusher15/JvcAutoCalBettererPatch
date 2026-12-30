# How JVC AutoCal 14 v2.0 calibrates an NZ500 (and where it falls short)

What we learned on Dec 18–19, 2026 by reading AutoCal 14 v2.0's code (decompiled IL, stock `Projector Calibration Software 14.exe`) and by measuring a DLA-NZ500 (serial `0000-500`, about 570 laser hours) with an i1 Display Pro, the NZ500 Laser 100 CCSS, CIE 1931, through this patch's ArgyllCMS bridge and through HCFR 4.3 over HDMI. Run-by-run notes and raw data: [testing/nz500-before-after.md](../testing/nz500-before-after.md) and `testing/data/`.

**Updated Dec 22, 2026** with tests that read and wrote the projector's working memory directly: [testing/nz500-corrections.md](../testing/nz500-corrections.md). Section 3 was rewritten, because its first explanation (register 384 and "CTC") was wrong.

Method names below are AutoCal's (namespace `AppCtrl`). "Confirmed" means seen in the code and in measurements; "inferred" means it fits the evidence but isn't proven.

## 1. The calibration sequence (NZ500/NZ700: `doCalib.DoCalib_SCORPIO`)

1. **Bypass on** (`AppControl.setBypass`).
2. **Log before calibration:** a 15-patch sweep (`logCalib_leo3`).
3. **Gamma calibration:** each channel alone at 33 levels (`gammaCalib_leo3`), then `makeP1Data` builds the gamma tables and "Send gamma data to projector" (`writeEachLutToSAX`) uploads them.
4. **Colour calibration:** red, green and blue at pattern level 224 of 255 (`colorMeasureLevel` in `init.xml`), repeated at **4 forced laser-current steps** ("Change LD Current"). For each step: `makeM2Data`, `readMatrixFromSAX` (the target), `makeM0Data`, upload.
5. **Log after calibration:** the same 15-patch sweep, after a 60 s settle. This is what the **Calibration Results** screen shows.
6. **Bypass off** (`resetBypass`), after the closing sweep.
7. **SAVE** (`resultCalib.doSave_LEO3`) writes the gamma tables and matrices to the projector's flash (`writeEachP1ToSPIROM_4K` and friends) and saves `.cbd` (to the backup folder) and `.clog` (to `%AppData%\JVCKENWOOD\Projector Calibration Software 14`). Without SAVE the results only live in the projector's working memory.

AutoCal's Settings choose what runs (`init.xml`: `swGamma`, `swColor`): **Gamma + Color**, **Gamma**, **Color** (skips step 3; about 19 min instead of 41), **Log only** (skips 3 and 4 and, as measured, the bypass too). **Gamma Step** picks the gamma levels (`gammaCalibType`): Speed 9, Normal 20, Quality 33.

The meter is read at exactly four call sites (`AppControl.getValue`), one per stage: log before, gamma, colour, log after.

## 2. What it measures with

- **The projector's internal pattern generator, not HDMI.** Patterns are set with `setSaxPatternLevel_leo3(R, G, B)` in 12-bit levels; the colour stage uses `showTestPatternCMSControl`. The NZ500/NZ700 10% window is a mask set in projector registers (this patch unlocks it).
- **The closing sweep's 15 patches:** red, green, blue, cyan, magenta, yellow, black, then grey at 512, 1024 … 4095 of 4095 (12.5% steps).
- **Internal patterns and HDMI measure the same** (confirmed): in one projector state, an AutoCal Log-only sweep and HCFR over HDMI agreed to about 0.0005 in xy and 1% in luminance on every primary, secondary, white and grey (run X1).

## 3. Why AutoCal's result screen isn't the final picture

**The color stage leaves the projector in a different state for a while.** After it, dark greys read brighter against white than they do later. 12.5% grey as a share of white (ideal at gamma 2.4: 0.68%):

| | Before | Closing sweep | Later |
|---|---|---|---|
| Color-only, Dec 19 | 0.636% | 0.798% | 0.619% (4 min) |
| Color-only, Dec 22 | 0.640% | 0.777% | 0.651% (4 min), 0.615% (35 min, after SAVE) |

So a Gamma + Color or Color calibration's closing sweep, which the result screen shows, reads 12-25% grey 10-25% too bright. Gamma-only calibrations don't have this. What clears it isn't known: time, SAVE and leaving the screen all happened together. The forced laser level (`changeLDCurrentStep_scorpio(4, true)`) is the main suspect. It hasn't been tested on its own.

**After the closing sweep the projector is back on its stored gamma** (Dec 23, Speed, Reflect to All). AutoCal measures the sweep, then sends `TestSignalBackColor`, `setTestpatternOff`, `setTestpattern_sstp(0)` and `setDynamic_OFF(false)`. From then until SAVE, the picture uses the gamma stored in the slot, not the one just made:

| | White y | White, nits | 12.5% as a share of white |
|---|---|---|---|
| Before the calibration (stored gamma) | 0.3360 | 154.3 | 0.84% |
| Closing sweep (new gamma) | 0.3303 | 148.8 | 0.53% |
| 34 s later | 0.3396 | 158.0 | 0.84% |
| After leaving without SAVE (stored gamma) | 0.3367 | 154.2 | 0.85% |

Which of the four commands does it hasn't been tested. `resetBypass` and `resetDDR` don't: AutoCal sends them again at the very end, and gamma sent after the four commands stayed. With Individual the stored gamma is usually the last calibration, so this is easy to miss. The patch sends the new gamma again before it measures.

### 3a. One model for every grey

Eight sweeps of 1-90% grey with six different sets of gamma tables, over 7 hours (Dec 22), all fit this, for red, green and blue each:

    light = panel(table(share x decode(signal)))

- **`panel`** is the panel's own light against drive. It stayed the same to 1-3% across calibrations, tables and colors, and is close to a power law (slope 2.4-2.5 from 3% to 14% drive).
- **`decode`** is `signal ^ 2.4` only above about 3.4% grey. **Below that it's a straight line, 0.0092 x signal** (fits gave 0.0090 to 0.0098). So 1% grey asks for almost 6 times the light that 2.4 gamma says, 2% for twice as much, 3% for a quarter more. AutoCal's tables don't account for it. Only gamma 2.4 was measured.
- With plain 2.4 decoding the same fit is off by 7 times as much (chi-square 2613 against 349, for 423 values).
- Fitted to 8 greys of one sweep, it predicted later sweeps with other tables to 1-2% above 5% grey, and to 10-16% from 1.5% to 4%.
- The meter (i1 Display Pro) reads in steps of about 0.0015 nits near black. 1% grey is 0.002 nits, so it can't be measured, only worked out.

**Register 384 is not it.** `setBypass()` / `resetBypass()` set register 384 to 1 / 0. At 6500K, setting it either way, with or without `reloadCMSData` (command MG1), changed nothing a meter can see (Dec 22). What it does at other Color Temps isn't known. The earlier version of this section called it a color-temperature correction and listed its "contents". Those numbers were really the state above plus the Color Temp preset, so don't use them.

**The Color Temp preset is per-channel gains**, the same at every level (7500K against 6500K: about R 0.83, G 0.91, B 1.02).

## 4. The target

- The target AutoCal reads from the projector (`dataM1`, 9 signed values / 8192) is **diagonal**. For Natural / BT.709 / 6500K: **0.95032, 1.00000, 1.08887** (raw `1E69 2000 22D8`), the XYZ of **D65** (x 0.3127, y 0.3290) at the projector's resolution. It carries **no primaries** (confirmed with a diagnostic logging build, run W3).
- The gamut comes from the colour profile's own stage, which AutoCal doesn't measure: per channel, a 4096-entry curve (`l2ip…`) and a **17×17×17 table** (`l2pro…`, 4913 entries). **Create Profile** (`createProfile` → `AppControl.makeColorProfile`) builds them from the primaries, white and gamma you enter, with textbook maths (the only constants are 0 and 1: no hidden offsets). The `.prof` file format is scrambled.
- A Custom profile can only be selected in the User picture modes; Natural refuses it.
- `init.xml`'s `matrixOfCalc` multiplies straight into AutoCal's colour matrix (identity by default; it would apply to every projector and mode). `matrixOfSensor` is the Reference Meter Emulating correction applied to meter readings.

## 5. What it computes and uploads

- **Gamma tables (P1):** `p1Red`, `p1Green`, `p1Blue`, 4096 entries each, **16-bit panel drive** (0–65535). For each entry, `makeP1Data` splines that channel's 33 readings (dark level subtracted when `offsetDarkLevel` is on), normalises to the channel's own maximum, and stores the lowest drive that reaches the entry's target.
- **The table index is linear light** (`initTargetLUT_ZEUS`): entries 0–2048 are L = i / 262144 (the darkest 0–0.78%, fine steps); entries 2049–4095 are L = ((i − 2111)·32 + 2048) / 65536 (0.1–100%, steps of 0.05%). The two segments agree where they overlap. The 2.4 gamma itself is applied upstream by the profile, so one calibration serves every gamma setting and HDR, and so do the corrections (not measured in HDR). With a 2.4 gamma, HCFR's 10% / 20% / 30% / 50% greys sit at entries ≈ 1040 / 2090 / 2161 / 2434.
- **Colour matrices (M2):** one 3×3 per laser-current step (signed / 4096), M2 = inverse of the native primaries measured at that step (normalised to their summed luminance), times `matrixOfCalc`. **M0** combines M1 and M2.
- **The native white moves a lot with laser current** (blue laser plus yellow phosphor): from x 0.344, y 0.432 at the dimmest step to 0.324, 0.389 at the brightest (run W3). **The projector blends them** (confirmed Dec 22): the M2 in use, read from its registers at LD Power 100, is an exact straight-line extension of the first two stored ones: `M2(1) + 0.735 x (M2(1) - M2(2))`, within 1 count of 4096 on all nine values. AutoCal never measures that blend. Which two levels are in use, and how much of each, can be read back: the right pair fits the matrix in use to 0.7 counts of 4096, any other misses by 150 or more.
- **Where the four laser levels are** (read back from the NZ500 at five LD Powers, Dec 27). AutoCal measures color at laser currents of 2.5, 2.0, 1.5 and 1.0 A. Laser current is 1.5 A + 0.015 x LD Power (AutoCal's own formula for the NZ800/NZ900, and it fits the NZ500), which puts them at LD Power **67, 33, 0 and -33**:

  | LD Power | 2.5 A (67) | 2.0 A (33) | 1.5 A (0) | 1.0 A (-33) |
  |---|---|---|---|---|
  | 100 | 1.73 | -0.73 | | |
  | 60 | 0.80 | 0.20 | | |
  | 40 | 0.20 | 0.80 | | |
  | 15 | | 0.47 | 0.53 | |
  | 0 | | | 1.00 | |

  - The projector blends in a straight line between them. There are no ranges and no switching points.
  - At 100 a straight line would give 2.0 and -1.0, but it stops at 1.73 and -0.73. Where between 67 and 100 it stops isn't known.
  - **LD Power never uses the lowest level.** LD Power 0 isn't laser off: it still gives about 40% of the light at 100 (59 of 150 nits). AutoCal picks the lowest slot for any current below 1.5 A (`setM2BankNo_LEO3`), so it is most likely there for Dynamic Control dimming the laser. Not checked. AutoCal itself goes there in every calibration: its color stage forces the laser to 1.0 A for about a minute and measures white, red, green and blue (raw white 60 nits on Dec 27, against 98 at the LD Power 0 level).
  - AutoCal's white is right at the levels it measures (0.3 dE ITP off at LD Power 0), but red and green aren't: 2.9 and 2.1 off there.
- **Holding the laser at another current** (command ZAL, `setForceAllLDCurrent` and `getForceAllLDCurrent`): AutoCal sends 72.92 x (A - 2.5) + 182 as 4 hex digits, so 73 for 1.0 A and 160 for 2.2 A. It reads back up to 2 lower. LD Power still reads the same while the laser is held. In the color stage AutoCal measures the bare panel at each current and stores a matrix for it. It never puts that matrix in use, so nothing in AutoCal shows whether the projector switches to it while the laser is held. The way out is always the same: 2.2 A, 10 seconds, reload the stored colors (`reloadCMSData`), then LD Power again, which releases it even when the number hasn't changed. "Below 0" in the patch goes in with 1.0 A and a reload, reads back which matrix is in use, and skips the level if it isn't the lowest one. On the NZ500 it is, exactly (Dec 27). Writing the matrix into the working registers instead would clip: it asks for 2.2 of blue, against 1.4 for the mix at LD Power 100, and the projector scales for the one it picked itself.
- **Setting LD Power** (command PMCV): 109 + 1.1 x LD Power, as 4 hex digits. AutoCal sends it with `setPctAdjParam(9)` from `adjParam.ldCurrentLEO3Kai2`, and does so itself to put LD Power back after the color stage. If the projector refuses or doesn't answer, that function gives up without an error, so read it back with `getPctAdjParam(9)`. The NZ500 accepts it with a test pattern up, and the new mix is in use within 3 seconds. From the code only: AutoCal's own Picture Mode Settings page writes 109 + LD Power, so picking 100 there would really set 91.
- **Working registers** (`readMatrixFromSAX` / `writeMatrixToSAX`, command D01, "Compatible" command set): M0 at 136-141 (three scales / 32768), M1 at 142-159, M2 at 160-177. AutoCal only reads them on the NZ500, but writing M2 works, takes effect at once, holds, and isn't stored.
- **Where color is stored:** the color stage writes each M2 to flash right away (`writeM2ToSPIROM`), before SAVE. It first copies what was there (`backupM2BankLeo3`), and leaving without SAVE writes that back (`resetM2BankLeo3`). Stop alone doesn't: the new colors stay until you leave, and a calibration started again from the same screen backs *those* up. If the projector doesn't answer while a slot is copied, that part of the copy stays zeros and gets written back like the rest. `reloadCMSData` loads the stored colors **and** the stored gamma tables, so AutoCal sends its new gamma again afterward.
- **Calib. Result** (kept in the projector, command CTM). *Individual*: SAVE stores gamma in a slot picked by the **filter position and the Clear Motion Drive setting** (`setP1BankNo_SCORPIO`), not by picture mode or Color Temp, and color only for the current aperture and filter position. *Reflect to All*: SAVE stores gamma in one shared slot instead, and `saveColor_RtA_LD` works out a matrix for every aperture position (0, -4, -8 and -12) at each laser level (4) from this calibration's readings and built-in factors, and stores all 16, this calibration's own position included (confirmed on the NZ500 in a recording of SAVE, Dec 14: slots 4890-489F hex, one laser level after another). Models with a filter have 16 more. **The other apertures are never measured.** On this NZ500 a calibration made at aperture 0 left -8 with white at 0.3031, 0.3165: the built-in factor adds 28.6% blue there and about 15% was needed (Dec 23).
- **Gamma slots** (byte 29 of a `.cbd`): `0e` is the shared Reflect to All slot, `01` is Individual with the filter and Clear Motion Drive off. On the NZ500/NZ700 AutoCal only ever picks from seven of the 16 (`setP1BankNo_SCORPIO`): 1-3 (filter off) and 7-9 (filter on), one for each of three Clear Motion Drive settings, and 14 (shared). **Laser power and aperture play no part.** On older models (`setP1BankNo_LEO3`) lamp power picks a second set, slots 4-6 and 10-12, but AutoCal switches that off for laser models. The projector doesn't seem to use a laser-specific slot on its own either: at laser 60 it showed a calibrated curve, not AutoCal's plain default, which would be about 30% brighter at 20-40% grey (Dec 23).
- **How long AutoCal waits after a laser change** (read Dec 28): seconds, and it goes past the current it wants first. All laser models do this, in AutoCal 13 and 14 alike:

  | Models (AutoCal's names) | Function | In between, then final |
  |---|---|---|
  | NZ500, NZ700 (SCL, SCH), 14 only | `changeLDCurrentStep_scorpio` | 2.0 A for 20 s; 3.0 A 25 s, 2.5 A 10 s; 0.8 A 25 s, 1.5 A 10 s; 0.8 A 30 s, 1.0 A 10 s |
  | NZ7, NZ8, NZ9 (ZL, ZM, ZH) in 13, NZ800, NZ900 (ZM4, ZH4) in 14 | `changeLDCurrentStep_leo3` | 2.0 A for 15 s; 2.8 A 25 s, 2.5 A 15 s; 0.8 A 15 s, 1.5 A 15 s; 0.8 A 15 s, 1.0 A 15 s. (The table says 3.0 A, but `convertLDCurrentValue` stops at 2.8 A for everything except the NZ500/NZ700.) |
  | DLA-Z1 (ZEUS_Z1), code in both | `changeLDCurrentStep` | 1.5 A for 30 s; 2.5 A 30 s, 2.0 A 10 s; 0.8 A 20 s, 1.2 A 10 s; 0.8 A 20 s, 0.9 A 10 s |

  The first two groups also sit at 2.2 A for three minutes before the first level. The one exception is the extra measurement at the LD Power in use on the NZ800/NZ900 (`changeLDCurrentStep_FreePoint_leo4`): no overshoot, four minutes of waiting. Which name is which model is worked out from the letters, not stated in the code. After the color stage AutoCal puts LD Power back, waits three minutes, and takes the next reading about six minutes after the last one (368 s on Dec 28, NZ500).

  Whether it helps the slow part (the dark end of the panels, about 10 minutes after a drop) isn't tested. Going up to LD Power 100 can't overshoot: by the formula above that is 3.0 A already, the highest current AutoCal ever sends.
- **Laser power during a calibration** (`DoCalib_SCORPIO`): the color stage forces its own laser currents whatever LD Power is set to: 2.2 A for three minutes, then 2.0, 2.5, 1.5 and 1.0 A (raw white 132, 158, 98 and 60 nits on Dec 27), then puts LD Power back. Nothing in the code sets the laser before the gamma stage, so gamma is measured at the LD Power chosen on the Picture Mode Settings page. Confirmed on Dec 27: set to LD Power 33, white read 80 to 88 nits in the gamma stage, against about 147 at 100. With Reflect to All the color stage also moves the aperture to 0.
- **Undoing a Reflect to All calibration started at another aperture** (code only, not tried): `backupM2BankLeo3` copies the four color slots of the aperture in use, and only then does Reflect to All set the aperture to 0. `resetM2BankLeo3`, on leaving without SAVE, picks its slots from the aperture again while it is still 0. That part of the copy was never filled, so zeros go into the four aperture 0 slots.
- **Init backup** (`saveInitCalibFile`): at the first SAVE on a projector, AutoCal reads the stored matrices of every position and writes `<serial>_Init_<date>.cbd` with them and one plain gamma. It does this once per projector (`onInitCalibData` in `init.xml`). Importing it rewrites every matrix and all 16 gamma slots.
- **Import backup file** writes the four matrices (`importEachM2ToSPIROM`) and the gamma tables to the slots named in the `.cbd` header. A Color-only `.cbd` has empty gamma tables, so don't import one to restore gamma.
- **`.cbd` layout** (`FileIO_Library.FileIO.SaveCaribData`): 128-byte header; the low bytes of the R, G, B tables (3 × 4096); their high bytes (3 × 4096); M2 low then high bytes (36 values); a 9-value "free point" matrix (zeros on the NZ500). Decoder: [testing/tools/decode_cbd.py](../testing/tools/decode_cbd.py). The profile tables aren't in it.
- **`.clog`** holds the readings AutoCal calibrated *from* (gamma ramps and colour-stage readings), not the closing sweep.

## 6. Where AutoCal falls short on this projector

1. **It misses its own white target and accepts it.** It aims at exact D65 and lands at about **x 0.3093, y 0.3230 (≈6750 K)**, a steady −0.0035 / −0.006 in every run, whatever the profile; its result screen reports the miss. The cause is the blended M2 (section 5), which it never measures: at LD Power 100 the projector stretches two levels past the brightest one measured. Correcting the matrix in use fixes white, green and blue together. At the levels it does measure, white is right (0.3 off at LD Power 0).
2. **Blue lands about 2-6% too dim** for the same reason.
3. **It guesses the darkest greys.** The first gamma reading above black is at 8 of 255 drive, far brighter than 3% grey, and the spline below that is a guess. As watched, 1% grey was about 4 times too bright, 2% 75% too bright, and 5-25% grey 2-10% too dark. No better curve through the same readings fixes this: the dark greys have to be measured.
4. **It never measures the final picture** and doesn't iterate.

## 7. What the patch does about it

- **White point correction** (v1.1 only, removed for v1.2). One calibration measured where AutoCal's white lands, and later ones showed AutoCal corrected readings, so it calibrated to D65. At LD Power 100 that worked (HCFR, run B to W2: white ΔE ITP 1.0 to 0.2, greyscale 1.22 to 1.03, peak white +2.9%). But the miss it measured only exists above the brightest level AutoCal measures, and corrected readings change all four levels: at LD Power 60 white went to 0.3158, 0.3353, about 2.5 off. Without it, AutoCal's own white is right at the lower levels (Dec 27).

- **Target-matrix logging** was a one-off diagnostic build, not part of the released patch: a call at the end of `AppControl.makeM0Data` that wrote M1, M2, M0 and the colour-stage readings to the bridge log. Its code is kept in [testing/tools/TargetMatrixLog.cs.txt](../testing/tools/TargetMatrixLog.cs.txt).

- **Corrections after calibration** (`ResultFix.cs`, for v1.2, not released): runs just before AutoCal writes "finish time" in its log.
  1. Send this calibration's gamma again, because the projector is back on its stored one (section 3). With the grey option on, these tables already have the dark greys filled in from the model.
  2. **Colors** (`ColorMath.cs`): measure white and the six main colors, solve for one 3x3 that brings them to BT.709, try it in the working registers, measure again. If it's better, change the stored matrices so that the projector's mix comes out as the one tried. Only the two in use change, each by its share (`ColorMath.Shares` and `Fit`; a custom white moves all four, `ToWhite`): at LD Power 100, 0.49 of the change goes to the brightest level and -0.21 to the next. After the greys, the colors get one more pass from the last reading, because the grey step moves them (from 0.4 to 0.8-1.0 on the NZ500). With **Correct every laser level** on, the patch also measures at 100, 67, 33, 0 and below 0, the ones under the calibration's LD Power first so that the laser goes up only once, waits until the picture stands still, corrects each there, and fits the four matrices to all of it at once. A stored level that was skipped is filled in on a straight line between its neighbors (`ColorMath.FillIn`). Measuring only 100, 33 and below 0 was tried and dropped: it saves 10 minutes, but the dark end of the panels hasn't settled after such big steps. Levels within 15 of the calibration's own LD Power are skipped: they use nearly the same mix, so the small errors left at both would add up in the levels that aren't measured. Results are in [testing/nz500-corrections.md](../testing/nz500-corrections.md).
  3. **Greys** (`GreyFit` in `GreyMath.cs`): fit the panel curve and the decoding near black (section 3a) to 13 greys, 1.6-87.5%, make new tables from the fit, and check 5 other greys. All readings are pooled, so a second round, if the check averages above 1.2, starts from everything measured so far. Only the first gamma step from 3% drive up is trusted from AutoCal's own table. With **Correct every laser level** on, the curve is changed at the end so that it suits every level (`SharedCurve`): the projector has only one, and corrected at 100 alone it leaves the dark greys 4-16% too dark at the lower levels. Three greys are read at each level right after its colors, and the curve moves by the average miss, in which the level of the calibration has half. The colors at every level are worked out for the new curve before they are stored. Results in [testing/nz500-corrections.md](../testing/nz500-corrections.md).
  - **What takes the time:** a pattern is 6 registers at about 0.65 s each, so only the ones that change are written. A full set of gamma tables is 96 writes, about a minute, so they are sent twice, and once more for each other LD Power, while its color settles. Another LD Power takes about 5 minutes: a minute of tables, at least 1.5 minutes until white stands still, then two or three rounds of colors. None of this depends on Gamma Step, which only sets how many readings AutoCal's own gamma stage takes. A bright reading is 0.6 s, black 22 s. Reading right after a pattern is sent again, with no pause, scatters by about 1%; with the pattern left alone, by under 0.1%.
  4. If a step doesn't help, fails or is stopped, AutoCal's own result goes back.
  - **What it sends.** Everything goes through AutoCal's own functions. All of it is something AutoCal sends to the same model, or stays inside the range AutoCal sends, with two exceptions, and neither is stored in the projector:
    - The measurement window (registers 304-311), on models where AutoCal doesn't offer it: the NZ500 and NZ700, and the NZ7, NZ8 and NZ9 in AutoCal 13. Same registers and values as AutoCal 14.
    - Trying a color matrix in the working registers (`writeMatrixToSAX`). AutoCal only reads those on the NZ models and writes them on the NP5. The patch reads them back each time and refuses changes that are too big.
  - **Laser:** LD Power 0 to 100, and the two currents AutoCal's color stage uses too, 1.0 A and 2.2 A. AutoCal itself goes from 0.8 A to 3.0 A (2.8 A on all but the NZ500/NZ700, apart from Calibrator Mode on the NZ800/NZ900). The 1.0 A lasts a few minutes, against about one in AutoCal. On the NZ500 and NZ700 AutoCal has Clear Motion Drive off while it holds the laser, if it was on; the patch leaves it on, because it also picks the gamma slot. After that the patch reads the current back and checks the light, and lets go a second time if either says the laser is still held. During AutoCal's color stage and during the corrections there is a file for this projector (serial number and model) with the picture mode, LD Power, and what Dynamic Control, Clear Motion Drive and Low Latency were at. If AutoCal or the PC crashes, the next click on ArgyllCMS puts all of that back, with the same steps that let go of the laser at the end of every calibration (AutoCal is connected by then). In another picture mode, or if the file is damaged, it only lets go of the laser and takes the test pattern down, and says what to check. If the laser current reads oddly afterward, it asks whether the picture is still too dark, because only the NZ500's readings are known. A Stop in AutoCal's own color stage leaves the laser held too, in AutoCal alone. That is caught the same way, or by the next START, before its first reading. Older firmware without a number for LD Power isn't covered, and neither are the aperture, Content Type and other settings AutoCal changes and only remembers while it runs. If only another part of AutoCal crashes, the corrections undo themselves first (`OnCrash`). The PC doesn't go to sleep during the corrections.
  - **Flash:** only the four color slots AutoCal's own color stage has just written, with the function Import uses, and only if there is a complete copy of what was there before. The patch keeps its own copy, with the projector's serial number, model and address, until the calibration is saved or the colors are back, also over Stop and Start or a lost connection. Right after AutoCal makes its copy, the patch checks it and reads missing slots again (`OnColorsBackedUp`). In AutoCal 14 it also keeps AutoCal from writing back a copy that is all zeros (`OnRestoring`), the fifth matrix of the NZ800/NZ900 included. (After Stop and Start in Calibrator Mode, that fifth one goes back to the stopped calibration's. That is AutoCal's own behavior, and the corrections never write it.)

  With Reflect to All, each matrix SAVE writes gets the change of its laser level. At aperture -8 the correction makes no real difference (measured Dec 23, with all four levels changed: six colors 5.7 to 5.9), because the built-in factor is the problem there.

## 8. Measurement notes

- **The other models** (corrections, read from the code of AutoCal 13 v1.20 and 14 v2.0 on Dec 28, only run in the simulator). The NZ7/NZ8/NZ9 and NZ800/NZ900 use `DoCalib_LEO3_LD`. What is the same as on the NZ500: the functions the corrections call (apart from how they ask for the model), the four stored laser levels, the numbers for LD Power and laser current, the slots, the gamma tables, and the end of the routine. AutoCal 14 only accepts the NZ500, NZ700, NZ800 and NZ900. What is different:
  - **Window:** AutoCal 13 has none, so the corrections use the one this patch adds (`AutoCalWindowMask.dll`).
  - **Window on the NZ800/NZ900:** AutoCal offers one only in Calibrator Mode, or with neither Gamma nor Color picked, and measures full screen otherwise. `DoCalib_LEO3_LD` sets and clears it around every stage in any mode, so the patch only has to offer the choice (`UnlockAllModesInSetItemLoad`).
  - **Leaving AutoCal 13 without SAVE:** it backs up the earlier colors but never puts them back, so its new colors stay. It does have AutoCal 14's function for it (`resetM2BankLeo3`), unused and **broken**: `setM2data_LEO3` has the right flash address only for slot 1 (18576). Slots 2 to 32 go to 11425-11455, the ones older models use, instead of 18577-18607. Nobody knows what an NZ7, NZ8 or NZ9 keeps there, so don't call it. With the color correction on, the patch restores the colors at the six places where AutoCal 14 does, with the function Import uses (`importEachM2ToSPIROM`, right in both versions), and reads the slots back.
  - **Low Latency:** if it is on, `DoCalib_LEO3_LD` switches it and Clear Motion Drive off at the start and on again at the end. Stop leaves both off, in AutoCal itself too. The corrections run before they come back on, and put them back after a Stop.
  - **SAVE in AutoCal 13** (Individual): stores its `dataM2` field once more, in the slot of the lowest laser level. The patch keeps the corrected matrix in that field.
  - **Backup file of AutoCal 13:** one color matrix, that same one, instead of four. Importing it brings back the gamma and only the lowest level's colors.
  - **Calibrator Mode** (NZ800/NZ900, Color Calibration on the Setting page): AutoCal stores a fifth matrix for the LD Power in use, and the projector then most likely uses that one. The colors aren't corrected with it on, the greys are.
  - **Older firmware** on the NZ7/NZ8/NZ9 only has Low, Mid and High. There only the level in use is corrected.
  - **Not known:** how much light LD Power 100 is in amperes there (AutoCal stops at 2.8 A on these), so whether 67, 33 and 0 sit right on the stored levels. The patch reads the mix the projector really uses and works with that. How long their panels take to settle. Whether near black is decoded the same way (it is fitted each time, and a correction that doesn't measure better isn't kept).
- **HCFR and the bridge use the same meter correction.** HCFR's display type "EDR for JVC DLA-NZ500…" is `%AppData%\color\JVC DLA-NZ500_Laser 100.ccss`; the bridge bundles `JVC_DLA-NZ500_Laser100.ccss`. Their spectral data is identical (the files differ only in the last line's line break). Same i1 Display Pro, CIE 1931, projector/telephoto mode. The side-by-side check (X1) agreed to 0.0005 xy and ~1% luminance, so none of the calibration differences came from the correction.
- **The PC lock during long runs** is MyASUS OLED Care's screen saver (`OLEDProtectScreensaver = 1800` s), which locks Windows when it starts and only counts real input (`GetLastInputInfo`). [testing/tools/calibration-curtain.ps1](../testing/tools/calibration-curtain.ps1) blacks out the OLED and nudges the mouse every 4 minutes; Windows didn't lock during the runs it covered.
- **AutoCal's buttons** need real mouse input (press and release), and **Home Assistant's JVC Connect** integration has to be disabled while AutoCal holds the projector.

## 9. Open questions

- What the color stage's leftover state is, and what clears it.
- Whether the 2-4% dip in the mid greys right after a calibration comes from AutoCal's own laser steps. When the laser goes up, the dark end of the panels is upset for 10 to 20 minutes, and the colors with it (details in the test log, Dec 27); each channel differently (Dec 23: red 10% low, green 8% high after going from 60 back to 100). White settles in 1.5 to 2 minutes.
- How well the corrections work on anything but the NZ500. See "The other models" above.
- **The lowest laser level (1.0 A).** Is it really what Dynamic Control uses? Reading the matrix in use with Dynamic Control on and a dark picture would tell. While the laser dims, greys follow the one gamma curve and nothing ever settles, so the gain from correcting it is limited.
- Where between LD Power 67 and 100 the blend stops stretching.
- Near black, the grey correction makes up for the straight line in section 3a, which was only fitted at gamma 2.4 in SDR. (Measured in HDR10 on Dec 30, Static, LD Power 100: 0.2 to 5 nits asked for came out 10 to 16% above an even scale from 100 nits, much like the dark greys in SDR, so not too dark.) If HDR or another gamma is decoded differently there, the darkest shadows (under about 3% grey) could come out too dark.
- Color balance below 2% grey is still off (red most), and only brightness is corrected there.
- Where blue's ceiling is (High Bright / 9300K) and how much light a High Bright-based calibration would gain.
