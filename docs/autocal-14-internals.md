# How JVC AutoCal 14 v2.0 calibrates an NZ500 (and where it falls short)

What we learned on Dec 18–19, 2026 by reading AutoCal 14 v2.0's code (decompiled IL, stock `Projector Calibration Software 14.exe`) and by measuring a DLA-NZ500 (serial `0000-500`, about 570 laser hours) with an i1 Display Pro, the NZ500 Laser 100 CCSS, CIE 1931, through this patch's ArgyllCMS bridge and through HCFR 4.3 over HDMI. Run-by-run notes and raw data: [testing/nz500-before-after.md](../testing/nz500-before-after.md) and `testing/data/`.

Method names below are AutoCal's (namespace `AppCtrl`). "Confirmed" means seen in the code and in measurements; "inferred" means it fits the evidence but isn't proven.

## 1. The calibration sequence (NZ500/NZ700: `doCalib.DoCalib_SCORPIO`)

1. **Bypass on** (`AppControl.setBypass`).
2. **Log before calibration:** a 15-patch sweep (`logCalib_leo3`).
3. **Gamma calibration:** each channel alone at 33 levels (`gammaCalib_leo3`), then `makeP1Data` builds the gamma tables and "Send gamma data to projector" (`writeEachLutToSAX`) uploads them.
4. **Colour calibration:** red, green and blue at pattern level 224 of 255 (`colorMeasureLevel` in `init.xml`), repeated at **4 forced laser-current steps** ("Change LD Current"). For each step: `makeM2Data`, `readMatrixFromSAX` (the target), `makeM0Data`, upload.
5. **Log after calibration:** the same 15-patch sweep, after a 60 s settle. This is what the **Calibration Results** screen shows.
6. **Bypass off** (`resetBypass`), after the closing sweep.
7. **SAVE** (`resultCalib.doSave_LEO3`) writes the gamma tables and matrices to the projector's flash (`writeEachP1ToSPIROM_4K` and friends) and saves `.cbd` (to the backup folder) and `.clog` (to `%AppData%\JVCKENWOOD\Projector Calibration Software 14`). Without SAVE the results only live in the projector's working memory.

AutoCal's Settings choose what runs (`init.xml`: `swGamma`, `swColor`): **Gamma + Color**, **Gamma**, **Color** (skips step 3; about 19 min instead of 41), **Log only** (skips 3 and 4 and, as measured, the bypass too). **Gamma Step** picks the gamma levels (`gammaCalibType`): Speed 9, Normal 17, Quality 33.

The meter is read at exactly four call sites (`AppControl.getValue`), one per stage: log before, gamma, colour, log after.

## 2. What it measures with

- **The projector's internal pattern generator, not HDMI.** Patterns are set with `setSaxPatternLevel_leo3(R, G, B)` in 12-bit levels; the colour stage uses `showTestPatternCMSControl`. The NZ500/NZ700 10% window is a mask set in projector registers (this patch unlocks it).
- **The closing sweep's 15 patches:** red, green, blue, cyan, magenta, yellow, black, then grey at 512, 1024 … 4095 of 4095 (12.5% steps).
- **Internal patterns and HDMI measure the same** (confirmed): in one projector state, an AutoCal Log-only sweep and HCFR over HDMI agreed to about 0.0005 in xy and 1% in luminance on every primary, secondary, white and grey (run X1).

## 3. The bypass, and why AutoCal's result screen isn't the final picture

`setBypass()` / `resetBypass()` run the same four steps: switch the LAN link to JVC's internal "Compatible" command set (`setToCompatible`), send command `N` (`sendN_Comp`, identical on the way in and out, so not a picture setting), set **register 384** with `setD01`, and switch back to the CEDIA command set (`setToCEDIA`). Register 384 = 1 bypasses the projector's **colour-temperature correction (CTC)**; 0 restores it. AutoCal never reads or writes CTC's contents.

Because `resetBypass()` runs *after* the closing sweep, **AutoCal's closing sweep and result screen measure the picture with CTC bypassed**, which is not what you watch (confirmed: W3's closing sweep vs X1's Log-only sweep and HCFR).

**What CTC contains** (from AutoCal's own sweeps, expressed in the calibrated primaries' RGB):

| | 12.5% grey | 25% | 50% | 75% | 100% |
|---|---|---|---|---|---|
| CTC off ÷ on, 6500K (R / G / B) | 1.10 / 1.37 / 1.17 | 1.07 / 1.30 / 1.14 | 1.01 / 1.10 / 1.06 | 1.02 / 1.05 / 1.02 | 1.01 / 1.00 / 1.00 |
| 7500K ÷ 6500K (R / G / B) | 0.84 / 0.92 / 1.04 | 0.81 / 0.94 / 1.02 | 0.83 / 0.89 / 1.01 | 0.85 / 0.91 / 1.02 | 0.82 / 0.89 / 1.02 |

- **The Color Temp preset is per-channel gains**, the same at every level (7500K vs 6500K: about R 0.83, G 0.91, B 1.02).
- **On top of that, CTC holds a fixed trim** that doesn't change with the preset: level-dependent per-channel curves (green cut about 27% at 12.5%, 9% at 50%, nothing at 100%) and about 1% mixing between channels (`[0.989 −0.003 0.000; −0.008 0.982 −0.010; −0.003 −0.011 0.997]`). Nothing in the user menu drives it (Gain, Offset, Picture Tone, Dark/Bright Level per colour, CMS all 0 or off), so it's built in: a factory or per-unit greyscale and gamut trim (inferred).
- **At 6500K blue isn't fully used:** 7500K drives blue about 1.6% harder than 6500K, so 6500K leaves at least that much blue headroom. The menu Gains only go down (−255…0), so it can't be recovered there.

## 4. The target

- The target AutoCal reads from the projector (`dataM1`, 9 signed values / 8192) is **diagonal**. For Natural / BT.709 / 6500K: **0.95032, 1.00000, 1.08887** (raw `1E69 2000 22D8`), the XYZ of **D65** (x 0.3127, y 0.3290) at the projector's resolution. It carries **no primaries** (confirmed with a diagnostic logging build, run W3).
- The gamut comes from the colour profile's own stage, which AutoCal doesn't measure: per channel, a 4096-entry curve (`l2ip…`) and a **17×17×17 table** (`l2pro…`, 4913 entries). **Create Profile** (`createProfile` → `AppControl.makeColorProfile`) builds them from the primaries, white and gamma you enter, with textbook maths (the only constants are 0 and 1: no hidden offsets). The `.prof` file format is scrambled.
- A Custom profile can only be selected in the User picture modes; Natural refuses it.
- `init.xml`'s `matrixOfCalc` multiplies straight into AutoCal's colour matrix (identity by default; it would apply to every projector and mode). `matrixOfSensor` is the Reference Meter Emulating correction applied to meter readings.

## 5. What it computes and uploads

- **Gamma tables (P1):** `p1Red`, `p1Green`, `p1Blue`, 4096 entries each, **16-bit panel drive** (0–65535). For each entry, `makeP1Data` splines that channel's 33 readings (dark level subtracted when `offsetDarkLevel` is on), normalises to the channel's own maximum, and stores the lowest drive that reaches the entry's target.
- **The table index is linear light** (`initTargetLUT_ZEUS`): entries 0–2048 are L = i / 262144 (the darkest 0–0.78%, fine steps); entries 2049–4095 are L = ((i − 2111)·32 + 2048) / 65536 (0.1–100%, steps of 0.05%). The two segments agree where they overlap. The 2.4 gamma itself is applied upstream by the profile. With a 2.4 gamma, HCFR's 10% / 20% / 30% / 50% greys sit at entries ≈ 1040 / 2090 / 2161 / 2434.
- **Colour matrices (M2):** one 3×3 per laser-current step (signed / 4096), M2 = inverse of the native primaries measured at that step (normalised to their summed luminance), times `matrixOfCalc`. **M0** combines M1 and M2.
- **The native white moves a lot with laser current** (blue laser plus yellow phosphor): from x 0.344, y 0.432 at the dimmest step to 0.324, 0.389 at the brightest (run W3). The projector picks or blends the four M2s for the laser power in use (inferred).
- **`.cbd` layout** (`FileIO_Library.FileIO.SaveCaribData`): 128-byte header; the low bytes of the R, G, B tables (3 × 4096); their high bytes (3 × 4096); M2 low then high bytes (36 values); a 9-value "free point" matrix (zeros on the NZ500). Decoder: [testing/tools/decode_cbd.py](../testing/tools/decode_cbd.py). The profile tables aren't in it.
- **`.clog`** holds the readings AutoCal calibrated *from* (gamma ramps and colour-stage readings), not the closing sweep.

## 6. Where AutoCal falls short on this projector

1. **It misses its own white target and accepts it.** It aims at exact D65 and lands at about **x 0.3093, y 0.3230 (≈6750 K)**, a steady −0.0035 / −0.006 in every run, whatever the profile; its result screen reports the miss. A likely cause is the laser-current banking of M2 versus the laser power used at playback (inferred).
2. **It never measures the final picture.** Calibration and the closing sweep both happen with CTC bypassed; CTC's fixed trim is then added on top unchecked. The trim was presumably made for the factory state, so on AutoCal's new tables it overshoots the low greys from slightly green to slightly blue and moves the primaries by up to 0.007 (blue y 0.063 → 0.058).
3. **It doesn't iterate.** One measure-compute-upload pass, no refinement.

## 7. What the patch does about it

- **White target** (this branch): a run with no saved correction measures where AutoCal's white lands (a 19-minute Color-only run is enough); later runs show AutoCal corrected readings during the gamma and colour stages only, so it calibrates to D65. Result on the NZ500, HCFR over HDMI, run B (stock) → **W2** (white target):

  | | B | W2 |
  |---|---|---|
  | White ΔE ITP / xy | 1.0 / 0.3093, 0.3228 | **0.2** / 0.3118, 0.3278 |
  | Greyscale ΔE, average / max | 1.22 / 2.01 | **1.03** / 2.25 |
  | Colours ΔE, average | 0.83 | **0.68** |
  | Saturation sweeps, average | 0.92 | **0.71** |
  | Peak white | 139.8 cd/m² | **143.9 cd/m² (+2.9%)** |

- **Target-matrix logging** was a one-off diagnostic build, not part of the released patch: a call at the end of `AppControl.makeM0Data` that wrote M1, M2, M0 and the colour-stage readings to the bridge log. Its code is kept in [testing/tools/TargetMatrixLog.cs.txt](../testing/tools/TargetMatrixLog.cs.txt).

**Not built, worth considering:**
- A **final-state check sweep** after `resetBypass` (honest result screen), plus one correction pass on the gamma tables (entries ~1000–2200 per channel for the low end) and on M2 (for blue's position).
- An option to **keep CTC on while calibrating**, so AutoCal fits its tables to the picture as watched. Presets are only gains, so it should carry over to other presets; it's a condition AutoCal wasn't designed for.
- **Calibrating on Color Temp High Bright** with the white target set to D65, to use all of the blue and cut only red and green. Needs a measurement of how far High Bright sits from D65 first.

## 8. Measurement notes

- **HCFR and the bridge use the same meter correction.** HCFR's display type "EDR for JVC DLA-NZ500…" is `%AppData%\color\JVC DLA-NZ500_Laser 100.ccss`; the bridge bundles `JVC_DLA-NZ500_Laser100.ccss`. Their spectral data is identical (the files differ only in the last line's line break). Same i1 Display Pro, CIE 1931, projector/telephoto mode. The side-by-side check (X1) agreed to 0.0005 xy and ~1% luminance, so none of the calibration differences came from the correction.
- **The PC lock during long runs** is MyASUS OLED Care's screen saver (`OLEDProtectScreensaver = 1800` s), which locks Windows when it starts and only counts real input (`GetLastInputInfo`). [testing/tools/calibration-curtain.ps1](../testing/tools/calibration-curtain.ps1) blacks out the OLED and nudges the mouse every 4 minutes; Windows didn't lock during the runs it covered.
- **AutoCal's buttons** need real mouse input (press and release), and **Home Assistant's JVC Connect** integration has to be disabled while AutoCal holds the projector.

## 9. Open questions

- Why the white lands off target (laser-current banking is the main suspect).
- What exactly CTC's fixed trim is (factory per-unit or per-model) and why AutoCal leaves it out.
- Where blue's ceiling is (High Bright / 9300K) and how much light a High Bright-based calibration would gain.
