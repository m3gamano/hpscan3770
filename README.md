# hpscan: HP Scanjet 3770 scanner tools

48-bit colour and 1200 x 2400 dpi scanning for the **HP Scanjet 3770** (USB `03f0:2505`) on Windows 11.

Windows' WIA layer only offers this scanner in 24-bit colour, so the Windows scan app tops out
there. HP's own scan engine, `hpgt3770.dll`, which the 2006 HP driver installs, supports 8 and 16 bits per
channel, up to 1200 dpi across and 2400 dpi along. `hpscan` calls that engine directly through its COM
interface (`hpgt3770.scanner`, interface `IScanner`, described by the type library inside the DLL).

Three parts:

- `hpscan.exe`: command-line scanner (below).
- A 64-bit **TWAIN driver**, listed as "HP Scanjet 3770 (hpscan)" in TWAIN apps (NAPS2, GIMP, IrfanView ...): [docs/twain.md](docs/twain.md).
- **HpScan3770.exe**: the scanner app. A "Scan" tab (preview with area selection, settings, Scan and Copy) and a "Config" tab (the scanner's Scan, Copy and HP Instant Share buttons, Windows setup), and the handler Windows runs when a button is pressed: [docs/app.md](docs/app.md).

## Requirements

- The HP driver (`hpgt3770.inf`, provider Hewlett-Packard, 8.0.0.0) installed and the scanner plugged in.
  Windows 11 installs it by itself.
- Nothing else: the build uses the C# compiler that ships with Windows (.NET Framework 4.x).

## Build

```
build.cmd        -> bin\hpscan.exe, bin\HpScan3770.exe, bin\twain\
```

## Use

```
hpscan OUT.tif [--xdpi 1200] [--ydpi 1200] [--bits 16|8] [--mode color|gray]
               [--x mm] [--y mm] [--w mm] [--h mm] [--gamma linear|2.2] [--port \\.\UsbscanN]
               [--cancel-file PATH]
```

Defaults: the whole glass, 1200 x 1200 dpi, 16 bits per channel (48-bit colour), linear values.

- `--xdpi` max 1200 (optical); `--ydpi` max 2400. 1200 x 2400 gives pixels twice as tall as wide: the
  TIFF stores both resolutions, but some viewers show the image stretched. Halve the height in an editor,
  or keep the extra vertical sampling.
- `--x --y --w --h`: the area from the glass's top-left corner, in mm (glass 215.9 x 297.2 mm).
- `--gamma`: `linear` (raw sensor values, best for editing; tested) or a number such as `2.2` (untested).
- Output: uncompressed TIFF, 16-bit samples, little-endian, at most 4 GB. A4 at 1200 x 1200 x 48 bits is
  about 0.8 GB, at 1200 x 2400 about 1.6 GB. Linear 16-bit files look dark until levels or curves are
  applied.
- Ctrl+C cancels and leaves the scanner in a clean state; so does creating the `--cancel-file` (how other programs cancel). If the scanner stops answering for 3 minutes the
  tool gives up (unplug and replug the scanner then).
- Don't run it while another app (Windows Scan) is scanning.

Examples:

```
hpscan photo.tif
hpscan detail.tif --ydpi 2400 --x 10 --y 10 --w 100 --h 150
hpscan doc.tif --xdpi 300 --ydpi 300 --bits 8
```

`tools/tifcheck.py OUT.tif [preview.png]` (Python, standard library only) prints a scan's size, byte order
and how many distinct values it holds, and writes an 8-bit preview.

## Scanner app and buttons

Run `bin\HpScan3770.exe`. The Scan tab scans or copies right away. On the Config tab choose an action for each hardware button (scan to file, scan and print, open the app, run a command; the Scan button defaults to scan to file) and click Register (asks for admin rights once). Details: [docs/app.md](docs/app.md).

| Scan tab | Config tab |
|---|---|
| ![Scan tab: preview with area selection, resolution, colour, output and copy settings](docs/images/app-scan.png) | ![Config tab: actions for the three scanner buttons, Windows setup and TWAIN driver](docs/images/app-config.png) |


### Installer (MSI)

The build also writes `bin\HpScan3770.msi` (per-machine, x64; version in `src\version.txt`, written with msi.dll and makecab, no extra tools). It installs the app and `hpscan.exe` to `C:\Program Files\HP Scanjet 3770\`, the 64-bit TWAIN source to `C:\Windows\twain_64\HpScan3770\`, and a Start menu shortcut.

```
msiexec /i bin\HpScan3770.msi /l*v install.log     (from an elevated prompt, or accept the UAC prompt)
msiexec /x bin\HpScan3770.msi /l*v uninstall.log
```

Install sets up the scanner button handlers (Scan, Copy, Share) for the installed app, even with the scanner unplugged; if the HP driver is not installed yet, use the Config tab afterwards. Uninstall removes the button registrations, the "open on connect" autostart entry and the files. A newer version installed over an older one replaces it. Settings in `%APPDATA%` are kept.

## Documentation

- [docs/app.md](docs/app.md): the scanner app and its buttons.
- [docs/twain.md](docs/twain.md): the TWAIN data source.
- API reference: generated from the XML doc comments (see below).

The API reference is built with [DocFX](https://dotnet.github.io/docfx/) (`dotnet tool install -g docfx`) from the built assemblies and their XML docs, so run `build.cmd` first (it runs DocFX too when installed). By hand:

```
docfx docfx.json            # writes the site to _site\
docfx docfx.json --serve    # builds and serves it at http://localhost:8080
```

`_site\` and `obj\` are git-ignored.

## What was verified (2026-12-11)

| Scan | Result |
|---|---|
| 300 dpi, 48-bit, 60 x 60 mm | correct image, 73 s with lamp warm-up; about 41,000 distinct values |
| 1200 x 2400 dpi, 48-bit, 25 x 25 mm | 1180 x 2360 px, sharp, 33 s; about 42,000 distinct values |
| 300 dpi, 24-bit | correct |

The app and TWAIN source offer only 100, 200, 300, 600, 1200 and 1200 x 2400 dpi (X x Y); 150 dpi is not verified: a 150 dpi scan crashed HP's engine once (scanner needed a replug).
Not done yet: the transparency adapter (film) in the lid, gray mode, whole-page scans at 1200 x 2400.

## Notes on HP's engine

- Order: `OpenScannerSession(port, 1)` -> `LockScanner` -> `InitializeScanner` -> lamp on and warm-up ->
  `SetScannerParameters` -> `SetGammaTable` -> `StartScan` (calibrates) -> `ReadScanEx` until done ->
  `StopScan` -> `UnlockScanner` -> `CloseScannerSession`.
- Without `InitializeScanner` and a gamma table the image is garbage: samples look like they go through an
  uninitialised lookup table.
- Area and size are in 1/300 inch; scan mode 1 = colour, 2 = gray, 4 = black and white.
- The port is `\\.\UsbscanN`, and N changes when the scanner is replugged; the tool tries each port.
- Arrays must be passed as plain pointers (`MarshalAs(UnmanagedType.LPArray)`), not .NET's default
  SAFEARRAY, or the engine crashes.
