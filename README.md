# cVa Encoder for Plex

Batch re-encoder for a Plex library. Re-encodes movies to 10-bit HEVC (capped at 1080p or 720p) with the GPU - NVIDIA NVENC or Intel Quick Sync - keeping Dolby Vision and HDR10+. A Windows app picks the files, tracks and options and shows the progress; a PowerShell script does the encoding.

- Quality presets aimed at a bitrate range (2-3 up to 10-15 Mbps), or a fixed average bitrate
- Dolby Vision (profile 7 converted to 8.1) and HDR10+ kept; HDR10 metadata checked and repaired
- Choose the audio and subtitle tracks per file; audio copied or converted to E-AC-3
- Removes tags, chapters, cover art and track names if you want; optional source deletion after the output is verified
- Dark and light theme

Not affiliated with Plex, Inc. "Plex" is used only to say what the app is for.

## Install

1. Download `cVa-Encoder-for-Plex-Setup-<version>.exe` from [Releases](https://github.com/djaycva/cVa-Encoder-for-Plex/releases).
2. Run it. Windows SmartScreen may warn because the installer is not code-signed: click **More info > Run anyway**.
3. The installer checks for [MKVToolNix](https://mkvtoolnix.download) and offers to install it with winget.

Needs Windows 10 or 11 (64-bit) and an NVIDIA GPU or an Intel CPU with Quick Sync. FFmpeg, dovi_tool and hdr10plus_tool are included.

> **Back up first.** With "Delete the source files" on, originals are deleted permanently (not to the Recycle Bin) after the output is verified. The software comes with no warranty (see the license).

## Support the project

If the app saves you time or disk space, you can support it with the **Sponsor** button at the top of the repository page ([GitHub Sponsors](https://github.com/sponsors/djaycva)). It's entirely optional.

## License

The app's code is released under the [MIT License](LICENSE). The installer also contains third-party programs under their own licenses: FFmpeg (GPL-3.0), dovi_tool and hdr10plus_tool (MIT). See [installer/licenses](installer/licenses/THIRD-PARTY-NOTICES.txt); the texts are installed to `licenses\` in the program folder.

Called "Encode Media" before 2.2.0. The exe, the source files and the data folders keep the old `EncodeMedia` names so settings and logs carry over.

## Folder layout

```
Build.bat                 builds dist\EncodeMedia.exe and the installer
src\
  EncodeMedia.cs          the app (WinForms, C# 5 - built with the compiler that ships with Windows)
  Encode-Media.ps1        the encoder (PowerShell 5.1+)
  Run-Encode.bat          command-line launcher
installer\
  EncodeMedia.iss         Inno Setup script (install, upgrade, uninstall, MKVToolNix check)
  Make-Icon.ps1           draws EncodeMedia.ico
  EncodeMedia.ico
  licenses\               license texts of the bundled tools (installed with the app)
.github\FUNDING.yml       the Sponsor button
tools\                    third-party tools, not in git
  ffmpeg\ffmpeg.exe, ffprobe.exe        https://www.gyan.dev/ffmpeg/builds/
  dovi_tool\dovi_tool.exe               https://github.com/quietvoid/dovi_tool
  hdr10plus_tool\hdr10plus_tool.exe     https://github.com/quietvoid/hdr10plus_tool
dist\                     build output, not in git
archive\                  old copies from before git, not in git
```

MKVToolNix must be installed separately (`winget install -e --id MoritzBunkus.MKVToolNix`); the installer offers to do it.

## Building

```
Build.bat          app + installer  ->  dist\EncodeMedia.exe, dist\cVa-Encoder-for-Plex-Setup-<version>.exe
Build.bat exe      app only (run dist\EncodeMedia.exe straight from the repo)
```

The installer needs Inno Setup 6.3+ (`winget install -e --id JRSoftware.InnoSetup`).
For a new release, bump `AssemblyFileVersion` / `AssemblyVersion` at the top of `src\EncodeMedia.cs`; the installer takes its version from the exe and upgrades older installs in place (downgrades are refused).

## How it works

- **Output folder**: chosen in the app the first time and remembered (`%APPDATA%\EncodeMedia\settings.ini`). There is no built-in default.
- **Temporary files**: an `EncodeMedia-Temp` folder inside the output folder (same drive, so the finished file is moved in instantly). Files are built there and only moved to the output folder when complete; the temp folder is removed when empty. It contains a `.plexignore` so Plex skips it.
- **Logs**: `%LOCALAPPDATA%\EncodeMedia\Logs` - one log per file plus `encode_summary.csv` ("Open logs" in the app).
- **Progress**: the app runs the script hidden with `-GuiMode` and shows each step, percentage, speed and time left, plus the script output. Cancel stops the encode and removes the unfinished file's temp files (a Dolby Vision file whose video is already encoded keeps it, so the next run resumes).
- **Quality** (per file - the dropdown sets the selected files, or all files when none is selected; new files get the last choice):

  | Preset | Video bitrate | Starting number QSV / NVENC |
  |---|---|---|
  | Low | 2-3 Mbps | 25 / 27 |
  | Medium | 3-5 Mbps | 23 / 25 |
  | High (default) | 5-8 Mbps | 21 / 23 |
  | Very High | 8-10 Mbps | 19 / 21 |
  | Extreme | 10-15 Mbps | 17 / 19 |

  The range is never set above 90% of the source's own video bitrate (a 5.4 Mbps source on Extreme is aimed at 3.6-4.8 Mbps), since a higher bitrate than the source only makes the file bigger. "Balanced" from earlier versions is read as Medium.

  Before each encode, 8 samples of 15 s spread over the film are encoded and the quality number (QSV `global_quality`, NVENC `cq`) is adjusted until the predicted video bitrate is inside the range (up to 4 tries, about 1-2 minutes). The whole film is then encoded at that constant quality, so the result lands in or close to the range. The range is for the video only; kept audio tracks add to the file (TrueHD Atmos can add 3-6 Mbps). Settings: `$QualityPresets`, `$QualityLimits`, `$SampleCount` in the script.
- **Average bitrate** (last item in the quality list, like HandBrake's "Avg Bitrate"): type a video bitrate in kbps (500-80000) and the whole film is encoded to that average, with no sampling. VBR with peaks up to 2x the target (QSV `-b:v/-maxrate/-bufsize`; NVENC VBR with multipass). File size is predictable, but quality varies with the film: easy scenes get more than they need, grainy or dark ones may get too little. On the command line: `-Quality 9000k`. Remembered as `Bitrate=` in settings.ini.
- **Remove from the encoded files** (all ticked by default): tags, chapters, cover art / attachments, track names (the name of every video, audio and subtitle track, cleared with mkvpropedit after the encode).
- **No hard bitrate cap**: constant-quality encoding (QSV ICQ, NVENC VBR with `-cq`) at the number picked from the samples, so easy and hard scenes still get what they need.
- **Resolution**: 1080p or 720p - the picture is scaled down to fit 1920x1080 / 1280x720, never up.
- **Speed**: always the slowest, most efficient setting (QSV `slow`, NVENC `p7`).
- Encoder: always automatic - NVIDIA NVENC when an NVIDIA GPU is present and works, otherwise Intel Quick Sync. There is no setting for it.
- Window: header bar (output folder, logs, dark/light switch), the queue and the selected file's tracks on the left, settings on the right, and a footer with the progress and Start / Cancel. The log is folded away behind "Show log" (and opens by itself when a file fails). All controls are custom-drawn in `EncodeMedia.cs` (cards, buttons, switches, choice lists, progress bar), so it still builds with the compiler that ships with Windows.
- Dark mode by default; the sun/moon button in the header switches to light and is remembered (`Theme=` in settings.ini).
- Dolby Vision: extract RPU (and HDR10+) -> encode -> re-inject -> mux with mkvmerge. Profile 7 (UHD Blu-ray) RPUs are converted to profile 8.1 (`dovi_tool -m 2`), since the output is single-layer.
- HDR10 static metadata (mastering display, MaxCLL/MaxFALL): checked after every HDR encode; if the encoder did not carry it over, the source values are written into the MKV video track.
- Source deletion is only done when the video track of the output is as long as the source's (within 2 s); the whole-file length is not used, because audio can run longer than the picture.
- Per-file audio and subtitle track selection; audio copied or converted to E-AC-3 (max 5.1).
- Never overwrites outputs or sources; optional source deletion after the output is verified.

## Command line

```
src\Run-Encode.bat -FileList list.txt -OutputFolder E:\Movies -Quality High -Resolution 1080p -KeepSource
src\Run-Encode.bat -Quality VeryHigh  # encodes %LOCALAPPDATA%\EncodeMedia\Pending into the app's saved output folder
```
