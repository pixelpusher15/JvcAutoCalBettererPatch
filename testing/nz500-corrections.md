# NZ500: color and grey corrections after AutoCal

Status: **released as v1.2.0** (Dec 22-30, 2026). Tested on the NZ500 only. Still open: see [Not tested yet](#not-tested-yet). Background: [docs/autocal-14-internals.md](../docs/autocal-14-internals.md). Earlier runs: [nz500-before-after.md](nz500-before-after.md).

Setup for everything here: Natural, BT.709, 6500K, gamma 2.4, LD Power 100, aperture 0, dynamic off, i1 Display Pro with the NZ500 Laser 100 correction, CIE 1931, **10% window**. HCFR 4.3 over HDMI from a PGenerator.

## Results so far

HCFR's own ΔE ITP scores:

| | A: default, 100% window (Dec 18) | W2: 10% + white correction (Dec 19) | Dark grey fix, 9:19 PM (Dec 22) | **Color + grey corrections, imported 10:36 PM (Dec 22)** |
|---|---|---|---|---|
| Greyscale, average / max | 4.12 / 7.99 | 1.03 / 2.25 | 0.56 / 1.12 | about 0.4 (not read off HCFR) |
| Six main colors, average / max | 1.99 / 4.24 | 0.68 / 2.56 | 0.72 / 1.95 | **0.23 / 0.47** |
| Saturation sweeps, average | 2.88 | 0.71 | 0.54 | not read off HCFR |
| Colors 10-100% brightness, average | | | 0.95 | **0.50** |
| Average gamma | 2.53 | 2.43 | 2.41 | 2.40 |
| White xy | 0.3181, 0.3344 | 0.3118, 0.3278 | 0.3130, 0.3304 | 0.3125, 0.3287 |
| Peak white (nits) | 153.8 | 143.9 | 147.9 | 146.8 |

The last column was made with a test tool, not by the patch. On a stricter score of our own (full BT.2124 weights, so only compare within the row): greyscale 1.24 -> 0.66, 30-70% grey 1.56 -> 0.87, saturation sweeps 1.13 -> 0.72.

HCFR files: `20261222-grey-fix-after-10pct-ccss.chc` (9:19 PM calibration), `20261222-color-and-grey-test-unsaved.chc`, `20261222-imported-color-and-grey.chc`.

## Timeline, Dec 22

- **Afternoon:** corrected gamma tables tried in working memory, then undone. Average grey ΔE: 1-3% 5.4 -> 2.1, 4-30% 2.4 -> 1.0. Above 37.5% it got worse (0.6 -> 1.3), because those readings came from another session.
- **6:34 PM:** Color-only calibration, saved 7:29 PM. Once settled, white was no closer to D65 than before. Its `.cbd` holds color only.
- **7:37-8:48 PM:** first run of the dark grey fix (1-37.5%) inside AutoCal, Gamma + Color, Quality. Two rounds, 30 minutes. Saved 9:19 PM.
- **9:55-10:25 PM:** color matrix read and written in working memory, no calibration. Saved, corrected, saved, corrected: six colors 1.6 / 0.3 / 1.9 / 0.4, blue 2.0 / 0.2 / 2.0 / 0.5. Then the 1-90% grey correction on top.
- **10:33 PM:** both corrections written into a copy of the 9:19 PM backup file and imported through AutoCal. Verified in HCFR.
- **Late evening:** both steps built into the patch. Simulated tests pass. Seven review findings fixed.
- **11:21 PM-12:32 AM:** first run of the patch's own color and grey steps. Gamma + Color, 10%, **Speed, Reflect to All**. The message said colors 8.0 -> 2.1 and greys 12.4 -> 1.4, but over HDMI white was 0.3144, 0.3227 at 142 nits. The color step had measured the slot's old gamma, not the new one (internals doc, section 3). **Not saved.**
- **12:48 AM Dec 23:** same test again with the fix, stopped after 8 minutes: the corrections took longer (43 min) than AutoCal on Speed (27 min). No projector test since.
- **1:00-1:25 AM Dec 23:** grey step redesigned from the readings already taken (internals doc, section 3a). Not run on a projector yet.

## The faster corrections (built Dec 23)

| | Before | Now |
|---|---|---|
| Time after AutoCal finishes | 43 min measured, up to 54 with a third pass | about 8 min, worked out from command and reading times |
| Greys measured | 20, two or three times each, on every pass | 13 once, then 5 to check |
| Gamma tables sent | 3-5 times | twice |
| Simulated grey error on Speed (dE ITP, 1-95%) | 1.8 | 0.6 |
| Ambient | off | greys work, colors are off |

- With greys corrected, Speed comes out about as good as Quality in simulation (0.57 against 0.59).
- The simulation was checked against the real run: AutoCal alone 12.6 (measured 12.4), the old grey step 1.8 (measured 1.4).
- 32 simulated scenarios pass: all three Gamma Steps, gamma 2.2, Ambient, custom white, Reflect to All, noisy meter, failures at each stage, and Stop at each stage.

### On the projector, Dec 23, 10:09 AM (Speed, Reflect to All, laser 100, aperture 0; saved 11:10 AM)

| | |
|---|---|
| AutoCal's part | 27.0 min |
| Corrections | **8.0 min** |
| Colors, by the patch's own readings | 1.60 before, 0.47 after |
| Greys, by the patch's own readings | about 18.2 before (worked out), 1.17 after |
| HCFR, settled: white | 0.3125, 0.3284, 148 nits |
| HCFR, settled: greys 10-90% | average 0.75, worst 1.43, gamma 2.41 |
| HCFR, settled: six colors | average 1.07, worst 1.72 |

HCFR rows are scored with `fast/hc.py`, which is stricter than HCFR's own dE (HCFR says 0.52 for the colors).

**The mid greys dip for a few minutes after the new colors and tables go in.** Nothing was changed between these readings:

| Grey | 10:43 | 10:46 | 10:48 | 10:51 | 10:52 |
|---|---|---|---|---|---|
| 45-56% | -1.7% | -2.1% | -0.7% | -0.6% | -0.5% |
| 30-35% | -3.6% | -2.6% | -2.3% | -0.4% | -0.4% |
| 20-25% | | -3.3% | -2.5% | -0.3% | -0.7% |

The fit from the first 13 greys was right (within 1% from 25% to 60% once settled). The check caught the dip, and at 1.2 instead of 1.17 it would have started a second round. The fit now allows for such a dip in check readings. Not known: what causes it. It isn't storing and reloading: SAVE does both, and 90 seconds later 25-60% grey was within 0.1%.

**The white miss at laser 60 comes from our white point correction, not from AutoCal** (worked out from the log, and confirmed Dec 27 by a run without it: AutoCal's own white is right at the lower levels). The LD Powers in the table below are guesses from brightness; the levels are really at 67, 33, 0 and -33 (Dec 27). AutoCal measures color at four laser levels (raw white 160, 133, 100 and 61 nits) and makes a matrix for each. Laser 60 is almost exactly the 160-nit level, so it uses that matrix as is. Laser 100 is about 200 nits, above all four, and the projector stretches the top two to get there. The white point correction was measured at laser 100, where that stretch misses, but it changes the readings of all four levels, so it takes about 7% of blue out where nothing was wrong. Predicted white at each measured level with both corrections: 0.3161, 0.3354. Measured at laser 60: 0.3158, 0.3353. This is in the released white target too. The greys at laser 60 are a separate thing: AutoCal measures gamma at one laser level only and uses that table for all.

The fix, built Dec 24 (`fast/levels.py`): leave AutoCal's readings alone, and put the whole laser 100 change into the top two matrices, spread so each moves as little as possible (matrix 1 by 0.49 of it, matrix 2 by -0.21). Laser 100 stays as it is now. White error by level, now and after:

| Level (raw / calibrated nits) | LD Power | Now | After |
|---|---|---|---|
| Past the top (200 / 148) | 100 | 0.4 | 0.4 |
| 1 (160 / 118) | 60 | 2.6 | 1.1 |
| 2 (133 / 99) | about 40 | 2.6 | 0.4 |
| 3 (100 / 74) | about 15 | 2.6 | 0.1 |
| 4 (61 / 45) | below 0 | 2.6 | 0.1 |

**Changing laser power upsets the greys for about 10 minutes.** Back at laser 100 after 8 minutes at 60, with nothing else changed (15-35% grey, each channel against its share of white):

| Minutes at laser 100 | Red | Green | Blue |
|---|---|---|---|
| 1 | -10.5% | +4.9% | +0.9% |
| 2 | -8.9% | +7.6% | +3.9% |
| 4 | -6.7% | +5.9% | +4.4% |
| 5 | -5.2% | +4.8% | +4.0% |
| Settled, before the laser changes (11:11) | -3.4% | +0.4% | +1.6% |

White barely moves meanwhile. AutoCal itself steps through four laser levels in its color stage, which ends about 8 minutes before the corrections start measuring, so this may be the dip above too (not tested).

**The saved calibration at other settings** (HCFR, greys 10-90%, dE ITP by `fast/hc.py`):

| | Laser 100, aperture 0 | Laser 60, aperture 0 | Laser 100, aperture -8 |
|---|---|---|---|
| White | 0.3124, 0.3288 | 0.3158, 0.3353 | 0.3031, 0.3165 |
| Light | 148 nits | 116 nits | 122 nits |
| Greys, average / worst | 1.2 / 2.3 | 3.4 / 5.0 | 5.3 / 5.8 |
| Six colors, average / worst | 1.6 / 2.1 | 2.1 / 2.8 | 5.9 / 9.6 |
| Six colors, AutoCal alone (worked out) | 1.8 | 2.8 | 5.7 |

- **Aperture -8:** the brightness curve carries over (within 2% from 20% up), but blue is 12% too strong, about 7200 K. AutoCal never measures there: it multiplies blue by a built-in 1.286, and this projector needs about 1.15.
- **Laser 60:** blue is 5% low, and 20-40% grey is too dark: 6-10% in the HCFR run, 3-7% in a second look that held steady for 7 minutes. The color correction helps here too.
- **Laser 100 drifts a little too:** before the save (10:54) the greys averaged 0.75, after it (11:14) 1.24. Red was 2-4% low both times; green and blue came up 1-3%. The saved tables are the same ones.

**Laser levels** (the calibration from Dec 22, before the projector was fully warm; "without" is worked out from the same readings):

| LD Power | Six colors without the color correction | With it |
|---|---|---|
| 100 | 2.1 | 1.5 |
| 60 | 1.9 | 1.2 |
| 0 | 2.4 | 2.7 |

The panels' temperature moves the color too: after 90 seconds at laser 0, laser 100 read 0.3149, 0.3345 instead of 0.3127, 0.3280. Wait about 10 minutes after changing laser power before judging it.

### Before that

The Dec 22 calibrations up to 10:33 PM had **Calib. Result = Individual**, so their gamma is in the slot for filter off and Clear Motion Drive off, and their color is for aperture 0 and filter off.

**Speed crushes the darkest greys.** Its lowest step is 12.5%, and AutoCal guesses everything below. Before the grey step, 3-5% came out 93-95% too dark and 10% was 56% too dark. After two passes 4-10% were within 5%, but 1-2% were 38-58% too bright.

## Backup files

| File (Documents) | What |
|---|---|
| `..._2026-1222-2119-corrected.cbd` | On the projector now: corrected color and gamma |
| `..._2026-1222-2119.cbd` | Dark grey fix only. Import this to go back one step |
| `..._2026-1222-1929.cbd` | **Color only, empty gamma. Don't import it to restore gamma** |
| `..._2026-1222-1320.cbd` | Gamma only, before any of this |
| `..._2026-1214-2210.cbd` | The last calibration saved with Reflect to All: the gamma now in the shared slot |
| `..._Init_2026-1208-0103.cbd` | The projector's original colors for every position, and one plain gamma. Made once, at the first SAVE. Importing it resets every color and gamma slot |

Byte 29 of a `.cbd` says which gamma slot it belongs to: `0e` is Reflect to All, `01` is Individual with the filter and Clear Motion Drive off.

## The v1.2 build (Dec 24)

- **Colors at every laser level:** the color step finds the two stored laser levels the projector mixes and puts the correction only into those (internals doc, section 7).
- **One calibration instead of two:** v1.1's white point correction is gone. The color step does its job, custom white included. Settings saved with it on turn the color step on.
- **Custom white:** reaches every laser level (0-1.6 off in the simulator, D50 to D93). An independent review found it only reached the levels in use.
- **Settings that rule a correction out** (HDR, another Color Profile or Color Temp) are named in AutoCal's log box when the calibration starts, not only at the end.
- **Simulator:** 46 scenarios pass, now with the real panel colors of each laser level, slot numbers and AutoCal's own matrices from before any correction. White error in ΔE ITP, calibrated at laser 100:

| Laser | Before | After |
|---|---|---|
| 100 | 2.6 | 0.5 |
| 60 | 0.1 | 1.6 |
| 50 | 0.4 | 0.1 |
| 40 | 0.1 | 0.6 |
| 15 | 0.1 | 0.1 |

- Calibrated at laser 60, 50, 40, 30 or 0 in the simulator, colors come out at 0.3-0.5 at that level.
- Patches and compiles on clean copies of AutoCal 14 and 13, and over a copy patched with the build before.

## On the projector, Dec 27, 3:02 PM: every LD Power (Speed, Reflect to All, laser 100, aperture 0; not saved)

The first real run of the color step without v1.1's white point correction, and of the correction at other LD Powers. The build had 100, 60, 40, 15 and 0 to pick from.

| | |
|---|---|
| AutoCal's part | 27.1 min |
| Corrections | 31.5 min: 8.5 at laser 100, then about 5.2 for each other LD Power, and 2 to store and check |
| AutoCal's own white at laser 100 | 0.3096, 0.3227 (worked out before: 0.3098, 0.3224) |
| Colors at laser 100, corrected alone | 2.01 before, 0.49 and 0.27 after two passes, 0.77 once stored |
| Greys at laser 100 | about 15.2 before, 0.86 after |
| HCFR at laser 100, before SAVE, 10 min after the laser was back (`20261227-run1-laser100-before-save.chc`) | white 0.3125, 0.3285, 147.8 nits; colors 0.60 (worst 1.03); greys 1.25 (worst 2.90, 40% grey 5% too red) |

**How the projector mixes the stored laser levels**, read back at each LD Power:

| LD Power | Level 1 | Level 2 | Level 3 | Level 4 |
|---|---|---|---|---|
| 100 | 1.73 | -0.73 | | |
| 60 | 0.80 | 0.20 | | |
| 40 | 0.20 | 0.80 | | |
| 15 | | 0.47 | 0.53 | |
| 0 | | | 1.00 | |

So it blends smoothly, there are no ranges, and the levels sit at LD Power 67, 33 and 0. The fourth would be at -33, so no LD Power uses it. That fits laser current = 1.5 A + 0.015 x LD Power, which AutoCal uses for the NZ800/NZ900. Only 100 doesn't fit: a straight line would give 2.0 and -1.0, so the projector seems to stop at 1.73. My earlier guess from the brightness (levels at about 60, 40, 15 and below 0) was off.

| LD Power | White settled after | AutoCal alone | Corrected alone | All five together (worked out) |
|---|---|---|---|---|
| 100 | | 2.48 | 0.77 | 1.01 |
| 60 | 2.2 min | 1.03 | 0.30 | 0.84 |
| 40 | 1.4 min | 1.03 | 0.34 | 0.38 |
| 15 | 2.2 min | 0.99 | 0.43 | 0.49 |
| 0 | 1.8 min | 1.61 | 0.42 | 0.47 |

- More LD Powers do make each one less accurate, mostly 100 and 60, which share the first two levels.
- What AutoCal misses at lower LD Powers is mostly red and green (1.1-2.9), not white (0.2-0.5).
- White reads about 0.001 less steady in x and y below laser 100, which is about 0.4 dE ITP.
- LD Power was accepted every time, with the test pattern up, and the new mix was in use 3 seconds later, within 1 count.
- After that run, and two rounds of review: LD Power is read back after each change (two tries), the picks are 100, 67, 33 and 0, picks within 15 of the calibration's own LD Power are skipped, failures on the way back are reported, and the message says to give the greys 10 minutes. 74 simulator scenarios pass. **That build has not run on the projector.** Stop during the second store is only checked by reading the code.

### What else came out of it

- **Gamma Step doesn't change the correction time.** The corrections always read 13 greys and 5 to check. It only changes AutoCal's own part: 27 min on Speed, about 41 on Quality (Dec 22). In the simulator the corrected greys come out about the same on both (0.57 and 0.59).
- **A calibration with only its own LD Power** takes about 36 min on Speed: 27 + 8.5.
- **Unsaved, the calibration held:** 20 minutes later over HDMI, six colors 0.65, white 0.3124, 0.3280.
- **Checking in between AutoCal's levels still worked**, because 60, 40 and 15 are blends of the stored ones. Measuring right at 67, 33 and 0 checks each one by itself.
- With Dynamic Control on, which this projector is normally watched with (High), the laser moves through all the levels. That is a reason to check 67, 33 and 0 as well.

## On the projector, Dec 27, 5:59 PM: 67, 33, 0 and below 0 (Speed, Reflect to All, laser 100, aperture 0; not saved)

The build with the levels the projector stores, "below 0" included. 58 minutes: 27.1 for AutoCal, 31.2 for the corrections.

**Below 0 works.** With the laser held at 1.0 A (73 sent, 71 read back) and the colors reloaded, the projector used its fourth stored matrix by itself, 0 counts off. At LD Power 67, 33 and 0 it used exactly one stored matrix each (1.00).

Colors, average ΔE ITP:

| LD Power | AutoCal alone, as measured | Corrected alone | All together (worked out) | HCFR, six colors (worst) | HCFR, white |
|---|---|---|---|---|---|
| 100 | 1.93 | 0.39 | 1.08 | 1.50 (1.97), see below | 0.3121, 0.3270, 145.9 nits (0.82) |
| 67 | 1.48 | 0.51 | 0.69 | 0.57 (0.83) | 0.3134, 0.3311, 118.3 nits |
| 50 (not calibrated) | | | | 1.31 (2.12), still falling 17 min after the laser went up | 0.3132, 0.3314, 103.4 nits |
| 33 | 1.32 | 0.58 | 0.62 | 0.86 (1.26) | 0.3127, 0.3293, 86.5 nits |
| 0 | 2.03 | 0.67 | 0.67 | 0.83 (1.28) | 0.3134, 0.3310, 57.5 nits |
| Below 0 | 2.53 | 0.81 | 0.89 | 0.67 (1.19) | 0.3133, 0.3294, 30.6 nits |

Greys 10-90% in HCFR, about 10 minutes after each laser change: 1.94 at 67, 1.69 at 33, 2.15 at 0 (3.4 at laser 60 on Dec 23). At 100: 1.12 (worst 1.83) 15 minutes after going from 50 to 100; 2.8, 2.3 and 1.9 at 11, 19 and 23 minutes after going up from below 0. The patch's own check at 100, before the laser changed: 0.58.

Saturation sweeps, 25-100%: 1.03 (worst 1.99) at 100, 1.01 (worst 3.17, pale blue) at 33. Dec 22's calibration: 0.69 (worst 1.36). Near black at 100, less the projector's own black: 2-5% within 1 to 1.7, 4-5% about 10% dark.

**When the laser goes up, the dark end of the panels is upset for 10 to 20 minutes.** Dark greys are too bright and green, and because every color but white needs a little of the other channels, the colors are off as well. White looks fine all along, so watching white doesn't show it. Black isn't affected (0.004 nits).

| From below 0 to | Minutes after | Six colors | 20% grey |
|---|---|---|---|
| 100 | 3.7 / 5.3 / 7.2 / 11 | 4.1 / 2.7 / 1.1 / 0.3 (HCFR's own score) | |
| 50 | 1.5 / 2.6 / 4.2 / 6.9 / 11.5 / 17 | 2.5 / 3.6 / 4.9 / 4.7 / 1.6 / 1.3 | +31% at 6, +5% at 12, +0.5% at 17 |

Going down does it much less: 1.7 minutes after 100 to 67, the colors were at 0.9. So the corrections above weren't affected, because the patch goes from the calibration's LD Power down. They would have been with a calibration at a low LD Power and a higher one picked, and maybe after a Color only calibration, since AutoCal ends its color stage at 1.0 A.

Built after this run, tested in the simulator only (over 100 scenarios):

- After going up, the patch compares a 20% grey with the same grey at the calibration's LD Power and waits until it is back within 6%, or has stood still for 2 minutes after 15.
- Colors aren't measured until 10 minutes after AutoCal's color stage. With Gamma and Color that adds about 30 seconds.
- The result message says to wait 20 minutes before measuring anything, not 10 for the greys.
- White settles by averages of six readings, which cut the longest waits (1.6 to 2.1 minutes in this run).

**Settled, the colors at 100 are at 1.5, not 0.6.** 40 minutes after the last laser change, with the calibration saved, they read 1.55 (worst 2.12), the same as at 15 minutes. The 0.55 and 0.71 were taken 11 and 19 minutes after below 0, with the dark greys 3-6% too dark. The dark end of the panels moves by about 5% either way for 20 minutes or more, which is worth 1 to 2 ΔE ITP.

Part of the 1.5 is ours: the colors are tuned before the dark greys are corrected, and changing the dark greys shifts them. In both runs of Dec 27 the patch's own readings went from 0.3-0.4 after tuning to 0.8 with the final gamma. The second color correction fixes that (next section but one).

### Saved, 8:51 PM

SAVE with Calib. Result = Reflect to All wrote `0000-500_Natural_2026-1227-2051.cbd`; its four matrices are the ones the patch stored, 0 counts off. Measured with AutoCal closed:

| LD Power | Six colors (worst) | White | Before SAVE |
|---|---|---|---|
| 100 | 1.55 (2.12), greys 1.20 | 0.3121, 0.3271 | 1.50, greys 1.12 |
| 33 | 0.96 (1.62) | 0.3120, 0.3281 | 0.86 |
| 0 | 1.81, 1.29, then 0.57 (0.83) at 2, 5 and 9 minutes after the change | 0.3131, 0.3303 | 0.83 |

So going down upsets the colors a little as well, for about 5 minutes.

### Second review (Dec 27, evening)

An independent review of the new parts found one bug that mattered (one unanswered command made every later one count as unanswered, so a good calibration could end in "Don't save this calibration") and smaller ones. Fixed: that; a failed undo after Stop is reported; the laser current is read back when it is let go, and AutoCal's note of a refused command is checked; at least 10 minutes after the laser went up before anything is measured; the wait after AutoCal's color stage also covers the greys; the result message mentions the 20 minutes whenever the laser moved; the dialog says a level above the calibration's own takes 15 minutes. SAVE, the settings and the removal of v1.1's white correction came out clean.

HCFR files: `20261227-run2-*.chc`. Scored with `fast/hc.py`, `fast/col.py` (six colors against their own white) and `fast/sat.py`.

## On the projector, Dec 27, 9:13 PM: calibrated at LD Power 33, with 100 and 0 (not saved)

To see the wait after the laser goes up. 61 minutes, 34.6 of them corrections. At 33: colors 1.21 to 0.74, greys 14.3 to 0.96.

**From 33 up to 100,** the 20% grey against the same grey at 33, about every 48 seconds from 2.6 to 15.4 minutes after the change:

+12.4, +9.5, +6.6, +1.7, -2.2, -7.0, -9.3, -10.7, -11.3, -11.3, -11.4, -11.8, -11.2, -11.0, -10.7, -10.7, -10.2 %

So it doesn't just fade: it swings past and comes back slowly. The patch measured at 15.4 minutes, by its rule for a grey that stands still, with the grey still 10% dark. It avoids the first swing, but settling completely takes 30 minutes or more.

**From 100 down to 0** in one step, measured after 2.6 minutes: AutoCal's colors read 3.75 (2.03 in the evening run, which went 100, 67, 33, 0), and the correction went after that. The matrix it stored for 0 differs from the evening's, which HCFR confirmed, by up to 108 counts of 4096. So a big step down upsets the colors too, and the patch doesn't wait for that. Not changed yet.

## On the projector, Dec 27, 10:19 PM: the second color correction (LD Power 100 only; not saved)

After the greys, the patch works out one more color change from its last reading, tries it, and keeps it if it measures better. 37.5 minutes in all, 10.8 of them corrections; the new step takes 2.1.

| Colors at 100, the patch's readings | |
|---|---|
| AutoCal alone | 2.20 |
| First correction | 0.39 |
| After the grey correction | 1.05 |
| Second correction | 0.42 |

HCFR at 100, before SAVE, settled (33 and 38 minutes after AutoCal's color stage):

| | This one | Evening calibration, saved |
|---|---|---|
| Six colors (worst) | 0.44 (0.77), then 0.43 (0.83) | 1.55 (2.12) |
| White | 0.3127, 0.3288 | 0.3121, 0.3271 |
| Greys 10-90% | 1.07, then 1.17 | 1.20 |
| Saturations 25-100% (worst) | 0.70 (1.83) | 1.03 (1.99) |

The evening one was fitted to five laser levels and this one only to 100, so not all of the gain comes from the new step.

## Do all five levels have to be measured? (worked out Dec 28, `fast/fewer.py`, `fast/fewer2.py`)

**First a correction.** "AutoCal alone" at 67 and 33 in the Dec 27 evening table (1.48, 1.32) was measured after the correction for 100 had already changed the two matrices they use. AutoCal's own is about 1.0 at both (the patch's estimate, 1.04 and 1.04). AutoCal's matrix for a level is the inverse of the bare panel's red, green and blue there, scaled so their light adds up to 1 (0.01% off the one read back), so its result can be worked out for any level.

Corrections worked out from the patch's readings of the evening run with some levels left out, the change for those filled in along a straight line between the measured ones, and judged with HCFR's readings (six colors, average):

| Measured | 100 | 67 | 50 | 33 | 0 | Below 0 |
|---|---|---|---|---|---|---|
| None (AutoCal alone) | 3.00 | 0.70 | 1.14 | 1.04 | 2.15 | 3.01 |
| All five | 1.61 | 0.74 | 1.50 | 1.18 | 1.14 | 0.79 |
| 100, 33, below 0 | 1.35 | 0.75 | 1.41 | 0.97 | 0.66 | 0.79 |
| 100, below 0 | 1.35 | 1.15 | 1.91 | 1.30 | 1.09 | 0.79 |
| 100, 67, 0 | 1.35 | 0.96 | 2.23 | 2.95 | 1.15 | 0.89 |
| 100 only, others as AutoCal made them | 1.35 | 0.90 | 1.24 | 1.04 | 2.15 | 3.01 |

(One pass and one reading per level, so a bit worse than the patch's two passes.) The same on the afternoon run: with 100, 40 and 0 measured, 60 and 15 come out at 0.72 and 0.68 by their own readings, against 0.55 and 0.64 when measured and 1.22 and 1.34 without a correction.

So three levels are enough on this projector, if 33 is one of them: 100 and 33 together settle the first two matrices. It saves about 10 minutes at most, and the steps between levels get twice as big (67 instead of 33), which hasn't been tested for the drift after a drop.

## One option for every laser level (built Dec 28)

The five boxes are gone. **Correct every laser level** measures 100, 33 and below 0 (and the calibration's own LD Power), fills in 67 and 0, and does the levels below the calibration's own first, so the laser goes up only once. 74 general scenarios give the same outcomes as before, and the ones for laser levels, faults and Stop at 16 moments pass. In the simulator LD Power 67 goes from 0.2 to 1.5, because AutoCal is nearly perfect there in it and correcting 100 borrows from the matrix 67 uses. The projector's own readings predict 0.75, against 0.70 for AutoCal alone.

### Review of it (Dec 28)

An independent review failed, stopped or cut off every projector command of the late stages in the simulator, about 1,100 runs. Nothing was left in a wrong state without a message. Fixed:

- A failure at another laser level also threw away the second color correction. It is stored on its own now (own level 0.7 -> 0.3 after such a failure).
- One unanswered command while the gamma is sent again cost the corrected greys. It is sent a second time now.
- A meter that stops working gave a false "LD Power couldn't be put back" (28 of 40 runs). None in 130 now.
- When the projector can't show the level below 0, the patch measures 0 instead. If the laser had been dimmed by then, it now waits as it does after every step up.
- When the first color pass kept AutoCal's colors, they weren't measured again with the corrected greys. They are now, and corrected if they are off.

Checked again after the fixes: all scenario sets, 184 runs with one command failing, 130 with a dying meter, Stop at 14 moments and during the new retry, and patched AutoCal 14 loads every method.

Not changed:

- **Big steps down.** Calibrating at 100 now goes 100, 33, below 0, two steps of 67. White is waited for, the dark end isn't. 100 to 0 in one step was wrong on Dec 27 (3.75 instead of 2.03), 100 to 33 looked fine once (0.96 after 2.5 minutes, 0.86 settled). The message can't show it, only HCFR can.
- **Odd starting levels.** Measuring 100 also from 85-95, or 0 also from 5-17, gains little in the math (1.55 -> 1.33 at 100, 0.76 -> 0.41 at 0), for 5 to 15 minutes more.

## Run with three measured levels (Dec 28, 1:10-1:58 PM): fails at 33, 0 and below 0

LD Power 100, Gamma + Color, Speed, 10% window, Reflect to All, the reviewed build. 48 minutes, 21 of them corrections, 11 of those for the other levels. Not saved. The patch reported 0.2 at 100, 0.4 at 33, 0.9 below 0, greys 0.5.

HCFR (colors, average dE ITP, 8 minutes or more after each laser change, 30 at 100):

| LD Power | This run | Dec 27, all five measured (saved) | AutoCal alone, worked out from this run's readings |
|---|---|---|---|
| 100 | 0.52 (worst 0.8) | 1.55 | 2.3 |
| 67, filled in | 0.89 (1.3) | 0.57 | 1.1 |
| 50, never measured | 1.03 (1.6) | 1.31 | 1.3 |
| 33 | 1.51 (2.6) | 0.96 | 1.3 |
| 0, filled in | 2.44 (4.0) | 0.57 | 1.4 |
| below 0 | 2.19 (3.5) | 0.67 | 2.3 |

At 100: white 0.3126, 0.3286, greys 0.96, saturations 0.84 (the second color correction does its job). The greys at the other levels average 2.1-3.6, since they are only corrected at 100.

**Why:** the readings at 33 and below 0 were taken too soon, not the filling in. The laser had gone from 1.0 A back up to 100 only 17 minutes before, and then dropped by 67 twice. White stood still after 1.6 minutes, the dark end of the panels didn't, and red, blue and magenta need it most: they are the ones that are off. With HCFR's settled readings put through the same math, three levels give 0.14, 0.76, 0.77, 0.17, 0.77, 0.49 (100 to below 0), and all five 0.36, 0.50, 0.54, 0.36, 0.34, 0.49. On Dec 27 the same calibration went down in steps of 33 and had no such errors.

**Settling at 100 after coming up from below 0** (HCFR, same patterns each time):

| Minutes | Colors | Greys 10-90% | 20% grey |
|---|---|---|---|
| 2.5 | 5.29 | 9.55 | +39% |
| 10 | 0.33 | 1.07 | +2% |
| 20 | 0.74 | 1.33 | -4% |
| 30 | 0.52 | 0.96 | -2% |

So 10 minutes is the least that makes sense after going up, and "wait about 20 minutes" in the message is fine.

**Decided:** all five again, behind the one checkbox. The laser goes down in steps of 33, tested on Dec 27. About 20 minutes instead of 10, 35 when calibrating below 100 (worked out from the Dec 27 runs). Waiting 10 minutes after each big drop would take as long and hasn't been tested. Going past the wanted level on purpose, as AutoCal does (docs, "How long AutoCal waits"), hasn't been tested either, and ends with a step up, which upsets the dark end most.

## Run with all five levels and one checkbox (Dec 28, 5:05-6:01 PM): passes everywhere

Same settings as the run before, laser at 100 and Dynamic Control off for a while beforehand. 56 minutes, 29.2 of them corrections, 18 of those for the other levels. The patch reported 0.6, 0.8, 0.6, 0.3, 0.6 (100 to below 0), greys 0.6.

HCFR (colors, average dE ITP and worst, 8 minutes or more after each laser change, 7 at 50, 30 at 100):

| LD Power | This run | Dec 27, five levels | Dec 28, three levels | AutoCal alone, worked out from this run's readings |
|---|---|---|---|---|
| 100 | 0.47 (0.7) | 1.55 | 0.52 | 2.7 |
| 67 | 0.57 (0.8) | 0.57 | 0.89 | 1.0 |
| 50, never measured | 0.68 (0.9) | 1.31 | 1.03 | 1.2 |
| 33 | 0.96 (1.4) | 0.96 | 1.51 | 1.0 |
| 0 | 0.63 (0.9) | 0.57 | 2.44 | 1.6 |
| below 0 | 0.82 (1.1) | 0.67 | 2.19 | 2.2 |

White from 100 down: 0.3122, 0.3281; 0.3135, 0.3310; 0.3133, 0.3307; 0.3127, 0.3290; 0.3133, 0.3308; 0.3140, 0.3322. At 100: greys 0.79 (worst 1.2), saturations 0.57 (worst 1.7). Greys at the other levels 1.5 to 3.7, as before. All colors are within the goals (under 1 on average, 2 at most). At 33 the correction gains nothing over AutoCal alone.

**Saved at 7:34 PM** (backup `0000-500_Natural_2026-1228-1934.cbd`, its four matrices equal the ones measured). Read over HDMI after leaving AutoCal, in the dark: white 0.3124, 0.3283, six colors 0.38 on average, worst 0.7.

## All NZ projectors (Dec 28, evening, simulator only)

The corrections now also run at the end of `DoCalib_LEO3_LD`: NZ800/NZ900 in AutoCal 14, NZ7/NZ8/NZ9 in AutoCal 13. Both versions patch, and every method compiles. In the simulator: the 74 NZ500 scenarios come out as before; a build without AutoCal's window functions, with this patch's own window, passes the laser and fault sets, 65 runs with one failed command and Stop at 15 moments; Calibrator Mode skips the colors and says so. One bug in the AutoCal 13 window from v1.1 came out of it: after one lost answer the window stayed on screen. Fixed. Nothing here has run on a projector, and the NZ500 itself hasn't been calibrated with this build.

### Review of it (Dec 28, night)

An independent review found the AutoCal 14 models the same as the NZ500 in every function used, and two serious differences in AutoCal 13. Fixed:

- Leaving without SAVE never brought the earlier colors back (AutoCal 13 itself never does). Now it does when the color correction is on.
- SAVE overwrote the corrected colors of the lowest laser level with AutoCal's own. In the simulator a picked white of 0.3067, 0.3180 went back to 0.3128, 0.3290 there. Not anymore.
- The window helper only noticed a lost answer on its last register. It checks each one now, and stops at the first.
- Closing the window during the corrections sent commands from two threads at once. The corrections stop first now, on every model.

The 10% window is now offered on the NZ800/NZ900 in Standard Mode too, which the color correction needs. AutoCal only has it in Calibrator Mode there.

After the fixes: the 74 NZ500 scenarios come out as before, the laser and fault sets and 58 runs with a failed command or Stop pass as AutoCal 13, both versions patch, and every method compiles.

## Safety review (Dec 28, 8:30-9:30 PM)

Before a release: every command the patch sends, against what AutoCal sends to each model, and a second look at the fixes above. Two independent reviews, both from the code of AutoCal 13 v1.20 and 14 v2.0. Found and fixed:

- **Serious, only in the fix above, never released and never run on a projector:** putting the earlier colors back in AutoCal 13 used AutoCal's own unused function, which writes three of the four slots to the wrong flash addresses. The simulator had its own, correct version, so it didn't show. The patch now uses the Import function, and the simulator has the real bug.
- Reflect to All started at another aperture, then leaving without SAVE: AutoCal wrote zeros into the aperture 0 slots. JVC's own bug, in AutoCal 14 too.
- A slot AutoCal got no answer for while backing up: zeros as well.
- Stop, then Start again, then leaving without SAVE: the first run's colors stayed instead of the original ones.
- Letting go of the laser: a lost answer counted as "let go". It is checked against both held currents and the light now, and done once more if needed. The wait of 10 seconds in between is the same as AutoCal's.
- A crash with the laser on another level: nobody was told. Now the meter dialog says so the next time. The PC doesn't go to sleep during the corrections either.
- Low Latency came back on before the corrections on the NZ800/NZ900 and NZ7/NZ8/NZ9. They run before that now.
- The window helper for AutoCal 13: a lost first answer went unnoticed, and closing the window sent commands from two threads.

The laser part itself checked out on all models: 73 and 160 are 1.0 A and 2.2 A, and AutoCal sends both to every one of them. Two things the patch sends aren't sent by AutoCal to these models, see section 7 of [autocal-14-internals.md](../docs/autocal-14-internals.md); neither is stored.

In the simulator: the NZ500 scenarios end as before. With a lost answer, a dead connection or Stop at the commands from holding the laser to being back at LD Power 100 (200 runs, both versions), nothing is left wrong without a message. A lost answer at any of the 28 commands of the new restore: the earlier colors are back every time.

A second round found four small gaps, all about how long the copy of the earlier colors is kept, and one more: the check against writing zeros gave up right after AutoCal had noted an error. The copy now belongs to one projector (serial number) and stays until the calibration is saved or the colors are back. The reviewer also ran AutoCal's real code against a simulated flash chip (5 models, both filter positions, 8 apertures, Individual and Reflect to All): 160 of 160 runs brought all 256 bytes of every slot back, and nothing was written outside the color slots.

A third round found nothing that has to be fixed before a test version. One rare case was fixed anyway: a lost connection, then another projector in the same AutoCal session, would have got the first one's colors. The copy goes by model and address too now, because the serial number is typed in by hand. Then 8,000 random sequences of Stop, Start, SAVE, lost connections and slots that don't answer, on AutoCal's real code: no blank colors, none from another projector, none from before the last SAVE. What stays: after a lost connection and a new calibration at another aperture, the first aperture keeps AutoCal's unsaved colors.

One test had been worthless at first: the simulator's shortcut for leaving early never stored AutoCal's new colors, so the old ones were always "back". Fixed, and the cases run again.

## Run with the all-models build (Dec 28, 9:02-10:01 PM, not saved)

Frozen copy `final1228`: the build after the all-models change, before the safety fixes. LD Power 100, Reflect to All, Speed, 10% window, every laser level. 58.7 minutes, 31.9 of them corrections, no errors in the log. The wait after AutoCal's color stage was 40 s. Held below 0 for 5 min 42 s, then let go (current reads 108, LD Power 109).

HCFR (dE ITP), 100 after 30 minutes, the others at least 8 minutes after the change:

| LD Power | Colors, average (worst) | Greys 10-90% | White | Saturations |
|---|---|---|---|---|
| 100 | 0.46 (0.92) | 1.09 | 0.3122, 0.3277 | 0.7 |
| 67 | 0.87 (1.21) | 2.22 | 0.3136, 0.3314 | |
| 50 | 0.61 (0.78) | 1.95 | 0.3134, 0.3308 | |
| 33 | 0.54 (1.09) | 2.15 | 0.3129, 0.3299 | 1.14 |
| 0 | 0.85 (1.44) | 2.43 | 0.3130, 0.3310 | |
| below 0 | 0.99 (1.75) | 3.00 | 0.3128, 0.3302 | |

At 100 against the older calibrations (colors / greys / saturations / white): AutoCal as it comes, 100% window 4.1 / 6.9 / 5.3 / 3.1; just the 10% window 1.7 / 2.5 / 1.9 / 2.5; v1.1's correction 1.2 / 1.8 / 1.2 / 0.5; this build 0.5 / 1.1 / 0.7 / 0.5.

**The numbers at 100 are probably too good.** The calibration saved at 7:34 PM read 0.47 for colors and 0.79 for greys 30 minutes after below 0, but 1.20, 1.18 and 0.91 for saturations later that evening, after 30 minutes at 100 without having been below 0. White hadn't moved; the dark greys were 5-8% brighter. Likely, not shown: the patch corrects the greys about 5 minutes after AutoCal's color stage, while the dark greys are still too dark. Measure this build settled before putting a number for 100 in the README.

White misses the goal of 0.0015 in y at 67, 50 and 0 (0.0018 to 0.0024 too high), about as in the afternoon.

## If a calibration breaks off (Dec 29)

The crash message used to tell people to change LD Power by hand, and nobody had tried whether that frees a held laser. That wasn't tried on the projector on purpose, so the patch does it now: see "Laser" in section 7 of [autocal-14-internals.md](../docs/autocal-14-internals.md). It uses the steps that have let go of the laser after every calibration here, also from a normal picture straight to LD Power 100 (Dec 28, 3:35 PM).

Simulator (`greymock22`: killed at a command, started again, ArgyllCMS clicked): 71 crashes on both versions, spread over the corrections from the first command to the last, plus AutoCal's own color stage. LD Power, pattern, window, Dynamic Control and Low Latency are back every time, except after a crash at the very first command, before the note is there: then the laser hasn't been touched, but Low Latency can stay off. Also with one lost answer at any of the 34 commands. With a dead connection it says so and asks again at the next click. Not run on a projector.

An independent review found four things to fix in the first version: on a model whose laser reads differently, the repair counted as failed and left the test pattern up; the note could be overwritten and lost after a failed repair; it could change LD Power in another picture mode; and a damaged note gave a false all-clear. All fixed, with smaller ones (one note per projector, Dynamic Control after a lost answer, clearer messages). Two more rounds found small things (a color patch left on, Low Latency at the next START) and then nothing. A normal calibration on the NZ500 sends exactly the same 620 commands as the build before the catch.

## Greys at the other laser levels (Dec 29, from the HCFR files)

Percent red in the greys at 10, 20, 30 and 40%:

| | 10% | 20% | 30% | 40% |
|---|---|---|---|---|
| Saved calibration at 100, 30 minutes after below 0 | +1.9 | +1.9 | +1.3 | +1.2 |
| The same, settled | -4.5 | -2.7 | -2.0 | +0.4 |
| New build at 100, 30 minutes after below 0 | +4.1 | +4.7 | +3.1 | +4.2 |
| New build at 33 | -4.0 | -5.5 | -5.4 | -4.9 |
| New build at 0 | -3.9 | -8.1 | -6.8 | -6.4 |

So the red at 100 is probably the picture not having settled yet, and the settled greys at 100 lean the same way as the lower levels.

**When things were measured** (times from the logs of Dec 28):

| Reading | After the last laser change |
|---|---|
| AutoCal's gamma stage | before it changes the laser at all |
| AutoCal's color stage | 20-40 s per level |
| AutoCal's next reading after its color stage | about 6 min |
| The patch's greys at 100 | 12-17 min after AutoCal's color stage |
| HCFR, new build at 100 | 30 min |
| HCFR, new build at the other levels | 9-10 min |
| HCFR, saved calibration in the evening (1.20 / 1.18 / 0.91) | 75-97 min |
| HCFR, runs A and B of Dec 18 | about 13-19 min (worked out) |

Going up from 33 to 100 on Dec 27, the dark greys were 12% too bright at first and then 10-12% too dark from 8 to 15 minutes. That is when the patch measures the greys. It makes them brighter, and once the picture has settled they are too bright: +8, +5 and +3% at 10, 20 and 30% in the saved calibration. So the grey correction probably comes at the worst moment. AutoCal avoids it by measuring gamma first. How long the patch has to wait isn't known: 30 minutes wasn't enough for HCFR either. Measure it before building a wait: after a calibration, leave the laser at 100 and read the greys and colors every 5 minutes for 90 minutes.

Run B read 1.72 / 2.53 (colors / greys) then, and 1.92 / 2.26 after its import, with no laser change in between, so the older results hold within about 0.3. AutoCal alone is at its lowest level for a minute, not half an hour. **Compared settled, at 100: colors 1.2 for the saved v1.2 calibration against 1.2 for v1.1, greys 1.2 against 1.8, saturations 0.9 against 1.2.** v1.1 made the lower levels worse, though. What stays is the real difference between the levels, because there is only one gamma curve.

## One grey curve for every laser level (Dec 29, in the patch)

The projector has one gamma curve per channel for every laser level. Corrected at LD Power 100 only, the dark greys of the lower levels are too dark. With **Correct every laser level** on, the patch now makes a curve for all of them.

**Is the error real, or just the picture settling?** Both, but mostly real. LD Power 67 for 28 minutes (saved calibration; at 100 for two hours before, but only the last 33 minutes without Dynamic Control or a laser change; light at 10 / 20 / 40% grey, average dE ITP from 10 to 50%):

| Minutes at 67 | 10% | 20% | 40% | dE |
|---|---|---|---|---|
| 2.5-5 | -9.5 | -9.9 | -5.7 | 3.6 |
| 5-7.5 | -7.4 | -7.9 | -4.5 | 2.9 |
| 7.5-10 | -6.3 | -7.0 | -3.9 | 2.6 |
| 25-27.5 | -5.9 | -6.5 | -3.5 | 2.5 |

After minute 12 it moves by 0.5% in ten minutes. Settled, red is 10% low at 10% grey, green 5%, blue 8%.

**How the patch does it** (`SharedCurve`, `ShareCurve`): it reads three greys (12, 25 and 44%) at the calibration's level and, right after the colors, at each other level. The curve changes by the average of what each level misses, per channel. The calibration's own level counted 6, below 0 a half, the others 1 (since the evening of Dec 29 the own level counts half of the whole). A real fit to all levels at once (`shared/model.py`) comes out no better. Reading 67 after 4 to 5 minutes instead of settled changes the result by 0.1 at most, because each level counts only 1 of 9.5. The colors take a little from the dark end of that curve too, so what they read is worked out for the new one, and the matrices are solved again.

Worked out with settled readings at 100 and 67 and last night's at the others (greys 10-50%, dE ITP):

| | 100, no laser change for over an hour | 100, an hour after below 0 | 67 | 50 | 33 | 0 | below 0 |
|---|---|---|---|---|---|---|---|
| One level only | 1.9 | 0.9 | 2.5 | 3.0 | 2.4 | 3.3 | 5.2 |
| Curve for all | 2.8 | 1.2 | 1.3 | 2.0 | 1.5 | 2.3 | 4.3 |

So it is for people whose laser moves. Run on the projector on Dec 29, 7:10 PM, see below. Time: about 70 seconds more.

**Review** (independent): five findings, all fixed. The color matrices were solved from scratch and could have brought back ones that had measured worse; a problem with the greys would have thrown away the other levels' colors; at the lower levels white takes less red and green, which moved it by up to 0.4; one bad reading at the calibration's own level went straight into the curve; and "before" in the message meant something else than on the other lines.

## Greys read before the laser changes (Dec 29, tried on the projector, taken out again)

The greys were corrected 12-17 minutes after AutoCal's color stage, while the dark ones still read 5-7% too dark (all four runs of Dec 27-28 show it: 12.5-25% grey at -3 to -8% in the first readings). So they came out too bright once settled. In this build the 13 greys were read between AutoCal's gamma and color stages, before the laser changes. The code is in `nz500-corrections-work/source-1229b`.

**Does it help? Checked on yesterday's readings** (`early/Replay.cs`: the patch's own fit, fed only what each run read before its color stage, which is AutoCal's gamma stage and the 7 greys of its opening sweep). Scored against the settled greys of the calibration saved at 7:34 PM (dE ITP):

| Tables from | 10-50% | 10-90% |
|---|---|---|
| The saved calibration (greys read at the end) | 1.9 | 1.2 |
| Before the color stage, 1:10 PM run | 1.1 | 0.8 |
| Before the color stage, 5:05 PM run | 1.5 | 1.1 |
| Before the color stage, 9:02 PM run | 0.8 | 0.8 |

The 9:02 PM run read the saved calibration itself, a few minutes after HCFR did, so its number flatters. The real thing reads 13 greys, down to 1.6%, instead of 7 from 12.5% up.

**Simulator** (`greymock24`, dark greys 7% too dark after the color stage): settled greys 1.9 the old way, 0.5 now, 0.3 with Gamma Step Quality. The colors stay about the same (1.1 and 1.2): they are still tuned while the dark end is off.

**Taking that out of the colors too: tried on paper, not built** (`early/col/Program.cs`). The idea: the check greys show by how much each channel is off right now, so the color readings can be turned into settled ones before the matrix is worked out. On the readings of the 5:05 PM run it gains nothing: settled colors 0.64 without it, 0.58 to 0.71 with it, depending on which greys are used (in the new build's situation, by the panel model, which is itself 0.7 away from HCFR). Against HCFR's settled readings of the saved calibration: 0.62 without, 0.58 with. The best any matrix could do there is 0.2. Those 0.62 are for the matrix made for 100 alone; the one saved, which also has to serve the other levels, reads 1.2.

**Tests:** the whole suite with the early reading on (74 runs without problems) and off (same results as before the change). A lost answer, a Stop or a dead connection at every command of the new part, on both versions (349 runs): Stop never went on to the laser, the window always came down, and after a lost answer the greys were read at the end. Leaving without SAVE and the laser cases as before (70 runs the same). A crash in the new part leaves AutoCal's test pattern up, like one in AutoCal's own gamma stage. Both real AutoCal versions patch and compile, and AutoCal's own `makeP1Data`, called twice for every model, only fills its own tables and gives the same result.

**Review** (independent, Dec 29): four findings, all fixed. Two would have made greys worse: Reflect to All started at another aperture than 0, and the NZ500 with Clear Motion Drive on. Both read the greys at the end now, as before. A connection drop in the new part could have left AutoCal 13's color stage with the wrong pattern, and Stop there left Low Latency off.

**Time:** the 13 greys took 2:04 minutes at the end and take the same earlier. Putting the pattern up and down again adds about 20 seconds (NZ500), plus a minute for the tables on the other models.

**What the message says now:** the greys are measured while they are still off, so expect about 2 there instead of 0.5 to 0.7. The note under it now says that the dark greys can take an hour to settle (it said 20 minutes, which was wrong).

**On the projector** (`early1229`, 11:30 AM to 12:28 PM, not saved; `nz500-corrections-work/run1229-early`): it ran without errors, 58 minutes in all, 28 of them corrections. Greys from 10 to 50%, dE ITP:

| | Saved calibration | Early greys |
|---|---|---|
| 60-65 min after switching the projector on | 2.5 / 2.2 | 1.0 (worked out) |
| About an hour after the calibration (below 0 at the end) | 0.6 | 1.8 |
| Dec 28, 85-97 min after the last laser change | 1.9 | 0.7 (worked out) |

The early curve makes the dark greys 2-4% darker. That is right for a laser that has stood at 100 for a long time, and wrong for the lower levels, where they are too dark already: 67 would go from 2.4 to 3.0, 50 from 3.2 to 4.0, 0 from 3.5 to 4.0. The goal is every laser level, so it is out.

**The dark greys at 100 depend on what the laser did before.** The same saved calibration showed 10% grey at +8 to +9% after more than an hour without a change, and at +1% 66 minutes after a calibration that had held the laser below 0. Forty minutes later it was at +4.5%, with Dynamic Control on for 17 of them.

## On the projector, Dec 29, 7:10 PM: one grey curve for every laser level (Speed, Reflect to All, laser 100, aperture 0; not saved)

Test copy `shared1229` (`diag22`, the current code plus the test hook). 58 minutes in all, 32 of them corrections, no errors. The calibration saved on Dec 28, 7:34 PM was read before it, the new one after it, with the same steps and waits: over an hour at 100, then 67, 33 and 0, each for 12.5 minutes. Average dE ITP, last reading at each level:

| LD Power | Read after the last laser change | Greys 10-50%, saved | Greys, new | Six colors (worst), saved | Colors, new |
|---|---|---|---|---|---|
| 100 | 62 min | 2.7 | **1.7** | 1.5 (2.1) | **0.7** (1.0) |
| 67 | 12.5 min | 2.7 | 2.7 | 0.8 (1.0) | 0.8 (1.0) |
| 33 | 12.5 min | 3.8 | **1.7** | 1.4 (2.3) | 1.2 (1.8) |
| 0 | 12.5 min | 3.6 | **3.0** | 1.3 (2.1) | **0.4** (0.6) |

- The tint in the dark greys is gone at 0 and mostly gone at 33 (33, 10-40%: red -10%, blue -8% before; red -3%, blue -2% now). What is left at 67 and 0 is light: the new curve is darker, so 10% grey is 7% too dark at 67 (was 5%) and 10% too dark at 0 (was 5%).
- 67 did not get better: its tint went, its light got worse. The table above ("Worked out") expected 1.3 at 67, 1.5 at 33, 2.3 at 0 and, an hour after below 0, 1.2 at 100.
- 100 was read after different histories: the saved one an hour after switching the projector on, the new one after a calibration that ends below 0. The saved calibration read 0.9 at 100 only 20 minutes after coming up from 0. So the numbers at 100 compare less well than the others.
- The levels at 12.5 minutes are still moving a little. 33 was rising with the saved calibration.

**Why 67 and 0 stay too dark** (worked out from these readings, `ceiling.py`): the levels disagree. During the calibration, 12% grey was 13% darker at 67 and at 0 than at 100, and there is only one curve. LD Power 100 counts 6 of 9.5 in it, so the curve stays close to what 100 needs. Average over 100, 67, 33 and 0: saved 3.3, new 2.3, best possible with one curve about 1.8 (100 3.6, 67 0.7, 33 1.5, 0 1.3). So at most 0.5 is left, and 100 would pay for it.

**Weight changed to half (Dec 29, late).** The level of the calibration now counts as much as all the others together (it was 6 of 9.5, 63%). Worked out for tonight's calibration, average / worst grey from 10 to 50%: 100 2.3 / 3.0, 67 2.2 / 2.8, 33 1.3 / 1.6, 0 2.6 / 3.1 (measured with 63%: 1.7 / 2.4, 2.7 / 3.4, 1.6 / 2.1, 3.1 / 3.7). 40% and less make 20% grey at 100 the worst one (3.6 and up), 75% the dark greys at 0 (4.3). Scripts: `three.py`, `low.py`, `half.py`. Checked in the simulator against the code before it: only calibrations with every laser level change. Tonight's readings fed to the new code give the same curve as the model. **Not run on the projector**, and `shared1229` still has 63%.

Left without SAVE at 10:02 PM. Read again at 100 afterward: white and the main colors match the saved calibration (white within 0.02%).

Readings, log and script: `nz500-corrections-work/run1229-shared`.

## Saved with the release code (Dec 30, 11:15 AM-12:13 PM, Speed, Reflect to All, laser 100, aperture 0)

First calibration with the code of v1.2.0 (commit `b7f3141`; only texts changed after it), first with the 50% weight, and first SAVE since the store and restore code changed. 57 minutes, 31 of them corrections, no errors. SAVE took under a minute and AutoCal reported it finished. After closing AutoCal the six main colors at 100 read 0.7 (1.5 with the calibration before it), so the projector kept them. Not checked after a power cycle.

The patch's own numbers, before -> after: colors 100 3.3 -> 0.7, 67 0.7 -> 1.0, 33 0.8 -> 0.6, 0 1.3 -> 0.2, below 0 2.2 -> 0.5. Greys expected 100 2.4, 67 2.1, 33 1.2, 0 2.4, below 0 5.4.

Measured afterward over HDMI at LD Power 100, average dE ITP. SDR about 20 minutes after the last laser change, HDR10 about 16. HDR: Frame Adapt HDR mode with HDR Processing Static, 1000-nit signal.

| | SDR BT.709 | SDR BT.2020 | HDR10 |
|---|---|---|---|
| White | 0.3124, 0.3282, 145 nits | 0.3129, 0.3295, 147 nits | 0.3117, 0.3282; peak 142 nits |
| Six main colors (BT.709) | 1.1 | 0.8 | 1.4 |
| Saturations 25-100% (BT.709; P3 in BT.2020 and HDR10) | 1.6 | 2.1 | 2.3 |
| Greys, tint only | 0.6 | 0.8 | 1.0 |
| Greys, tint and light, 10-75% | 3.4 | 3.6 | not scored |

- **Dark greys at 100 are too bright:** 10% grey +14%, 20% +10%, 30% +8%, 50% +4%. The patch expected 2.4 on average and 3.4 was measured. Whether the rest is settling isn't known: it wasn't measured after an hour.
- **Near black in HDR isn't too dark.** From 0.2 to 5 nits it reads 10 to 16% above an even scale from the 100-nit reading.
- P3 red, green, cyan and magenta at 100% and green at 75% are outside the projector's own colors (red 0.671, 0.328, green 0.307, 0.680), so they aren't in the averages.
- A first set of readings was thrown out. LD Power is kept per picture mode, so going to HDR and back moved the laser from 100 to 46 and up again, and two minutes later dark blue read 16% too bright.

## Safety review of v1.2.0, and four fixes (Dec 30)

An independent review of the released files for every NZ model and the NP5: JVC's own patched code against a simulated projector, about 8,000 runs. Nothing in v1.2.0 can damage a projector. The NP5 gets no corrections and no laser commands. Four small problems, fixed since, each shown with v1.2.0 first:

1. **Closing the window during a calibration** (Alt+F4, Windows shutting down). AutoCal ends the calibration at once here, without waiting like Stop does, so a color matrix could be stored only partly. In AutoCal 14 it also sends the full-screen window first, in between. Now it waits for the write like Stop, ends the calibration, and only then takes the window down. Test: closed while a matrix was being stored in 12 parts. Before: cut off at part 2 on AutoCal 13 and 14. Now: stored completely, and nothing sent in between.
2. **An update from v1.1 that can't replace the exe** left v1.1's exe with the new DLL, and AutoCal 14 crashed at the start of a calibration. JVC's own files now go back before the DLL is replaced. Test: update with the exe, then the sensor DLL, held open by another program. AutoCal still loads every method, and patching again works.
3. **No answer while the picture is put back.** After three tries AutoCal goes on as if it had worked, and its switch back to normal mode hides that. The patch now checks each window register, the pattern switch and Dynamic Control right after sending them. Test: projector goes silent at random moments. Before: no repair note in about 28% of the runs. Now: always one. A projector that answers but refuses a command has nothing to put back and gets no note. The repair after a crash checks the same way, so it doesn't say that everything is back while a window is still up. The "full screen" window can't reach an NP5 anymore.
4. **An AutoCal 13 `.exe.config` cut off by a power cut** counts as damaged now, so patching and Restore replace it. One that was edited by hand is still left alone.

The reviewer tested these fixes as well, and found the last two points of 3 in a first version of them. Nothing hangs when the window closes: normal end, never started, already ended, or in the middle of a calibration.

Not run on a real projector. The commands are the same as before; the pattern switch (register 1920) is sent once more at the end.

## Not tested yet

- SAVE on any other model. A review ran AutoCal's own SAVE code on simulated flash: 48 cases on AutoCal 13 and 64 on 14, all right.
- The lower laser levels after a SAVE with the 50% weight, and greys at 100 an hour after the last laser change.
- The unlock code box (from v1.1.1, now in 1.2 as well) with a real locked meter. Its 36 tests pass with a simulated one.
- Stop during the second store of the colors on the real projector (only read through).
- Apertures other than 0 since the color step changed. AutoCal's built-in factor for -8 is off by itself.
- The filter, other picture modes, the NZ700, and every other model.
- HDR at other laser levels, HLG and HDR10+.
- Whether Dynamic Control uses the lowest laser level, and colors while it dims the laser.
- Ambient with the grey correction on the real meter.
- The straight-line decoding near black at gammas other than 2.4.
- Gamma Step Normal and Quality with the corrections, and a calibration at an LD Power other than 100.
- The "Undoing the corrections" window on screen.
