# Developer guide

How cVa Encoder for Plex is built and how it works inside. For installing and using the app, see the [README](../README.md).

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

GitHub Actions (`.github/workflows/build.yml`) runs the same build on a clean Windows machine for every push to `main` and every pull request. It downloads the tools from their releases (checked against pinned SHA-256 hashes) and keeps the installer as an artifact of the run. Pushing a tag such as `v2.5.0` also attaches the installer to a draft release for that tag. To update a bundled tool, change its URL and hash in the workflow.

### Code signing (SignPath)

Releases are signed through [SignPath Foundation](https://signpath.org) (see the code signing policy in the README). On a `v*` tag the workflow builds the app (`Build.bat exe`), signs `EncodeMedia.exe`, builds the installer from the signed exe (`Build.bat installer`), then signs the installer. Each signing request waits for an approver in SignPath. Pushes to `main` are never signed.

Setup, once the project is accepted:
1. In SignPath, add GitHub.com as a trusted build system for the project and install the SignPath GitHub App on this repository.
2. Create two artifact configurations with the slugs `app` and `installer`, from `.signpath/artifact-configurations/app.xml` and `installer.xml`.
3. In the repository settings (Secrets and variables > Actions), add the secret `SIGNPATH_API_TOKEN` and the variable `SIGNPATH_ORGANIZATION_ID`. If the project or signing policy slug isn't `cVa-Encoder-for-Plex` / `release-signing`, also add `SIGNPATH_PROJECT_SLUG` / `SIGNPATH_SIGNING_POLICY_SLUG`.

Release steps: bump the version in `src\EncodeMedia.cs`, push, tag `vX.Y.Z` and push the tag, approve the two signing requests in SignPath, then add notes to the draft release and publish it.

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

  The range is never set above 90% of the source's own video bitrate (a 5.4 Mbps source on Very High is aimed at 3.7-4.9 Mbps), since a higher bitrate than the source only makes the file bigger. "Balanced" from earlier versions is read as Medium, and "Extreme" (10-15 Mbps, removed in 2.6) as Very High.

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
