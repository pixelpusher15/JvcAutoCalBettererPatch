# JVC AutoCal Betterer Patch

A patcher for JVC's AutoCal (Projector Calibration Software 14 v2.0 and 13 v1.20) that makes it a lot more useful:

- **Use pretty much any meter.** Adds an ArgyllCMS button to AutoCal's sensor screen, so you can calibrate with an i1 Display Pro, Calibrite, SpyderX, i1Pro, JETI, Klein or anything else ArgyllCMS supports. Meter corrections for the NZ series and NP5 are built in.
- **10% windows.** Unlocks AutoCal's 10% measurement window on the NZ500, NZ700, NZ800 and NZ900, and adds one to AutoCal 13 for the NZ7, NZ8 and NZ9 (not the NP5, it gets everything else). Full field measures differently from a 10% window on these projectors, so this makes a real difference.
- **Corrections after calibration.** AutoCal never checks its finished result. On my NZ500 it misses D65 (around 6750K) and guesses the darkest greys. The patch can measure the colors and greys at the end of a calibration and correct them, on every NZ projector. You can also pick a custom white.

Your original AutoCal files are backed up and **Restore Original AutoCal** puts them back byte for byte.

> [!WARNING]
> I built this with a lot of help from AI (Claude). I've only tested it on my NZ500, nothing else. It patches JVC's software and sends settings to your projector, so use it at your own risk. You assume all risk for anything that happens. It backs up your AutoCal files and Restore puts them back, but no promises.

![Patcher](docs/images/shot-1-patcher.png)

## Results on my NZ500

Natural, BT.709, 6500K, gamma 2.4. Everything measured afterwards in HCFR over HDMI with an i1 Display Pro and the NZ500 CCSS at a 10% window. ΔE ITP, lower is better.

| | Before (factory Init) | AutoCal, 100% window | AutoCal, 10% window | 10% window + v1.1's white correction |
|---|---|---|---|---|
| Greyscale ΔE avg / max | 7.56 / 13.10 | 4.12 / 7.99 | 1.22 / 2.01 | **1.03** / 2.25 |
| Colours ΔE avg / max | 5.00 / 9.82 | 1.99 / 4.24 | 0.83 / 1.73 | **0.68** / 2.56 |
| Saturation sweeps ΔE avg | 5.47 | 2.88 | 0.92 | **0.71** |
| White ΔE | 2.9 | 1.2 | 1.0 | **0.2** |
| White xy | 0.3192, 0.3482 | 0.3181, 0.3344 | 0.3093, 0.3228 | **0.3118, 0.3278** |
| Gamma (target 2.4) | 2.16 | 2.53 | 2.42 | 2.43 |
| Peak white | 168.5 cd/m² | 153.8 cd/m² | 139.8 cd/m² | 143.9 cd/m² |

![Summary](docs/images/chart-summary.png)
![Greyscale](docs/images/chart-grey.png)

These are from v1.1. The white correction also gave back about 3% light compared with the uncorrected 10% run, since it fixes the white in AutoCal's own calibration instead of trimming gains afterwards.

## Install

1. Download the zip from the [latest release](https://github.com/pixelpusher15/JvcAutoCalBettererPatch/releases/latest) and unzip it into one folder. Keep all the files together: `JvcAutoCalBettererPatch.exe` needs `ArgyllSensorBridge.dll`, `AutoCalWindowMask.dll` and `dnlib.dll` next to it.
2. Close AutoCal, run `JvcAutoCalBettererPatch.exe`, pick your AutoCal and click **Apply Patch**. It asks for admin rights because AutoCal lives in Program Files.
3. The patcher grabs ArgyllCMS 3.5.0 from argyllcms.com and checks it. If you put an `ArgyllCMS\` folder next to the patcher it uses that instead.

HID meters (i1 Display Pro, Calibrite, SpyderX) need no drivers. i1Pro / ColorMunki use the ArgyllCMS USB driver in `<AutoCal folder>\ArgyllCMS\usb`. JETI and Klein connect through the FTDI serial driver.

## Using it

1. Open AutoCal like normal and start a calibration. On **Select the Sensor**, click **ArgyllCMS**.

   ![Select the Sensor](docs/images/shot-2-select-sensor.png)

2. Pick your meter and the correction for your projector, then **Connect Meter**. Settings are saved for next time. **Test Reading** puts white up and takes one reading if you want to check things first.

   ![Meter dialog](docs/images/shot-3-meter-dialog.png)

3. On **Install the Sensor**, pick the window size. It defaults to 10%. (On the NZ800 and NZ900, AutoCal itself only offers it in Calibrator Mode, so this is new there and hasn't been tested.)

   ![Install the Sensor](docs/images/shot-4-install-sensor.png)

### Corrections after calibration

AutoCal doesn't check its finished result. At high laser power it misses white and blue, because it never measures there, and it guesses the darkest greys. These two options in the meter dialog measure the result, correct what's off, and measure again. They're there for the NZ500, NZ700, NZ800 and NZ900 (AutoCal 14) and the NZ7, NZ8 and NZ9 (AutoCal 13). Calibrate with Content Type SDR. The projector uses the same result for every gamma and for HDR. I've measured it in SDR at gamma 2.4 and in HDR10. **I've only tested them on my NZ500.** The others use the same commands in AutoCal, but nobody has tried the corrections on one yet, so look at the result before you press SAVE. If you go back without SAVE, your earlier colors come back:

- **Correct colors and white** runs after any calibration with Color in it, at the LD Power you calibrate at, and adds 3 to 5 minutes. Calibrate with Color Profile BT.709 and Color Temp 6500K; the result carries over to the other profiles and Color Temps. White lands on D65. Want a different white? Pick **Custom** and enter the x, y, and it moves at every laser level.
- **Correct greys from 1% to 90%** runs after any calibration with Gamma in it and adds about 6 minutes. It makes Gamma Step matter much less, so **Speed** is a good pick with it. 100% white isn't changed. It works in Ambient too.

Both use the window size you picked in AutoCal. If a correction doesn't measure better, AutoCal's own result goes back. When it's done it tells you what changed. Press **SAVE** like normal to keep it. The graphs on the result screen were measured before the corrections.

**Calibrate at the LD Power you watch at.** AutoCal already sets the greys for the LD Power you have on when you start, and the patch corrects them there too. That matters because the projector uses one gamma curve for every laser level. With **Correct every laser level** on, the curve is a compromise: half of it goes by the LD Power you calibrate at, half by the other levels. The greys get better at the lower levels and somewhat worse at yours.

**Watch at more than one LD Power?** Check **Correct every laser level**. AutoCal sets the greys only for the LD Power you calibrate at, and its colors are off at the lower levels too. The patch measures at 100, 67, 33, 0 and a level below 0 as well. You can't set the level below 0 yourself, so the patch dims the laser for a few minutes, the same way AutoCal does in every calibration with Color in it, and then puts your LD Power back. If AutoCal or your PC crashes in between, open AutoCal again and click **ArgyllCMS**: the patch puts the laser back, and LD Power, Dynamic Control and Low Latency if you're still in the same picture mode. It adds about 20 minutes when you calibrate at 100. Below 100 it's about 35, because the picture takes longer to settle after the laser goes up.

How the colors come out at each laser level on my NZ500, calibrated at 100 with every laser level corrected (Dec 29, average error of the six main colors, ΔE ITP):

| LD Power | AutoCal alone | Corrected |
|---|---|---|
| 100 | 1.7 | 0.7 |
| 67 | 1.1 | 0.8 |
| 33 | 1.2 | 1.2 |
| 0 | 1.4 | 0.4 |
| below 0 | 2.3 | 0.5 |

Corrected was measured after the calibration: an hour after the last laser change at 100, 12 minutes at 67, 33 and 0. AutoCal alone, and both numbers below 0, are the patch's own readings during the calibration. The 1.7 at 100 is from an earlier calibration with only the 10% window. Results vary: another calibration, corrected the same way, settled at 1.2 to 1.5 at 100. The balance of the grey curve has changed a little since then.

The same corrections with v1.2.0 itself, calibrated and saved at LD Power 100 (Dec 30, measured at 100 about 20 minutes after the last laser change, average ΔE ITP):

| | SDR BT.709 | SDR BT.2020 | HDR10 |
|---|---|---|---|
| White | 6520K | 6490K | 6570K |
| Six main colors (BT.709) | 1.1 | 0.8 | 1.4 |
| Saturations, 25 to 100% | 1.6 | 2.1 | 2.3 |
| Greys, tint only | 0.6 | 0.8 | 1.0 |
| Greys, tint and light (10 to 75%) | 3.4 | 3.6 | not scored |

The greys are neutral, but the dark ones are too bright at 100: 14% at 10% grey, 4% at 50%. Part of that is the compromise above, and part may still have been settling. Saturations are P3 in BT.2020 and HDR10, without the five colors the projector can't reach. JVC doesn't publish the curve its HDR modes aim for, so there's no score for the light there.

**Measuring it yourself?** Wait an hour after the laser power changes, a calibration included. When it goes up, the dark greys and the colors are off for a while, even though white looks fine.

With Calib. Result set to **Reflect to All**, the color correction goes to every aperture along with AutoCal's own result. AutoCal only measures aperture 0 and works out the others.

**Coming from v1.1?** This replaces the white point correction, which took two calibrations and made white worse at lower laser levels. If you had it on, **Correct colors and white** is on now. Calibrate once more to get the new correction. If you calibrated in HDR or with another Color Profile or Color Temp, do it once in SDR with BT.709 and 6500K instead: the projector uses the same color data for all of them.

### Other options

- **Reading mode:** Use **Projector** with the diffuser out of the way. **Ambient** (diffuser over the sensor, facing the projector) is only for Gamma calibration, since it measures the projector instead of the screen. AutoCal 13's **Environment Setting** needs Ambient too. On an i1Display Pro or Calibrite, **Connect Meter** checks the diffuser and won't continue if it doesn't match.
- **Observer:** CIE 1931 2° is the standard. The CIE 2015 observers are there if you calibrate that way. AutoCal then gets the readings as that observer sees them, same as HCFR and Calman do. They need a spectro or a `.ccss` correction.
- **Show more options** has luminance scale, high-res spectral, skip meter self-calibration, fixed integration time, the debug log and extra spotread arguments. Most people won't need any of it. It also has a box for an unlock code, for an i1Display Pro that's locked to other software (like the Calman C6).
- AutoCal's own **Reference Meter Emulating** correction gets applied on top of the ArgyllCMS readings too. **Connect Meter** reminds you if it's on.

## Bundled meter corrections

NZ500, NZ700 (filter off/on), NZ900 (filter off/on), NZ7, NZ8 (filter off/on), NZ9 high laser (filter off/on) and NP5. No NZ800 yet. Drop your own `.ccss` / `.ccmx` in the folder that **Open CCSS folder** opens and it shows up in the list.

## AutoCal 13 (NZ7 / NZ8 / NZ9 / NP5)

AutoCal 13 never had a window option. The patch adds AutoCal 14's (100% / 25% / 10%) using the same projector registers AutoCal 14 uses. The NP5 doesn't get the window, it calibrates full screen like before, but the ArgyllCMS meter support works the same. AutoCal 13 runs on .NET 3.5 and the meter bridge needs .NET 4, so with ArgyllCMS turned on the patcher switches AutoCal 13 to .NET 4 (Restore puts it back). The corrections after calibration work for the NZ7, NZ8 and NZ9, not the NP5.

**This hasn't been tested on an NZ7/8/9 yet**, and neither have the corrections. AutoCal 13 on its own keeps the new colors even if you go back without SAVE. With **Correct colors and white** on, the patch puts your old ones back. A normal backup file from AutoCal 13 only holds the gamma and the colors of the lowest laser level, so importing one doesn't bring all your old colors back. To get rid of a saved correction, calibrate again with the color correction off. If your projector's firmware only has Low, Mid and High for LD Power, only the level you calibrate at gets corrected. If the window doesn't show up, pick 100% and let me know.

## How AutoCal works

Everything I figured out about how AutoCal calibrates (what it measures, what it targets, what it uploads and where it falls short) is written up in [docs/autocal-14-internals.md](docs/autocal-14-internals.md).

## Credits and license

MIT, see [LICENSE](LICENSE). The bundled meter corrections aren't covered by it: NZ500/NZ700/NZ900 filter on by DV-Consulting, NZ9 by BlackCobbler, NZ7/NZ8/NP5 measured with a JETI spectraval by another owner, and the NZ900 filter off converted from ColorChecker's Qalif spectroradiometer measurements (the same data DV-Consulting's files come from).
