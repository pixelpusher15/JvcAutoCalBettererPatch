# JVC AutoCal Betterer Patch

A patcher for JVC's AutoCal (Projector Calibration Software 14 v2.0 and 13 v1.20) that makes it a lot more useful:

- **Use pretty much any meter.** Adds an ArgyllCMS button to AutoCal's sensor screen, so you can calibrate with an i1 Display Pro, Calibrite, SpyderX, i1Pro, JETI, Klein or anything else ArgyllCMS supports. Meter corrections for the NZ series and NP5 are built in.
- **10% windows.** Unlocks AutoCal's 10% measurement window on the NZ500 and NZ700, and adds one to AutoCal 13 for the NZ7, NZ8 and NZ9 (not the NP5, it gets everything else). Full field measures differently from a 10% window on these projectors, so this makes a real difference.
- **White point correction.** AutoCal misses D65 by about the same amount every time (around 6750K on my NZ500). The patch measures the miss once and corrects for it on every run after that. You can also pick a custom white.

Your original AutoCal files are backed up and **Restore Original AutoCal** puts them back byte for byte.

> [!WARNING]
> I built this with a lot of help from AI (Claude). I've only tested it on my NZ500, nothing else. It patches JVC's software and sends settings to your projector, so use it at your own risk. You assume all risk for anything that happens. It backs up your AutoCal files and Restore puts them back, but no promises.

![Patcher](docs/images/shot-1-patcher.png)

## Results on my NZ500

Natural, BT.709, 6500K, gamma 2.4. Everything measured afterwards in HCFR over HDMI with an i1 Display Pro and the NZ500 CCSS at a 10% window. ΔE ITP, lower is better.

| | Before (factory Init) | AutoCal, 100% window | AutoCal, 10% window | 10% window + white correction |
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

The white correction also gave back about 3% light compared with the uncorrected 10% run, since it fixes the white in AutoCal's own calibration instead of trimming gains afterwards.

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

3. On **Install the Sensor**, pick the window size. It defaults to 10%.

   ![Install the Sensor](docs/images/shot-4-install-sensor.png)

### White point correction

Tick **Correct AutoCal's white point** in the meter dialog (NZ500 and NZ700 in AutoCal 14).

1. Run AutoCal once. A **Color** only calibration is enough and you don't need to SAVE it. When it finishes it shows where AutoCal's white landed. Click **Save**.

   ![White point dialog](docs/images/shot-5-white-dialog.png)

2. Switch back to **Gamma + Color** and calibrate again. That run lands on the target, and so does every run after it.

The correction only changes what AutoCal sees while it calibrates. Its result screen and logs always show the real readings, so you can check it. It changes AutoCal's base calibration, so it moves the white for every Color Temp setting in that picture mode, not just a custom profile. Corrections are saved per projector, meter, correction file and observer. **Measure again** re-measures it (worth doing after a lot of laser hours), **Reset...** deletes it.

Want a different white? Pick **Custom** and enter the x, y.

### Other options

- **Reading mode:** Use **Projector** with the diffuser out of the way. **Ambient** (diffuser over the sensor, facing the projector) is only for Gamma calibration, since it measures the projector instead of the screen. White point correction is off in Ambient. AutoCal 13's **Environment Setting** needs Ambient too. On an i1Display Pro or Calibrite, **Connect Meter** checks the diffuser and won't continue if it doesn't match.
- **Observer:** CIE 1931 2° is the standard. The CIE 2015 observers are there if you calibrate that way. AutoCal then gets the readings as that observer sees them, same as HCFR and Calman do. They need a spectro or a `.ccss` correction.
- **Show more options** has luminance scale, high-res spectral, skip meter self-calibration, fixed integration time, the debug log and extra spotread arguments. Most people won't need any of it. It also has a box for an unlock code, for an i1Display Pro that's locked to other software (like the Calman C6).
- AutoCal's own **Reference Meter Emulating** correction gets applied on top of the ArgyllCMS readings too. **Connect Meter** reminds you if it's on.

## Bundled meter corrections

NZ500, NZ700 (filter off/on), NZ900 (filter off/on), NZ7, NZ8 (filter off/on), NZ9 high laser (filter off/on) and NP5. No NZ800 yet. Drop your own `.ccss` / `.ccmx` in the folder that **Open CCSS folder** opens and it shows up in the list.

## AutoCal 13 (NZ7 / NZ8 / NZ9 / NP5)

AutoCal 13 never had a window option. The patch adds AutoCal 14's (100% / 25% / 10%) using the same projector registers AutoCal 14 uses. The NP5 doesn't get the window, it calibrates full screen like before, but the ArgyllCMS meter support works the same. AutoCal 13 runs on .NET 3.5 and the meter bridge needs .NET 4, so with ArgyllCMS turned on the patcher switches AutoCal 13 to .NET 4 (Restore puts it back). The white point correction isn't available in AutoCal 13 yet.

**This hasn't been tested on an NZ7/8/9 yet.** If the window doesn't show up, pick 100% and let me know.

## How AutoCal works

Everything I figured out about how AutoCal calibrates (what it measures, what it targets, what it uploads and where it falls short) is written up in [docs/autocal-14-internals.md](docs/autocal-14-internals.md).

## Credits and license

MIT, see [LICENSE](LICENSE). The bundled meter corrections aren't covered by it: NZ500/NZ700/NZ900 filter on by DV-Consulting, NZ9 by BlackCobbler, NZ7/NZ8/NP5 measured with a JETI spectraval by another owner, and the NZ900 filter off converted from ColorChecker's Qalif spectroradiometer measurements (the same data DV-Consulting's files come from).
