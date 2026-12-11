# TWAIN data source (64-bit)

Lets TWAIN applications (NAPS2 9, GIMP, IrfanView ...) scan with the HP Scanjet 3770 through hpscan.
The source is listed as "HP Scanjet 3770 (hpscan)".

## Install
1. `build.cmd` (builds `bin\twain\`).
2. Elevated PowerShell: `powershell -ExecutionPolicy Bypass -File twain\install.ps1`
   copies `HpScan3770.ds`, `HpScan3770.Core.dll` and `hpscan.exe` to `C:\Windows\twain_64\HpScan3770\`.
3. Remove: `twain\install.ps1 -Remove`.

Log: `%LOCALAPPDATA%\hpscan\twain.log`. `HPSCAN_EXE` overrides the hpscan.exe location.

## How it works
`HpScan3770.ds` is a small IL stub exporting `DS_Entry`; it loads `HpScan3770.Core.dll` (same folder) which holds the
data source. Each scan starts `hpscan.exe` (16 bit, linear), then the image is gamma-corrected and delivered.
Needs the .NET Framework 4 runtime (part of Windows).

## Supported
Native (DIB) and memory transfer, 24/48-bit colour and 8/16-bit grey, 100/200/300/600/1200 dpi and 1200 x 2400, frame, A4/Letter,
units, indicators; own settings dialog with progress and cancel when the application asks for the UI.
Signals XFERREADY through the DSM callback or DAT_EVENT.

## Limits
- ICAP_XRESOLUTION/YRESOLUTION are enumerations {100, 200, 300, 600, 1200} and {100, 200, 300, 600, 1200, 2400}; any other value set is snapped to the nearest one (TWRC_CHECKSTATUS), and before a scan the pair is snapped (2400 only with X = 1200, else Y = X). Other resolutions may crash the scanner engine.
- Cancel asks hpscan to stop cleanly (`--cancel-file`); it is killed only if it has not exited after 30 s.
- One image per scan, flatbed only, no file transfer, no multi-page.
- 48-bit native transfer is a non-standard 48 bpp DIB; use memory transfer for 16-bit.
- Gamma is a fixed sRGB curve.
- Tests: `bin\twain\twain-harness.exe caps|scan24|scan48|scangray|ui [dpi|XxY]` (set `HPSCAN_EXE=bin\twain\fake-hpscan.exe` to test without the scanner).

## Preview and area selection
The preview, the area pane and the job runner/TIFF reader live in `src\common` and are compiled into both the TWAIN core and `HpScan3770.exe`; the app's Scan tab shares the same `preview.png`.
In the settings dialog (ShowUI) the Preview button scans the whole glass at 300 dpi colour (always 300: other
resolutions are unverified and 150 dpi once crashed the engine). Progress and Cancel use the normal scan path. The
result is gamma-corrected like a real scan, downscaled and shown in a pane with the glass aspect (215.9 x 297.2 mm).
- Select the area with the mouse: drag for a new rubber band, drag inside to move, drag edges/corners to resize. The
  pane, the x/y/w/h mm fields and the area presets (whole glass, A4, Letter, custom) stay in sync and are clamped to
  the glass. The dialog shows the resulting pixel size and approximate uncompressed size. Without a preview the glass
  outline is shown and can still be used. The area feeds ICAP_FRAMES / DAT_IMAGELAYOUT and the scan.
- Files in `%LOCALAPPDATA%\hpscan`: `preview.png` (last preview, shown with its age on reopening) and `twain-settings`
  (last resolution, mode, depth, size and area; applied when the dialog opens, so they override capabilities the
  application set before ShowUI).
- Test hooks: `HPSCAN_DATA_DIR` (replaces that folder), `HPSCAN_UI_TEST=preview` (dialog runs a preview and scripted
  mouse drags, then closes), `HPSCAN_UI_SHOT=<png>` (saves a screenshot of the dialog). Harness: `twain-harness.exe ui`.
