# JVC AutoCal Betterer Patch

One-time patcher for **JVC Projector Calibration Software 14 v2.0** that:
1. Unlocks **10%–50% test-pattern calibration windows** on the **JVC DLA-NZ500 & DLA-NZ700** (and across all calibration modes: Gamma, Color, Gamma+Color, Log — defaulting to **10%**).
2. Adds a dedicated **`ArgyllCMS`** button right next to `Spyder` on AutoCal's **Select Sensor** screen. Clicking it opens a meter setup dialog right inside AutoCal for **any ArgyllCMS-supported meter** (`i1Display Pro`, `Calibrite Display Plus HL`, `ColorMunki`, `i1Pro2/3`, `SpyderX/X2`, etc.) — auto-detecting connected meters and letting you configure mode (`-e/-p/-a`), `.ccss`/`.ccmx` correction, CIE observer, high-res mode, and live **Test Reading**.
3. Installs **ArgyllCMS automatically** (copies a bundled `ArgyllCMS\` folder next to `JvcAutoCalBettererPatch.exe` if present, or downloads the official Windows release from `argyllcms.com` automatically — no manual ArgyllCMS install required).

## How to Use

1. Run `JvcAutoCalBettererPatch.exe`.
2. Confirm your AutoCal 14 v2.0 folder (auto-detected) and checkboxes, then click **Apply Patch to AutoCal 14 v2.0** (automatic `.orig` backups are created before modifying anything).
3. Launch JVC AutoCal 14 normally:
   - On the **Select Sensor** screen, click the new **`ArgyllCMS`** button (next to `Spyder`).
   - In the **ArgyllCMS Meter Settings** dialog that pops up, pick your detected meter, mode (`Emissive / Screen -e` for 10% windows), `.ccss`/`.ccmx` correction file, and observer — then click **Connect Meter** (your choices are automatically saved in `%LocalAppData%\JvcAutoCalBettererPatch\argyll_config.json` for next time).
   - On the **Sensor Placement** screen, choose your preferred window size (defaults to **10%**).
4. Click **Restore Original AutoCal** in the patcher at any time to restore the original JVC binaries byte-for-byte.

## Sharing / Distribution

Keep these three files together in the same folder (or zip):
- `JvcAutoCalBettererPatch.exe`
- `ArgyllSensorBridge.dll`
- `dnlib.dll`

(Optionally include an `ArgyllCMS\` subfolder containing `spotread.exe` for offline use; otherwise the patcher downloads ArgyllCMS automatically from `argyllcms.com`.)

## Notes on Meter Drivers (Windows)

- **HID colorimeters** (`i1Display Pro`, `ColorMunki Display`, `Calibrite Display Plus HL`, `SpyderX`, `SpyderX2`): Plug-and-play on Windows — no driver installation required.
- **Spectrometers** (`i1Pro2`, `i1Pro3`, `ColorMunki Photo`): Require the ArgyllCMS USB driver (extracted into `<AutoCalDir>\ArgyllCMS\usb\`).
