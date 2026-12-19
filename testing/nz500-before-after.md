# JVC NZ500: patched AutoCal 14 v2.0 at a 100% vs a 10% window

Status: **done** (Dec 18, 21:42 – Dec 19, 14:50). Natural now holds **run W2's calibration** (white-target build, D65, saved Dec 19 14:43; see the last section). Before that it held run B's. Two extra runs, C and D, tested how to reach D65; see the end of this file. The projector and the Denon were turned off at 02:35.

Chart: [nz500-comparison.html](nz500-comparison.html). Raw numbers and files are in [data/](data/).

## Verdict

**The 10% window is clearly better.** With the same meter, CCSS, observer, targets and starting point, AutoCal run at a 10% window (B) beat the 100% window (A) on every measure HCFR takes at a 10% window:

- **Greyscale ΔE ITP:** average 4.12 → 1.22, max 7.99 → 2.01. A's 10–50% steps were too dark and bluish. B tracks within ~2 everywhere.
- **Gamma:** A averaged 2.53, with the dark end crushed (10% stimulus read 25% under target). B averaged **2.42**.
- **Colours at 100%:** average 1.99 → **0.83**, max 4.24 → 1.73. Blue went from 4.2 to 1.7.
- **Saturation sweeps:** average 2.88 → **0.92**. Every one of B's 30 points is under ΔE 2. A's blue (6.9 average) and red (3.5) were poor.
- **Peak white (10% window):** 153.8 → 139.8 cd/m². B gives up about 9% of light to get the white balance right at this window size.

Against the uncalibrated Init state, B cut greyscale ΔE from 7.56 to 1.22, colours from 5.00 to 0.83 and saturation from 5.47 to 0.92.

**Why A is worse.** On this projector and screen, a full field measures differently from a 10% window:
- **White at a full field:** 0.3084, 0.3210 at 137 cd/m², from AutoCal A's own closing sweep.
- **White at a 10% window:** 0.3181, 0.3344 at 154 cd/m², from HCFR after A.

A was calibrated and checked on a full field, so it is right for full-field content and off for typical content. B's AutoCal sweep and HCFR agree to 0.0004 in xy and 1 cd/m². That agreement also confirms the patched window really changed what AutoCal measured (W1).

**What still isn't on target in A and B** (fixed in run D, see below): white sits at about **6750–6820 K (xy ≈ 0.309, 0.323), not D65**. That is white ΔE ITP ≈ 1.0, Δxy 0.007, toward blue. AutoCal's own result screen reports the same CCT, and the Dec 14 run (old build) ended at the same place, so this is what AutoCal aims for, not a window or bridge effect. See follow-ups.

## Results (HCFR 4.3, i1 Display Pro + NZ500 CCSS, CIE 1931, 10% window, ΔE ITP)

| Metric | Baseline (Init) | After A (100% window) | After B (10% window) | Target |
|---|---|---|---|---|
| White xy | 0.3192, 0.3482 | 0.3181, 0.3344 | 0.3093, 0.3228 | 0.3127, 0.3290 |
| White ΔE ITP / Δxy | 2.9 / 0.0202 | 1.2 / 0.0076 | 1.0 / 0.0070 | < 1 |
| Average gamma | 2.16 | 2.53 | **2.42** | 2.40 |
| Greyscale ΔE, average / max | 7.56 / 13.10 | 4.12 / 7.99 | **1.22 / 2.01** | < 1 / < 2 |
| R / G / B ΔE | 6.3 / 4.1 / 9.8 | 2.0 / 1.6 / 4.2 | **0.3 / 0.3 / 1.7** | < 2 |
| C / M / Y ΔE | 3.0 / 4.9 / 4.0 | 0.9 / 2.0 / 2.0 | **1.0 / 0.9 / 0.6** | < 2 |
| Colours ΔE, average / max | 5.00 / 9.82 | 1.99 / 4.24 | **0.83 / 1.73** | |
| Saturation sweeps, average ΔE (R/G/B/C/M/Y) | 7.76 / 2.68 / 10.55 / 2.84 / 6.76 / 2.24 | 3.53 / 1.52 / 6.87 / 0.99 / 2.96 / 1.43 | **0.63 / 0.59 / 1.69 / 0.88 / 1.00 / 0.72** | < 2 |
| Peak white (cd/m²) | 168.5 | 153.8 | 139.8 | — |
| AutoCal result screen | — | 6823 K, Δu′v′ 0.001, gamma 2.4 | 6747 K, Δu′v′ 0.002, gamma 2.4 | |

Notes:
- **Baseline saturation sweep.** It was measured last (00:03, after Init was re-imported), with Init's own white re-measured so the ΔE is scored correctly. That repeat baseline matched the 22:12 one (white 0.3197, 0.3495 at 166.7 cd/m² vs 0.3192, 0.3482 at 168.5), so the Init import is repeatable and the projector was stable.
- **Restore check.** After B was restored from `0000-500_Natural_2026-1218-2355.cbd`, HCFR read white 0.3091, 0.3223 at 139.1 cd/m², greyscale ΔE 1.04 / 1.47, colours 0.92 / 1.71, gamma 2.42. That matches after B.
- **Black and contrast can't be compared.** The i1 Display Pro reads its own floor (XYZ 0.0053 / 0.0058 / 0.0056) for black in every run, in HCFR and in AutoCal's log. HCFR's contrast figures (29 010 / 26 488 / 24 072:1) only reflect white.
- **Baseline warm-up.** The baseline was taken 30.8 min after power-on (HA history). Everything else was over 35 min.

## Patched-AutoCal checklist

| # | Check | Result | Evidence |
|---|---|---|---|
| C1 | Connect warning appears only for real changes | **Pass** | No warning at either AutoCal connection (22:16, 23:09) or at the two backup imports. |
| C2 | Stopping a calibration halfway restores the picture and settings | Not tested | Not in this plan. |
| C3 | `spotread.exe` exits when AutoCal closes | **Pass** (×2) | `tasklist` showed no spotread after AutoCal closed at 23:02 and 23:56. |
| C4 | Result-screen CCT looks sensible | **Pass** | A 6823 K at xy 0.308, 0.321 (McCamy ≈ 6840 K); B 6747 K at 0.309, 0.322. |
| C5 | Restore makes AutoCal stock | Not tested | Not in this plan. The Dec 18 patch is still installed. |
| W1 | Window box on Install the Sensor; the choice takes effect | **Pass** | The box showed 100 / 25 / 10%, defaulting to 10%. A (100%) and B (10%) measured different whites in AutoCal's own sweep vs HCFR, exactly as a window change would. |
| M1 | Both runs pass the NZ500 CCSS to spotread | **Pass** | `data/A-autocal.log` and `data/B-autocal.log`: `spotread … -p -c 1 -X …JVC_DLA-NZ500_Laser100.ccss`. |
| L1 | Bridge errors | **None** | No ERROR or WARN in either run's log (161 and 158 readings). |

## Problems and observations

- **No patcher bugs found.** Both runs completed. The bridge log is clean, and the window, CCSS and observer settings did what they say.
- **AutoCal aims at about 6800 K, not D65** (both runs, and Dec 14). This is not caused by the window or the bridge, but it costs about ΔE 1 at white. Possible reasons worth checking in AutoCal's code: its white target, how "Reference Filter: Normal" is used, or a correction tied to the i1 Pro it thinks is connected.
- **The PC locked twice** while AutoCal waited on its result screen (about 22:58 and 23:52). Background clicks were refused and screenshots came back empty. Each time, SAVE had to wait for you. Keep-awake doesn't stop the lock.
- **HCFR files can't be saved directly into the worktree** (its path runs through `.claude`). They were saved to `JvcCalibrator\artifacts\measurements` and copied into `data/`.
- **SAVE is required.** SAVE on AutoCal's result screen writes the calibration to the projector's flash and makes the `.cbd`. Without it, the calibration isn't kept. Backup import writes the data to the projector too: B's restore measured identical. I haven't checked whether an imported backup survives a power cycle without a SAVE.

## Follow-ups

1. ~~Why AutoCal lands at ~6800 K~~: solved by runs C and D. AutoCal follows the colour profile's white with a constant offset of about −0.0040 / −0.0066 xy. A Create Profile with a Custom white of **0.3167, 0.3356** (Custom 4 → User 2) gave **6503 K, xy 0.3126, 0.3296**. Still to do: SAVE such a run and confirm it in HCFR.
2. Check that run B's restored calibration is still there after a projector power cycle (one HCFR white reading).
3. Optional: C2 (stop mid-run) and C5 (Restore makes AutoCal stock) from the original checklist.

---

## Run log (Dec 18–19)

- 21:42: projector on (Natural, HDMI2 PGenerator, 4096×2160p24). Light source at 557 h. HA history:
  - standby from 18:59:58;
  - `warming` at 21:42:07, `on` at 21:42:55;
  - no power cycle since.

  The `unavailable` gaps at 21:55–22:02 and from 22:15 are JVC Connect being disabled on purpose, not the projector going off: power came back `on` at 22:02:33, not `warming`. Warm-up from power-on was **30.8 min at the baseline** (22:12:57) and **35.5 min when AutoCal A started**.
- 21:55: snapshot of the pre-test settings (`data/00-state-before-test.txt`).
- 22:01: JVC Connect disabled. `0000-500_Init_2026-1208-0103.cbd` imported through AutoCal Settings → Import backup file. The progress bar ran to the end with no error. AutoCal closed and JVC Connect re-enabled.
- 22:04: through HA, Color Profile Auto → BT.709 and Gamma 2.2 → 2.4. Already set: 6500K, Dynamic Control Off, Light High, aperture 0, and every gain, offset and picture control at 0.
- 22:12: **baseline** measured in HCFR 4.3 (`data/0-baseline.chc`, `data/0-baseline.csv`). White moved from your 21:52 check (0.3090, 0.3186, 140 cd/m², the Dec 14 calibration) to 0.3192, 0.3482 at 168 cd/m², which confirms the Init data went in.
- 22:15: HCFR closed and JVC Connect disabled.
- 22:16: AutoCal opened. **No connect warning (C1).** ArgyllCMS dialog settings: i1 DisplayPro port 1, Projector mode, correction "JVC DLA-NZ500 - Laser 100", CIE 1931 2°, luminance scale 1.00. spotread started with `-p -c 1 -X …JVC_DLA-NZ500_Laser100.ccss` (M1 for A).
- 22:17: Install the Sensor screen showed the 100 / 25 / 10% box at 10%; **100% selected** (W1). The Picture Mode Settings screen showed SDR / Natural / BT.709 / 6500K / 2.4 / Aperture 0 / LD Power 100 / Reference meter emulating **OFF** / Calib Result Individual. **AutoCal A started at 22:17:36.**
- 22:39–22:45: no readings while AutoCal changed the LD current. The Dec 14 run had the same pause. Readings resumed at 22:45.
- 22:57:50: "Log after calibration" finished. The bridge's last 100% white was xy 0.3084, 0.3210 at 137.1 cd/m².
- Result screen for **A**:

  | | Value |
  |---|---|
  | Sensor | i1 Pro2 (the bridge stands in for it) |
  | Gamma | 2.4 |
  | White (100%) | 6823 K, Δu′v′ 0.001, xy 0.308, 0.321 |
  | Grey (50%) | 6794 K, Δu′v′ 0.003 |
  | R | 0.634, 0.331, L 0.218 |
  | G | 0.298, 0.592, L 0.722 |
  | B | 0.150, 0.062, L 0.079 |
  | C | 0.222, 0.318 |
  | M | 0.314, 0.152 |
  | Y | 0.417, 0.500 |

  C4: the CCT matches the xy (McCamy gives about 6840 K). **AutoCal aims at about 6820 K, not 6500 K**, the same as on Dec 14 (0.3096, 0.3240). This is worth explaining from AutoCal's target code later.
- SAVE (from `resultCalib.doSave_LEO3`) writes the calibration to the projector's flash (`writeEachP1ToSPIROM_4K`), saves the colour data, and writes a `.cbd` and a `.clog` to Documents.
- 23:00: **blocked before SAVE.** Full-screen capture came back empty, and background clicks were refused as "user input in progress". `CredentialUIBroker` (a Windows credential prompt) has been running since 22:18:41. I didn't touch it and alerted your phone through HA.
- 23:01: you unlocked the PC and I clicked SAVE (reached 100%). It wrote `0000-500_Natural_2026-1218-2301.cbd` (copied to `data/A-result.cbd`) and showed "Calibration has been finished". Going back from the result screen closed AutoCal, and **spotread.exe exited with it (C3)**. JVC Connect re-enabled. The HA menu settings were unchanged: Natural / BT.709 / 6500K / 2.4 / Dynamic Control Off / all 0.
- 23:03–23:08: **After A** in HCFR, measured into a copy of the baseline file so every setting matched (`data/A-after.chc`, `A-after.csv`, `A-after-sat.csv`). Saturation sweeps ran with HCFR's "saturation levels = 4" (0/25/50/75/100) at stimulus 100%.
- 23:09: HCFR closed and JVC Connect disabled. AutoCal opened; **again no connect warning (C1)**. ArgyllCMS settings identical; spotread started with `-X …NZ500…ccss` (M1 for B). Install the Sensor defaulted to **10%** and I left it there (W1). Picture Mode Settings identical to A. **AutoCal B started at 23:10:46.**
- 23:51: B finished; no ERROR or WARN in the A or B bridge logs. Result screen for **B**:

  | | Value |
  |---|---|
  | Gamma | 2.4 |
  | White (100%) | 6747 K, Δu′v′ 0.002, xy 0.309, 0.322 |
  | Grey (50%) | 6876 K, Δu′v′ 0.004 |
  | R | 0.633, 0.331 |
  | G | 0.298, 0.591 |
  | B | 0.151, 0.063 |
  | C | 0.222, 0.320 |
  | M | 0.316, 0.154 |
  | Y | 0.416, 0.499 |

  AutoCal's own closing sweep: white 0.3094, 0.3224 at 140.7 cd/m² (A: 0.3084, 0.3210 at 137.1).
- The meter's black floor reads XYZ 0.0053/0.0058/0.0056 (xy 0.3187, 0.3478) in every AutoCal log-after and every HCFR 0% reading. Black can't be told apart between runs with this meter.
- 23:52: PC locked again before SAVE; phone alerted.
- 23:55: you unlocked the PC and clicked SAVE. It wrote `0000-500_Natural_2026-1218-2355.cbd` (copied to `data/B-result.cbd`). AutoCal closed; **spotread exited (C3)**. JVC Connect re-enabled.
- 23:56–00:01: **After B** in HCFR (`data/B-after.chc`, `B-after.csv`, `B-after-sat.csv`).
- 00:01: JVC Connect disabled. Init re-imported through AutoCal Settings → Import backup file.
- 00:03–00:06: baseline saturation sweep, then Gray scale and colors again so the ΔE is scored against Init's own white (`data/0-baseline-sat.chc`, `0-baseline-sat.csv`).
- 00:07–00:09: **run B restored** from `0000-500_Natural_2026-1218-2355.cbd` through Import backup file. The first attempt had the previous path left in the file-name box; I cleared it before opening. AutoCal closed and JVC Connect re-enabled.
- 00:10–00:11: restore check in HCFR (`data/B-restored-check.chc`). It matches after B (see Results).
- 00:12: HCFR closed, full-screen control released.

## Appendix: plan as agreed

Build under test: the Release build of `main` @ adf347c (PR #2), from
`.claude/worktrees/jvc-autocal-patch-review-5987b9/JvcAutoCalBettererPatch/bin/Release/net48/` (built Dec 18 16:37).

### Test design

Every measurement uses the same yardstick: **HCFR, 10% window from PGenerator, i1 Display Pro + `JVC_DLA-NZ500_Laser100.ccss`, CIE 1931 2°**, against Rec.709, D65 and gamma 2.4.

Revised plan (Dec 18, 20:15). The question is: **does the 10% window beat the 100% window when everything else is the same?** Both AutoCal runs use the NZ500 CCSS. The only difference between them is the window size.

| Step | What | Window | Output |
|---|---|---|---|
| 0 | Re-patch AutoCal with the Dec 18 build: **done 20:11** (installed `ArgyllSensorBridge.dll` matches the build's MD5) | — | — |
| 1 | Load `0000-500_Init_2026-1208-0103.cbd` with AutoCal "Import backup file". Set Natural to its defaults through HA: BT.709, 6500K, Gamma 2.4, Dynamic Control Off, every picture adjustment at 0 | — | HA state snapshot |
| 2 | *(optional)* **Baseline**: HCFR measurement of the uncalibrated defaults | 10% | `data/0-baseline.chc` |
| 3 | **AutoCal A**: Gamma + Color, Natural, bridge with i1 Display Pro + NZ500 CCSS, emulation off | **100%** | `data/A-autocal.log` |
| 4 | **After A**: HCFR measurement | 10% | `data/A-after.chc` |
| 5 | Read back the HA picture settings and check they match A's start. No Init reload: AutoCal bypasses the previous calibration while it measures (see below). A's result is kept in the `.cbd` backup AutoCal saves on connect | — | HA state snapshot |
| 6 | **AutoCal B**: same as A | **10%** | `data/B-autocal.log` |
| 7 | **After B**: HCFR measurement | 10% | `data/B-after.chc` |
| 8 | Comparison chart and write-up | | this file + chart |

Added at 22:35: After A and After B also get **saturation sweeps** for R, G, B, C, M and Y, in 25% steps (0/25/50/75/100%) at 100% stimulus. They go in the same HCFR file, measured after "Gray scale and colors". The baseline has none. **Agreed 22:50: do it at the end.** After After B: re-import Init, re-apply the step 1 HA settings, measure only the saturation sweeps (`data/0-baseline-sat.chc`), then restore run B's calibration from AutoCal's post-calibration backup. Check after run A that such a backup gets written.

Each HCFR measurement covers:
- greyscale 0–100% in 10% steps;
- R, G, B, C, M and Y at 100%;
- peak white.

Results are read from HCFR's views, kept as screenshots and saved as `.chc` files.

### Handoffs between apps

- **The meter can be held by only one program at a time.** HCFR must release it (or close) before AutoCal connects. AutoCal must close, and `spotread.exe` must exit, before HCFR measures. The second also tests checklist C3.
- **HA JVC Connect** (entry `JVC NZ500`, `jvc_connect`) is **disabled** before each AutoCal connection and **re-enabled** after AutoCal closes. Settings changes go through HA only while AutoCal is closed.
- I read back the HA picture settings before each HCFR run and after each AutoCal run, so every result has a recorded state.

### Fixed conditions (recorded at step 1, unchanged afterwards)

- Picture mode: Natural.
- Light power: _unchanged from current_.
- Dynamic Control: Off.
- Lens aperture: unchanged.
- Projector warmed up for ≥ 30 min before step 2.
- Meter: not moved after you place it, aimed at the centre, which the 10% and 100% windows share.
- PGenerator input stays selected throughout. AutoCal uses the projector's internal patterns.

### What I will not do

- Type any projector or other password. If AutoCal or anything else asks for one, I stop and wait for you.
- Click a UAC or other admin prompt.
- Touch the `09040575_*` backups, or any setting outside the projector, AutoCal, the patcher, HCFR and the JVC Connect integration.
- Commit or push.

### If something goes wrong

- Stop and leave the projector as it is.
- Write down what happened and leave it here under "Problems".
- Re-enable JVC Connect, close AutoCal so the meter is free, and wait for you.
- Restore points: AutoCal saves a fresh `0000-500_*.cbd` backup on connect. `0000-500_Natural_2026-1214-2210.cbd` is the state before this test.

### Why B needs no reset (read from stock AutoCal 14 v2.0, `doCalib.DoCalib_SCORPIO`)

Before the first measurement, AutoCal calls `setBypass()`. That function does two things:
- sends `sendN` through `sendN_Comp`;
- bypasses the colour-temperature correction block through `setCTCBypass_Leo3`, which writes register 384.

AutoCal also turns Dynamic Control off and forces CEDIA mode. Gamma is measured with its own `setTestPattern_leo3` patterns, and colour with the projector's CMS test patterns (`showTestPatternCMSControl`). `resetBypass()` runs only after the "Log after calibration" sweep.

So AutoCal measures the projector's native, uncorrected output (near what High Bright shows), whatever an earlier calibration left behind. Run B therefore does not start from A's result.

### State found before testing (Dec 18)

- The installed patch was the **Dec 8 build**, which predates PR #1 and PR #2. That is why step 0 exists.
- Bridge config before the test:
  - meter: i1 Display Pro, projector mode;
  - CCSS: NZ500 Laser100;
  - observer: 1931_2.
- The last AutoCal run (Dec 14, old build, 1931) ended with greyscale white at about xy 0.3096, 0.3240, which is Δu′v′ ≈ 0.003 from D65, on the magenta side. Peak was about 140 cd/m².
- Projector: standby at 20:05 per HA.

## Follow-up: where AutoCal's ~6800 K white comes from (code, Dec 19 00:20)

Read from stock AutoCal 14 v2.0 with dnlib:
- **Gamma** (`AppControl.makeP1Data`): each channel's measured ramp (`measureVal_GR/GG/GB`) is splined and normalised to its own maximum against `targetLUT`. This stage doesn't set white.
- **Colour** (`doCalib.DoCalib_SCORPIO` → `readMatrixFromSAX` → `makeM2Data` → `makeM0Data`): AutoCal reads the projector's own target matrix for the selected colour profile into `dataM1`, then sets `dataM2 = inverse(measured primaries) × dataM1`. The result lands on the white inside JVC's matrix for that profile. No 6500 K or D65 constant is involved.
- The only D65 constants in AutoCal are in **Create Profile** (`createProfile..ctor`: d50, d55, **d65 = 0.3127, 0.329**, d75, d93, illuminants A/B/C/E, d63 = 0.314, 0.351). There you pick primaries and a white, and `makeColorProfile` writes a `.prof` that can be imported into a Custom profile slot.
- Measured result: the Dec 14 run, A and B all end at xy ≈ 0.309, 0.322–0.324 (≈ 6750–6820 K). JVC's BT.709 matrix on the NZ500 therefore carries that white. It is offset from D65 toward blue and magenta, the same direction as the usual laser white offset for CIE 1931 meters, so it is probably deliberate.
- **Plan for run C:** a Create Profile with HDTV primaries and a D65 white, imported into a Custom slot and selected in Natural, then AutoCal at 10% with the NZ500 CCSS, then HCFR.

## Run C (D65 target), log

- 00:22: Create Profile: HDTV primaries (0.640/0.330, 0.300/0.600, 0.150/0.060), Color Temp preset **D65 (0.3127, 0.3290)**, Gamma 2.4, Filter Type Normal. The name must be under 10 ASCII characters, so it's "D65BT709". Saved as `Documents\20261219-D65BT709-g24.prof` (copy at `data/C-D65BT709-g24.prof`).
- 00:25–00:30: Import → Color Profile (*.prof) → slot **Custom 4** → START. The write took about 4 minutes, after which the slot was named "D65BT709".
- 00:31: **Natural won't take a Custom profile.** `PMPR` custom4 and custom1 both got "no ACK", while re-sending gamma got an ACK. JVC allows Custom profiles only in the User modes. User 1 is named "Max Con." (yours), so I left it alone and used **User 2 ("SDR 2", HA `sdr2`)**. Its starting state: BT.709 / 6500K / Gamma 2.4 / Light High / Dynamic Control Off / aperture 0 / all adjustments 0 / Enhance 5, the same as Natural. Then I set Color Profile → custom4 (ACK, verified).
- 00:35: the first AutoCal C attempt stopped at Picture Mode Settings. It showed User 2 really at **7500K / Gamma 2.2 / LD Power 46**: HA's first read after the mode switch was stale. I backed out without starting; spotread closed with AutoCal.
- 00:39: a fresh HA read confirmed User 2's original settings: **Color Temp 7500K, Gamma 2.2, Light Power Mid (LD 46)**, Dynamic Control Off, aperture 0, all adjustments 0, Enhance 5. **Restore these to put User 2 back.**
- 00:40: set User 2 to Color Temp 6500K, Gamma 2.4, Light Power High (all verified). Color Profile stays on Custom 4 (D65BT709).
- 00:42:27–01:22: **AutoCal C** (User 2, Custom 4 = D65BT709, 10% window, NZ500 CCSS, emulation off). The bridge log is clean (`data/C-autocal.log`). AutoCal's closing sweep put white at **xy 0.3081, 0.3222, 139.6 cd/m²**, the same as B (0.3094, 0.3224). Result screen (`data/C-result-screen.jpg`): **6825 K, Δu′v′ 0.002**, grey 7003 K, primaries the same as B.
- 01:24: the PC was locked, so C couldn't be SAVEd and couldn't be measured in HCFR. You stopped the shutdown, and C was later left unsaved (it matches B).
- **What C shows:** a D65 profile white gives the same white as the built-in BT.709. That fits two explanations: AutoCal ignores the profile white, or it honours it with a constant offset. Built-in BT.709 presumably carries D65 too, so C can't tell them apart.
- 01:28: tried Settings → Color Calibration → "Calibrator Mode". It adds "Reference LD Power", and calibration then refuses with "Calibrator Mode cannot be selected" on this projector. Set back to Standard Mode.

## Run D (pre-offset white), log

- 01:31: Create Profile with HDTV primaries, Color Temp **Custom, x 0.3167, y 0.3356** (D65 plus the A/B/C miss of −0.0040 / −0.0066), Gamma 2.4, name "D65OFFSET". Saved as `Documents\20261219-D65OFFSET-g24.prof` (copy at `data/D-D65OFFSET-g24.prof`). Imported into **Custom 4**, replacing D65BT709 (01:32–01:36).
- 01:38:25: **AutoCal D** on User 2 (Custom 4 = D65OFFSET, 6500K, Gamma 2.4, LD 100, aperture 0), 10% window, NZ500 CCSS, emulation off. The bridge log for D starts at line 1635. A YouTube video playing in Chrome is keeping the PC from locking.
- **Prediction:** if AutoCal honours the profile white, D's white lands near 0.3127, 0.3290. If it ignores it, D's white lands at ≈ 0.308, 0.322 again.
- 02:18: D finished; the bridge log is clean (`data/D-autocal.log`, 157 readings). AutoCal's closing sweep (10% window):

  | Stimulus | xy | Y (cd/m²) |
  |---|---|---|
  | 10% | 0.3034, 0.3350 | 0.71 |
  | 20% | 0.3078, 0.3341 | 4.32 |
  | 30% | 0.3076, 0.3318 | 11.93 |
  | 40% | 0.3102, 0.3327 | 24.42 |
  | 50% | 0.3102, 0.3299 | 42.22 |
  | 60% | 0.3110, 0.3300 | 67.94 |
  | 70% | 0.3116, 0.3285 | 98.94 |
  | 100% | **0.3126, 0.3296** | **139.9** |

  Result screen (`data/D-result-screen.jpg`): **6503 K, Δu′v′ 0.004, xy 0.313, 0.330**; grey (50%) 6609 K, Δu′v′ 0.006. The primaries are the same as B and C (R 0.633, 0.331; G 0.298, 0.590; B 0.151, 0.063).
- **Verdict on the offset: it works.** AutoCal does honour the profile white, minus a constant shift of about −0.0040 / −0.0066 in xy on this projector with this meter and CCSS. Pre-offsetting the Create Profile white by that amount lands white on D65 (Δxy ≈ 0.0006 at 100%). The low end (10–30%) still sits a little green and blue of target, as in B.
- 02:20: the PC locked again before SAVE (background clicks refused; full-screen control had lapsed and I didn't re-ask). Phone alert sent: 10 minutes to unlock, otherwise I turn off the projector and the Denon as instructed.
- 02:31: no unlock, so I shut down as instructed. JVC Connect couldn't reach the projector while AutoCal held its connection. I asked AutoCal (which I had started) to close: the window went but the process stayed, so I ended it. **spotread.exe exited with the forced quit too** (the patch's crash/force-quit cleanup works). After reloading JVC Connect: `script.theater_jvc_power` (power off) → projector `cooling` at 02:35:36; `media_player.home_theater_receiver` → off at 02:35:35.

### State left behind (Dec 19, 02:36)

- Projector: off, last on **User 2**. Run D was **not saved**, so what User 2 shows next time depends on what the projector kept in flash.
- **Natural** holds run B's calibration (restored at 00:09 and checked).
- **Custom 4** colour profile slot = "D65OFFSET" (written by Import, so it persists). User 2's menu settings are now Custom 4 / 6500K / Gamma 2.4 / Light High; originally BT.709 / 7500K / 2.2 / Mid.
- AutoCal Settings: back on Standard Mode.
- To keep a D65 calibration: open AutoCal with User 2 selected, run Gamma + Color at a 10% window with the NZ500 CCSS, **click SAVE**, then confirm in HCFR.

## Run D2 (D repeated and saved, Dec 19 morning)

- 08:42: projector on (HA). 09:42:50: **AutoCal D2**, same as D (User 2, Custom 4 = D65OFFSET with profile gamma 2.4, 6500K, Gamma 2.4, LD 100, aperture 0, 10% window, NZ500 CCSS, emulation off). Warm-up 60 min. Bridge log clean (`data/D2-autocal.log`, 151 readings).
- AutoCal's closing sweep: white **0.3137, 0.3306 at 141.2 cd/m²**. Result screen (`data/D2-result-screen.jpg`): **6440 K, Δu′v′ 0.004, xy 0.314, 0.331**; grey 6442 K. Run to run, D and D2 differ by about 0.001 xy.
- 10:24: you unlocked the PC and I clicked SAVE (100%, "Calibration has been finished"). It wrote `0000-500_SDR2_2026-1219-1024.cbd` (copy at `data/D2-result.cbd`). AutoCal and spotread closed; JVC Connect re-enabled.
- 10:29–10:33: **After D2** in HCFR (`data/D2-after.chc`, `D2-after.csv`, `D2-after-sat.csv`):

  | Metric | After B (Natural, BT.709) | After D2 (User 2, D65OFFSET) |
  |---|---|---|
  | White xy | 0.3093, 0.3228 | **0.3137, 0.3311** |
  | White ΔE ITP / Δxy | 1.0 / 0.0070 | **0.3 / 0.0023** |
  | Average gamma | 2.42 | **2.65** |
  | Greyscale ΔE, average / max | 1.22 / 2.01 | **6.77 / 12.88** (luminance; Δxy ≤ 0.0064) |
  | Colours ΔE, average / max | 0.83 / 1.73 | 0.79 / 2.97 (blue −5.8% luminance) |
  | Saturation sweeps, average | 0.92 | 3.78 (R 5.21, B 9.38, M 4.68: their low-luminance points read 12–26% dim) |
  | Peak white | 139.8 | 140.1 |

- **Verdict on D2:** the white-point fix works and is confirmed in HCFR (ΔE 0.3). But the greyscale in this User 2 / Custom profile setup is far too dark at the low end: 10% reads −45%, gamma 2.65. AutoCal saw it as well: its D and D2 sweeps start about 30% darker than B's, and its result screen shows gamma "–" with the curve below target.
- **Likely cause:** the Create Profile **Gamma** field. I set it to 2.4 instead of the 2.2 default. If the projector decodes the profile at 2.4 while its gamma tables assume 2.2, the result is about 2.4 × 2.4 / 2.2 ≈ 2.62, close to the 2.65 measured. **Next test (D3):** the same offset white with profile Gamma left at 2.2.

## White-target build: runs W1 and W2 (Dec 19 afternoon)

The patch now has a **White target** option (branch `claude/white-target`, not merged). A run with no saved correction measures where AutoCal's white lands. Later runs show AutoCal corrected readings during the gamma and colour stages only, so it calibrates to the target. The log sweeps and the result screen always get the real readings. Built and installed at 13:32 (bridge MD5 `D8A51E68…`).

- 12:44 projector on. 13:33 through HA: Natural (BT.709, 6500K, Dynamic Control Off), Light Power Mid → **High** (B's setting). JVC Connect disabled. AutoCal showed Natural / BT.709 / 6500K / 2.4 / LD 100 / aperture 0 / emulation off.
- **W1, Color only** (AutoCal Settings → Calibration Type "Color", 10% window, NZ500 CCSS, White target on with nothing saved): 13:37:52–13:56:57, **19 minutes**. The closing sweep put 100% white at **x 0.3093, y 0.3232 (6747 K)**, the same as B's full Gamma + Color run (0.3093, 0.3228). So a Color-only run is enough to measure the miss. The end-of-run dialog offered to save it as the correction, and I saved it. W1 wasn't SAVEd to the projector. Log: `data/W1-coloronly-autocal.log`.
- **W2, Gamma + Color with the correction**: 13:59:40–14:40:34, 41 minutes. Correction matrix `[0.99831 -0.00351 0.01062; 0.00149 0.99374 0.00445; 0.00353 -0.01260 1.05257]` (it shows AutoCal about 5% more blue). The closing sweep (real readings) put white at **x 0.3120, y 0.3281 (6551 K)**, 0.0009 off D65, so no refine dialog. The result screen said **6549 K, Δu′v′ 0.003**. Clicked SAVE at 14:43, giving `0000-500_Natural_2026-1219-1443.cbd` (copy `data/W2-result.cbd`). Log: `data/W2-corrected-autocal.log`.
- The primaries in W2's closing sweep match W1's to 0.001, so the correction moved white without moving the primaries.
- **Calibration curtain:** `tools/calibration-curtain.ps1` blacked out the laptop's OLED and nudged the mouse every 4 minutes. Windows didn't lock during either run. Before this, the MyASUS OLED Care screen saver locked it about 30 minutes after the last input.
- 14:45–14:50: **After W2** in HCFR (`data/W2-after.chc`, `W2-after.csv`, `W2-after-sat.csv`). JVC Connect re-enabled.

  | Metric | After B (no correction) | **After W2 (white target)** | Target |
  |---|---|---|---|
  | White xy | 0.3093, 0.3228 | **0.3118, 0.3278** | 0.3127, 0.3290 |
  | White ΔE ITP / Δxy | 1.0 / 0.0070 | **0.2 / 0.0014** | < 1 |
  | Average gamma | 2.42 | **2.43** | 2.40 |
  | Greyscale ΔE, average / max | 1.22 / 2.01 | **1.03 / 2.25** | < 1 / < 2 |
  | R / G / B ΔE | 0.3 / 0.3 / 1.7 | 0.3 / 0.6 / **2.6** | < 2 |
  | C / M / Y ΔE | 1.0 / 0.9 / 0.6 | 0.2 / 0.6 / 0.3 | < 2 |
  | Colours ΔE, average / max (incl. white) | 0.83 / 1.73 | **0.68** / 2.56 | |
  | Saturation sweeps, average (R/G/B/C/M/Y) | 0.92 (0.63/0.59/1.69/0.88/1.00/0.72) | **0.71** (0.50/0.48/1.94/0.31/0.66/0.35) | < 2 |
  | Peak white (cd/m²) | 139.8 | **143.9 (+2.9%)** | — |
  | AutoCal result screen | 6747 K | **6549 K** (real readings) | |

- **Verdict:** the white-target build does what it was built for. Natural on the built-in BT.709 now lands on D65 (ΔE 0.2), with no Custom profile, no User mode and no hand trimming. The greyscale, the secondaries and the saturation sweeps all improved, and peak white went *up* 2.9% rather than down. AutoCal's result screen matches HCFR. The 10–30% steps still sit a little blue and green of target (ΔE 1.7–2.3), as in B.
- **Still to look at:** blue reads 3.3% dim at 100% (ΔE 2.6, B had +1% and 1.7), and 3–5% dim across the blue saturation sweep. D2 showed the same thing more strongly (−5.8%). It may be the projector's own blue/white non-additivity when white is pulled warmer.

## AutoCal's target, read from the projector (run W3, Dec 19 16:01–16:20)

A logging-only hook (`TargetMatrixLog`, end of `AppControl.makeM0Data`) wrote AutoCal's colour matrices to the bridge log during a Color-only run in Natural with the saved white correction. The run was **not SAVEd**: W2 stays in the projector's memory. Log: `data/W3-coloronly-matrixlog.log`.

- **M1, the target the projector hands AutoCal for BT.709 / 6500K, is diagonal: 0.95032, 1.00000, 1.08887** (raw `1E69 2000 22D8`, signed / 8192). That's the XYZ of **D65** (0.95047, 1, 1.08883) at the projector's 1/8192 resolution: **x 0.3127, y 0.3290**. The target white is exactly D65, with no offset.
- M1 carries **no primaries**. The BT.709 gamut is applied by another stage of the projector that AutoCal doesn't read. AutoCal's job is only the white: M2 = inverse of the native primaries it measures (normalised to their summed Y), and M0 combines M1 and M2.
- `makeM0Data` ran **four times, once per laser-current step** of the colour stage. Each time M1 was the same and M2 was different. The native white measured at each step shifts a lot:

  | LD step | Native white Y | Native white xy | Z/Y |
  |---|---|---|---|
  | 1 | 130.0 | 0.3303, 0.4033 | 0.660 |
  | 2 | 156.2 | 0.3236, 0.3889 | 0.739 |
  | 3 | 96.4 | 0.3372, 0.4181 | 0.585 |
  | 4 | 58.5 | 0.3439, 0.4323 | 0.518 |

  The brighter the laser, the bluer the native white (blue laser plus yellow phosphor). AutoCal stores one M2 per step, and the projector picks or blends them for the laser power in use.
- **So the ~6750 K miss isn't the target.** AutoCal aims at exact D65 and lands off it. The most likely place for that error is how the per-laser-step M2s map onto the laser power actually used at playback (LD Power 100 / High). Not verified.
- The closing sweep of this run (with the correction) put white at 0.3122, 0.3278 (6542 K), and the result screen said 6541 K. That's a repeat of W2 within 0.0003.

## What AutoCal uploads: the gamma tables and colour matrices (decoded Dec 19)

From AutoCal 14 v2.0's code (`makeP1Data`, `initTargetLUT_ZEUS`, `gammaCalib_leo3`, `FileIO.SaveCaribData`), checked against the saved `.cbd` files. Decoder: `tools/decode_cbd.py`.

- **Gamma stage measurements:** each channel on its own, at 33 levels (Gamma Step "Quality" = `GAMMASTEP_33`: 8-bit 0, 8, 16 … 248, 255, sent as 12-bit). "Normal" is 17 levels and "Speed" 9.
- **Gamma tables (P1):** three tables, `p1Red`, `p1Green`, `p1Blue`, of **4096 entries each, 16-bit values (0–65535) = panel drive**. For each entry, AutoCal splines the channel's 33 readings, normalises them to that channel's own maximum, and stores the lowest drive whose output reaches the entry's target. They are uploaded in "Send gamma data to projector" and written to flash by SAVE.
- **The table index is linear light, not a gamma curve.** The 2.4 gamma comes from the colour profile's own tables, upstream. The index runs in two segments:
  - 0–2048: L = i / 262144, covering the darkest 0–0.78% of light in very fine steps.
  - 2049–4095: L = ((i − 2111)·32 + 2048) / 65536, covering 0.1–100% in steps of 0.05%.

  The two segments agree exactly where they overlap (entry 2049 = entry 256, 2050 = 384, 2060 = 1664).
- **Where HCFR's greyscale steps fall** (assuming the 2.4 gamma upstream): 10% → L 0.40% → entry ≈ 1040; 20% → 2.1% → ≈ 2090; 30% → 5.6% → ≈ 2161; 50% → 19% → ≈ 2434; 100% → 4095. So the 10–30% steps that lean blue sit in entries ~1000–2200, and editing those entries per channel would change exactly that region.
- **W2's tables, sampled** (drive as a fraction of full):

  | Linear light | R | G | B |
  |---|---|---|---|
  | 0.39% (~10% stim.) | 0.077 | 0.069 | 0.066 |
  | 3.1% (~24%) | 0.196 | 0.172 | 0.162 |
  | 17% (~48%) | 0.440 | 0.395 | 0.373 |
  | 51% (~76%) | 0.736 | 0.706 | 0.677 |
  | 100% | 1 | 1 | 1 |

  The shape is the inverse of a roughly 2.2 native panel response (0.59 drive → 32% light).
- **Colour matrices (M2):** four 3×3 matrices, one per laser-current step, signed / 4096. Compared with B, W2's blue output term is about 4–5% lower in every bank (1.367 vs 1.434 in bank 1). That's the white-target correction showing up as less blue, as intended. The gamma tables differ by only ~1% between B and W2.
- **`.cbd` layout:** 128-byte header; low bytes of R, G, B tables (3 × 4096); high bytes (3 × 4096); M2 low then high bytes (36 values); a 9-value "free point" matrix (zeros here). The profile's own tables, `l2ip` (4096 per channel, 1D) and `l2pro` (4913 = 17³ per channel, a 3D table), aren't in the `.cbd`; they belong to the colour profile.

## Internal patterns vs HDMI: there is no gap, only a bypass (run X1, Dec 19 16:41–16:47)

Same projector state, minutes apart: an AutoCal **Log-only** sweep (its internal patterns, 10% window; `data/X1-logonly-autocal.log`), then HCFR over HDMI (PGenerator, 10% window; `data/X1-hdmi.chc`). The projector was in whatever state the unsaved W3 run left it.

| Patch | AutoCal Log-only (internal) | HCFR (HDMI) | AutoCal's closing sweep inside a calibration run (W3) |
|---|---|---|---|
| Red | 0.6408, 0.3288 | 0.6403, 0.3294 | 0.6337, 0.3313 |
| Green | 0.2990, 0.5962 | 0.2995, 0.5980 | 0.2980, 0.5901 |
| Blue | 0.1489, 0.0578 | 0.1488, 0.0581 | 0.1505, 0.0632 |
| Cyan | 0.2240, 0.3278 | 0.2240, 0.3276 | — |
| Magenta | 0.3209, 0.1530 | 0.3206, 0.1529 | — |
| Yellow | 0.4187, 0.5040 | 0.4186, 0.5044 | — |
| White | 0.3116, 0.3274 (144.5) | 0.3117, 0.3279 (144.1) | 0.3122, 0.3278 |
| ~12.5% / 10% grey | 0.3137, 0.3251 | 0.3135, 0.3241 | (W2: 0.3082, 0.3359) |
| 25% / 20% grey | 0.3131, 0.3240 | 0.3138, 0.3246 | (W2: 0.3070, 0.3351) |
| 50% grey | 0.3128, 0.3268 (26.97) | 0.3131, 0.3274 (26.67) | (W2: 0.3103, 0.3295) |

- **AutoCal's internal patterns and HDMI agree** to about 0.0005 in xy for every primary, secondary, white and grey, and to about 1% in luminance. The "internal vs HDMI" difference I described earlier doesn't exist.
- **What differs is AutoCal's closing sweep during a calibration run.** In `DoCalib_SCORPIO`, `setBypass()` runs at the start (colour-temperature correction bypassed; see the next section) and `resetBypass()` only runs *after* "Log after calibration". So the closing sweep, and the result screen built from it, measure the projector in bypass, not as you watch it. A Log-only run doesn't calibrate, so it measures the normal state.
- **So the low-end tint and blue's position come from stages AutoCal bypasses while it calibrates.** It fits its gamma tables and colour matrices in bypass, then switches those stages back on, and they move the primaries and the low greys. White at 100% is about the same either way, which is why the white target, learned from the bypassed sweep, still worked.
- **This means AutoCal can measure the real state itself.** A sweep after `resetBypass()` (as Log-only does) sees exactly what HCFR sees over HDMI. A correction loop needs no HCFR.
- HCFR greyscale this time: average ΔE 1.28, max 2.62; colours 0.68, max 2.51 (blue −3.5% luminance). The steps were still 11-point; my 21-point choice didn't apply to "Gray scale and colors".

## What AutoCal's bypass actually switches (code + measurements, Dec 19)

- `setBypass()` / `resetBypass()` each run the same four steps: `setToCompatible()` (switch the LAN link to JVC's internal "Compatible" command set), `sendN_Comp()` (send command `N`), the CTC switch, and `setToCEDIA()` (back to the standard CEDIA command set).
  - `sendN_Comp` is identical on the way in and out, so it isn't a picture stage. It's a link-level command, and I was wrong to call it one earlier.
  - **The only picture change is the CTC switch:** `setD01` writes **register 384 = 1** to bypass the projector's **colour-temperature correction (CTC)** and **384 = 0** to restore it. AutoCal never reads or writes CTC's contents; it only switches it off while it measures.
- **What CTC does on this projector**, from AutoCal's own sweeps with CTC off (W3's closing sweep) and on (X1 Log-only). Expressed in the calibrated primaries' RGB:
  - **Grey levels, CTC on ÷ CTC off, per channel:**

    | Level | R | G | B |
    |---|---|---|---|
    | 12.5% | 0.91 | 0.73 | 0.86 |
    | 25% | 0.94 | 0.77 | 0.88 |
    | 37.5% | 0.93 | 0.82 | 0.91 |
    | 50% | 0.99 | 0.91 | 0.95 |
    | 75% | 0.98 | 0.96 | 0.99 |
    | 100% | 0.99 | 1.00 | 1.00 |

    So CTC applies **per-channel curves that depend on level**: it cuts green hardest in the dark and mid greys, cuts red and blue less, and leaves 100% almost alone.
  - **Primaries:** CTC also mixes the channels by about 1% (`[0.989 −0.003 0.000; −0.008 0.982 −0.010; −0.003 −0.011 0.997]`). That's enough to move red from x 0.634 to 0.641 and blue's y from 0.063 to 0.058.
  - **Net effect:** AutoCal calibrates the low greys slightly green (y ≈ 0.336, CTC off); CTC then pulls them past neutral to slightly blue (y ≈ 0.324) and a little darker. These are the residual low-end and blue errors HCFR sees.
- **Most likely contents:** the Color Temp 6500K preset's own correction, which JVC keeps out of the measurement so it can be applied on top. This is inferred: AutoCal never touches it.
- **Caveat:** the CTC-off and CTC-on sweeps come from two runs (W3 and X1) of the same calibration. A cleaner test is two sweeps of one calibration, CTC off then on.

## CTC at 7500K vs 6500K (run X2, Dec 19 17:14–17:18)

Log-only sweep (CTC on, normal state) with Natural switched to Color Temp **7500K** through HA, compared with the 6500K Log-only sweep (X1). Log: `data/X2-logonly-7500K.log`. Set back to 6500K afterwards.

Channel amounts in the 6500K primaries' RGB:

| Level | 7500K ÷ 6500K (R / G / B) | CTC off ÷ CTC on at 6500K (R / G / B) |
|---|---|---|
| 12.5% | 0.84 / 0.92 / 1.04 | 1.10 / 1.37 / 1.17 |
| 25% | 0.81 / 0.94 / 1.02 | 1.07 / 1.30 / 1.14 |
| 37.5% | 0.85 / 0.92 / 1.05 | 1.08 / 1.21 / 1.10 |
| 50% | 0.83 / 0.89 / 1.01 | 1.01 / 1.10 / 1.06 |
| 75% | 0.85 / 0.91 / 1.02 | 1.02 / 1.05 / 1.02 |
| 100% | 0.82 / 0.89 / 1.02 | 1.01 / 1.00 / 1.00 |

- **Switching preset is close to plain gains**: about R ×0.83, G ×0.91, B ×1.02 at every level (±3%, mostly meter noise in the darks). The primaries in 7500K are the 6500K ones scaled by 0.88 / 0.89 / 1.00 with no meaningful mixing. 7500K white: x 0.2977, y 0.3130 at 127.9 cd/m² (result screen 7622 K).
- **The level-dependent part of CTC is not the preset.** The low-end curves (green cut about 27% at 12.5%, 9% at 50%, nothing at 100%) and the ~1% channel mixing don't change with the preset, so CTC holds two things: the preset's gains, and a **fixed greyscale-tracking trim (plus a small gamut trim) shared by all presets**. Nothing in your settings controls that trim (gains, offsets, per-colour gamma and CMS are all 0 or off), so it's built in: a factory or per-unit correction.
- **Why that matters:** AutoCal calibrates with CTC off, then the fixed trim is added back on top. The trim was presumably made for the factory state of the panel; on top of AutoCal's new tables it over-corrects the low end (green→blue) and nudges the primaries. That's the source of the leftover low-end tint and blue error, for every preset.

## Meter correction: HCFR vs the bridge (checked Dec 19)

HCFR's display type "EDR for JVC DLA-NZ500…" is `%AppData%\color\JVC DLA-NZ500_Laser 100.ccss` (DV-Consulting, Feb 2025). The bridge uses its bundled `JVC_DLA-NZ500_Laser100.ccss`. **The spectral data is identical**; the files differ only in whether `END_DATA` sits on its own line. Same meter, CIE 1931, projector/telephoto mode. The X1 side-by-side agreed to 0.0005 xy and ~1% luminance, so none of the B / W2 differences come from the correction.

**Wrap-up:** W2 (white target, saved 14:43) is the calibration to keep. Everything learned about AutoCal's internals is collected in [docs/autocal-14-internals.md](../docs/autocal-14-internals.md).
