# HP Scanjet 3770 app

`bin\HpScan3770.exe` (built by `src\app\build.cmd`, called from `build.cmd`) is the scanner program: a window with two tabs, "Scan" and "Config", and the handler Windows runs when a scanner button is pressed. It uses `hpscan.exe` (same folder) for the actual scanning.

| Call | What it does |
|---|---|
| no arguments | The window "HP Scanjet 3770" |
| `--event scan\|copy\|share` | Handler Windows runs on a button press (it appends `/StiDevice:.. /StiEvent:..`). `--dry-run`: only logs what it would do, never scans, prints or opens |
| `--register` / `--unregister` | WIA persistent events for the buttons (needs admin; the Config tab starts it via runas). Registering also sets the event key's `DefaultHandler` to this app's handler, so Windows does not ask which program to run; unregistering puts back the driver's "Internal" handler (or removes the value) |
| `--watch` | Per-user background watcher: opens (or raises) the app when the scanner is plugged in (USB `VID_03F0&PID_2505`). Exits at once if "Open this app when the scanner is connected" is off |
| `--cleanup` | Removes the autostart value and stops the watcher |
| `--unregister-all` / `--install-handlers` | Installer helpers (admin, registry only, scanner not needed): remove every button registration of this app / in each scanner device instance leave one handler of this exe per button and make it the event's default (independent of the settings) |
| `--convert in.tif out.png\|jpg\|pdf` | Test helper (8 bit) |

## Scan tab
Everything needed to scan:
- **Preview** of the glass with a rubber-band area selection, the same as the TWAIN dialog: a whole-glass preview at 300 dpi colour, cached in `%LOCALAPPDATA%\hpscan\preview.png` and shared with the TWAIN source (the code is in `src\common`). The area follows the mm fields and the presets (whole glass, A4, A5, Letter, 10 x 15 cm, custom).
- **Scanner**: resolution (drop-down: 100, 200, 300, 600, 1200 or 1200 x 2400 dpi), colour/gray, 8/16 bit, area; shows pixel size and uncompressed size. Only those verified pairs are offered (150 dpi crashed the scanner engine); other values in settings.json snap to the nearest pair.
- **Output**: folder, name pattern (`{date}`, `{button}`), format TIFF/PNG/JPEG/PDF (JPEG and PDF are 8 bit; PDF = one JPEG image, written by the program), show in Explorer, open the file.
- **Copy**: printer (default or chosen), copies, fit to page.
- **Scan** (scan to file) and **Copy** (scan, then print; no file is kept) buttons, a progress bar and **Cancel** (hpscan `--cancel-file`, as in the TWAIN source).

## Config tab
- One group per hardware button: Scan, Copy and HP Instant Share (the third button, HP's old sharing service; assign anything). Each is None, Scan (uses the Scan tab's settings), Copy (scan and print with the Scan tab's copy settings) Open app (opens the app or brings it to the front) or Run command. The Scan button defaults to Scan; the others to None. **Test** runs the action now (not a dry run).
- **Run command**: program + arguments. `{file}` = the scanned file, `{device}` = the `/StiDevice:...` argument Windows passed (or the scanner's default id). "without scanning" runs the command without scanning first. A hidden `powershell`/`cmd` call (`-WindowStyle Hidden`) is started without a console window.
- **Windows setup**: whether the three buttons are registered, Register/Unregister; whether the TWAIN source is installed (`C:\Windows\twain_64\HpScan3770`), Install/Remove (runs `twain\install.ps1` elevated); a read-only list of other programs registered for the scanner's button events (registry `HKLM\SYSTEM\CurrentControlSet\Control\StillImage\Events`), which this app never changes. All three need admin rights (UAC prompt).

## Files
- Settings: `%APPDATA%\hpscan\settings.json`. `HPSCAN_SETTINGS` replaces the file path.
- Log: `%LOCALAPPDATA%\hpscan\app.log`. `HPSCAN_DATA_DIR` replaces that folder (preview cache, TWAIN settings, log).
- One action at a time (mutex `Local\hpscan-scan-button`); a press during a scan is ignored.
- Registration: one event per button whose action is not None, command `"<exe>" --event <name>`.
- hpscan writes linear data; the app converts its 16-bit TIFF with an sRGB curve (`src\common\Img.cs`) to the chosen depth and format.
- Open on connect: Config tab checkbox (`OpenOnConnect`, default on). The app keeps `HKCU\...\Run` value "HpScan3770 watcher" = `"<exe>" --watch` while it is on and starts/stops the watcher live (also at every start). One app window at a time (mutex `Local\hpscan-app`): a second start raises the running window. Tests: `HPSCAN_INSTANCE` (suffix of the mutex/event names), `HPSCAN_RUN_KEY` (Run key path), `--simulate-arrival [device name]` (exit 0 opened, 1 other device, 4 setting off).

## MSI installer

`bin\HpScan3770.msi` is built by `src\msi` (`makemsi.exe`, msi.dll P/Invoke plus makecab; `makemsi --check x.msi` runs a table self-check, `--dump x.msi Table` prints a table). Install runs `HpScan3770.exe --install-handlers` (deferred, SYSTEM) to set up the button handlers and then opens the app as the user (which creates the autostart value); a silent install (`/qn`) runs `--sync` instead, without a window. Uninstall runs `--unregister-all` (SYSTEM) and `--cleanup` (user). `--stop-watcher` runs first so the files are not locked.
