# JVC AutoCal Betterer Patch

One-time patcher for **JVC Projector Calibration Software 14 v2.0** and **13 v1.20** that:
1. Adds **10% test-pattern calibration windows**:
   - **AutoCal 14 v2.0:** unlocks the 10%–50% windows on the **DLA-NZ500 & DLA-NZ700**, across all calibration modes (Gamma, Color, Gamma+Color, Log), defaulting to **10%**.
   - **AutoCal 13 v1.20:** adds AutoCal 14's window choice (**10%**, 25%, 100%) for the **DLA-NZ7, NZ8 & NZ9** (RS2100/RS3100/RS4100). See [AutoCal 13](#autocal-13-v120-nz7--nz8--nz9).
2. Adds a dedicated **`ArgyllCMS`** button on AutoCal's **Select Sensor** screen. Clicking it opens a meter setup dialog right inside AutoCal for **any ArgyllCMS-supported meter** (`i1Display Pro`, `Calibrite Display Plus HL`, `ColorMunki`, `i1Pro2/3`, `SpyderX/X2`, JETI, Klein, etc.) — auto-detecting connected meters and letting you pick the reading mode (defaults to **Projector**), a meter correction from a list (**JVC DLA-NZ500 / NZ700 / NZ900** `.ccss` corrections are bundled), CIE observer and high-res mode. **Test Reading** puts 100% white on the projector, takes one reading and removes the pattern again.
3. Installs **ArgyllCMS automatically** (copies a bundled `ArgyllCMS\` folder next to `JvcAutoCalBettererPatch.exe` if present, or downloads the official Windows release from `argyllcms.com` automatically — no manual ArgyllCMS install required).

## How to Use

1. Run `JvcAutoCalBettererPatch.exe`.
2. Pick your AutoCal from the list (the patcher finds the AutoCal versions installed under Program Files and marks the ones it can't patch; 14 v2.0 is picked first, then 13 v1.20, or click **Browse** for another folder) and confirm the checkboxes, then click **Apply Patch** (automatic `.orig` backups are created before modifying anything).
3. Launch JVC AutoCal normally:
   - On the **Select Sensor** screen, click the new **`ArgyllCMS`** button.
   - In the **ArgyllCMS Meter Settings** dialog that pops up, pick your detected meter, reading mode, and the correction for your projector (or **Load CCSS...** to load a different `.ccss`/`.ccmx`; **Open CCSS folder** opens `%LocalAppData%\JvcAutoCalBettererPatch\Corrections`, where the corrections are stored, and any file you copy there shows up in the list) — then click **Connect Meter** (your choices are automatically saved in `%LocalAppData%\JvcAutoCalBettererPatch\argyll_config.json` for next time).
   - On the **Sensor Placement** screen, choose your preferred window size (defaults to **10%**).
4. Click **Restore Original AutoCal** in the patcher at any time to restore the original JVC binaries byte-for-byte.

## Sharing / Distribution

Keep these four files together in the same folder (or zip):
- `JvcAutoCalBettererPatch.exe`
- `ArgyllSensorBridge.dll`
- `AutoCalWindowMask.dll`
- `dnlib.dll`

(Optionally include an `ArgyllCMS\` subfolder containing `spotread.exe` for offline use; otherwise the patcher downloads ArgyllCMS automatically from `argyllcms.com`.)

## Notes on Meter Drivers (Windows)

- **HID colorimeters** (`i1Display Pro`, `ColorMunki Display`, `Calibrite Display Plus HL`, `SpyderX`, `SpyderX2`): Plug-and-play on Windows — no driver installation required.
- **Spectrometers** (`i1Pro2`, `i1Pro3`, `ColorMunki Photo`): Require the ArgyllCMS USB driver (extracted into `<AutoCalDir>\ArgyllCMS\usb\`).
- **JETI** (`specbos 1201/1211`, `spectraval 1501/1511`) and **Klein** (`K10`, `K10-A`): Connect as a COM port through the FTDI serial (VCP) driver, not the ArgyllCMS USB driver.

## Notes on Meter Types

- **Spectrometers** (JETI, i1Pro, ColorMunki Photo) measure the spectrum directly, so the dialog turns off the correction and display type for them.
- **Klein** meters take `.ccmx` correction matrices, not `.ccss`, so only `.ccmx` files are offered (none are bundled).
- If spotread refuses an option for your meter (no projector/telephoto mode, a correction or display type it can't use), the bridge restarts it without that option and tells you. **Test Reading** also updates the dialog to match. Projector mode falls back to Display mode, which gives the same absolute readings.
- **CIE observer:** **CIE 1931 2°** (the default) is the standard and matches other people's meters and calibrations. **CIE 2015 2°** and **CIE 2015 10°** are for narrow-band light such as a laser projector's, which fools the 1931 observer, mostly in white and blue. The meter then reads with the chosen newer CIE 2015 observer (10° is the large-field version), and because AutoCal's targets (D65, BT.709 colours and their brightness) are 1931 numbers, the bridge converts every reading with one fixed matrix for that observer: the 1931 numbers a CRT, the display BT.709 was defined on, would need to look the same to it. The projector then ends up looking, to that observer, like a CRT calibrated to BT.709/D65 — white, grayscale, colours and their brightness. The matrix comes from the two CRTs in ArgyllCMS's `ref\CRT.ccss` and nothing about the projector, so it works the same for every NZ model. It is a reference choice, not an industry standard: a 1931 meter will read the result as off (white and blue most). With a 2015 observer, pick AutoCal's white (Color Temp) as usual, D65 for most video, and don't change it to allow for the observer: the conversion already does that, so changing the white too would apply it twice. Measured with the same observer, AutoCal's D65 lands at x 0.3155, y 0.3336 (2015 2°) or x 0.3136, y 0.3318 (2015 10°). Programs such as HCFR and Calman don't convert readings when you change observer, so to check the result with them set to a 2015 observer, use that white as their target. The 2015 observers are only used with a recognised spectrometer, or a `.ccss` correction the meter accepts (a `.ccmx` correction is a fixed 1931 matrix, and meters such as the SpyderX can't take a `.ccss`); otherwise readings stay CIE 1931 and the dialog says so. Older ArgyllCMS (before 3.4) is given the observers' older names, `2012_2` and `2012_10`. Pick the observer in the list: a `-Q` in **Extra spotread args** is ignored.
- Meters with a **white calibration tile** (i1Pro, ColorMunki): after the tile calibration, a second prompt asks you to put the meter back in its measuring position before the next reading. This happens at startup and whenever the meter asks to recalibrate mid-run.

## AutoCal 13 v1.20 (NZ7 / NZ8 / NZ9)

AutoCal 13 has no window option at all. AutoCal 14 added one, built on a window mask in the projector's LEO3 video chip: AutoCal writes the window's corners to DD registers 304–311 through the same `setDDRegister_leo3` command AutoCal 13 already has. These registers were found independently by an NZ7 owner, and NZ7-series owners already use them for windowed measurements.

What the patch adds to AutoCal 13:
- **Install the Sensor screen:** AutoCal 14's window-size box (100% / 25% / **10%**, default 10%), in the same place. The window appears on the projector straight away so you can aim the meter at it.
- **Calibration:** the chosen window is turned on around each measurement loop (pre-calibration log, gamma, colour, post-calibration log), exactly where AutoCal 14 does it, and turned off after each loop and whenever the calibration screen closes. The register values are AutoCal 14 v2.0's, unchanged.
- Only the NZ7, NZ8 and NZ9 get the window (AutoCal 13's laser LEO3 models). Other projectors are unaffected.
- The window code lives in `AutoCalWindowMask.dll`, which targets .NET 3.5 like AutoCal 13 itself.

**ArgyllCMS on AutoCal 13:** AutoCal 13 runs on .NET 3.5, and the ArgyllCMS bridge needs .NET 4. With ArgyllCMS enabled, the patcher rewrites `Projector Calibration Software 13.exe.config` so AutoCal 13 starts on .NET 4 (JVC's original config is put back by **Restore Original AutoCal** or by patching again with ArgyllCMS unticked; a config you edited by hand is never overwritten). With only the window patch, AutoCal 13 keeps running on .NET 3.5 as JVC shipped it.

**Not yet tested on a projector.** The patch has been checked on a copy of AutoCal 13 v1.20 (decompiled output compared with AutoCal 14's, helper tested against a stand-in for AutoCal, both screens rendered, and patched AutoCal 13 started on .NET 3.5 and .NET 4), but no NZ7/NZ8/NZ9 has run it yet. If the window does not appear, pick **100%** on the Install the Sensor screen to calibrate full-screen as before, and please report it.

## License

MIT, see [LICENSE](LICENSE). The bundled JVC DLA-NZ500 / NZ700 / NZ900 `.ccss` corrections in `ArgyllSensorBridge/Corrections` were made by DV-Consulting and are not covered by this license.
