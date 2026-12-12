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

Release steps: bump the version in `src\EncodeMedia.cs`, push, tag `vX.Y.Z` and push the tag, then add notes to the draft release and publish it. The app and installer aren't code-signed, so Windows SmartScreen shows "Windows protected your PC" on first run (the README explains *More info > Run anyway*).

## How it works

- **Output folder**: chosen in the app the first time and remembered (`%APPDATA%\EncodeMedia\settings.ini`). There is no built-in default.
- **Temporary files**: an `EncodeMedia-Temp` folder inside the output folder (same drive, so the finished file is moved in instantly). Files are built there and only moved to the output folder when complete; the temp folder is removed when empty. It contains a `.plexignore` so Plex skips it.
- **Logs**: `%LOCALAPPDATA%\EncodeMedia\Logs` - one log per file plus `encode_summary.csv` (**Logs** in the app).
- **Progress**: the app runs the script hidden with `-GuiMode` and shows each step, percentage, speed and time left, plus the script output. Cancel stops the encode and removes the unfinished file's temp files (a Dolby Vision file whose video is already encoded keeps it, so the next run resumes).
- **Quality** (per file - the choices under *Encode with* set the selected files, or all files when none is selected; new files get the last choice):

  | Preset | Video bitrate | Starting number QSV / NVENC / CPU |
  |---|---|---|
  | Low | 2-3 Mbps | 25 / 27 / 25 |
  | Medium | 3-5 Mbps | 23 / 25 / 23 |
  | High (default) | 5-8 Mbps | 21 / 23 / 21 |
  | Very High | 8-10 Mbps | 19 / 21 / 19 |

  The range is never set above 90% of the source's own video bitrate (a 5.4 Mbps source on Very High is aimed at 3.7-4.9 Mbps), since a higher bitrate than the source only makes the file bigger. "Balanced" from earlier versions is read as Medium, and "Extreme" (10-15 Mbps, removed in 2.6) as Very High.

  Before each encode, 8 samples of 15 s spread over the film are encoded and the quality number (QSV `global_quality`, NVENC `cq`, x265 `crf`) is adjusted until the predicted video bitrate is inside the range (up to 4 tries, about 1-2 minutes). The whole film is then encoded at that constant quality, so the result lands in or close to the range. The range is for the video only; kept audio tracks add to the file (TrueHD Atmos can add 3-6 Mbps). Settings: `$QualityPresets`, `$QualityLimits`, `$SampleCount` in the script.
- **Average bitrate** (*kbps*, the last quality choice, like HandBrake's "Avg Bitrate"): type a video bitrate in kbps (500-80000) and the whole film is encoded to that average, with no sampling. VBR with peaks up to 2x the target (QSV `-b:v/-maxrate/-bufsize`; NVENC VBR with multipass; x265 average bitrate). File size is predictable, but quality varies with the film: easy scenes get more than they need, grainy or dark ones may get too little. On the command line: `-Quality 9000k`. Remembered as `Bitrate=` in settings.ini.
- **Remove** (*Encode with*; all on by default): tags, chapters, cover art / attachments, track names (the name of every video, audio and subtitle track, cleared with mkvpropedit after the encode).
- **No hard bitrate cap**: constant-quality encoding (QSV ICQ, NVENC VBR with `-cq`, x265 CRF) at the number picked from the samples, so easy and hard scenes still get what they need.
- **Resolution**: 1080p or 720p - the picture is scaled down to fit 1920x1080 / 1280x720, never up.
- **HDR** (`-Hdr Keep|HDR10|SDR`, 11th field of the file list `keep|hdr10|sdr`, the *HDR* selector under *Resolution*, default in Settings as `DefHdr=`): only changes HDR sources. *Keep* is the usual path. *HDR10* takes the plain route and strips Dolby Vision RPUs from the bitstream (`-bsf:v dovi_rpu=strip=1`); HDR10+ isn't carried on that route. *SDR* tone maps PQ and HLG sources on the CPU (`zscale` to linear, `tonemap=hable`, back to BT.709 limited range, 10-bit; QSV gets `p010le` frames), drops DV, and tags the output BT.709. Dolby Vision profile 5 (no HDR10 base layer) is always kept, since stripping it would leave wrong colours.
- **Black bars** (`Find-Crop`, off with `-NoCrop`, app setting `RemoveBlackBars=`): `cropdetect=limit=0.1:round=2:reset=0` on the key frames (`-skip_frame nokey`) of 90 s at 6 points (10-90% of the film). The kept area is the union of the 6 results, so only what is black at every point is cut; bars under 1% of the height / width are ignored, and a result under half the picture (or fewer than 3 readable points) means no crop. QSV crops in the same `vpp_qsv` (`cw/ch/cx/cy`); the CPU path uses `crop` before `scale`; NVENC decodes on the GPU (`-hwaccel cuda`, frames to system memory) and crops and scales on the CPU, since `scale_cuda` can't crop. The scaling to 1080p / 720p is worked out from the cropped size. Dolby Vision RPUs are extracted with `dovi_tool --crop` (active area offsets set to 0).
- **Speed**: the slowest, most efficient GPU setting (QSV `slow`, NVENC `p7`). The CPU uses x265 `medium` (`$X265Preset`), since slower x265 presets take far longer for little gain.
- **Encoder** (`-Encoder Auto|NVENC|QSV|CPU`, the *Encoder* selector with the same names, default in Settings as `DefEncoder=`): before the run, a tiny test encode checks that the chosen encoder starts. *Auto* tries NVENC, then QSV, then the CPU. A chosen GPU encoder that fails stops the run with a message instead of falling back. The CPU path is libx265, Main 10 (`yuv420p10le`), with the software scaler; HDR10 adds `hdr10-opt=1:repeat-headers=1`, and Dolby Vision / HDR10+ go through the same RPU / metadata steps as on the GPU. One encode uses one encoder: ffmpeg can't share a single HEVC encode between the CPU and a GPU usefully, so there is no mixed mode.
- **Blu-ray / DVD sources** (a folder holding `BDMV` or `VIDEO_TS`, that folder itself, a drive root, or an `.iso`, which is mounted with `Mount-DiskImage` and dismounted afterwards):
  - Blu-ray titles are the playlists in `BDMV\PLAYLIST\*.mpls`, parsed by `Read-Mpls` (clip names and in/out times). Playlists under 2 minutes (`$MinTitleSeconds`) and duplicates are dropped. The main title is the longest playlist that doesn't repeat a clip (looping menus do).
  - A playlist is copied, unchanged, to `<name>.title<N>.disc.mkv` in the temp folder with `mkvmerge` (which joins its clips in order and handles seamless branching). If mkvmerge can't read the playlist, ffmpeg joins the playlist's `.m2ts` clips (`concat:`) instead. With no playlists, each `.m2ts` is a title.
  - DVD titles are the title sets (`VTS_xx_1.VOB`, `_2`, ...), largest first, joined with ffmpeg `concat:`.
  - The copy is then encoded like any other file. Disc folders are never deleted or replaced; an `.iso` can be. Encrypted discs fail at the copy step with a message.
  - The app shows the titles (`-ListAudio -DiscTitle N` prints `TITLE|number|label|seconds|bytes|main` lines before the tracks), and **Change title** re-reads the tracks of the chosen title. The title is the 9th field of the file list.
- **Free space** (`Test-FreeSpace`): for a disc, the title size x 1.02 + 1 GB before the copy. Before encoding, 2 x the estimated output + 1 GB on the output drive (estimate: the lower of the source size and the preset's max bitrate x duration, plus 15% of the source for audio). When replacing an original on another drive, the estimate + 512 MB there too. A failed check fails that movie (step "Checking free space") before anything is written.
- **Replace the original** (`-ReplaceSource`, 8th field `replace`): after the length check, the output is moved next to the original as `<name>.mkv` and the original is removed. Disc folders are never replaced. If the check fails, the original is kept and the output stays in the output folder.
- **Recycle Bin** (`-RecycleSource`, on by default in the app, `RecycleSource=` in settings.ini): removed originals go to the Recycle Bin through `SHFileOperation` (`FO_DELETE` with `FOF_ALLOWUNDO`). `Test-CanRecycle` first checks that the file is on a fixed local drive and that the drive's Recycle Bin is on (`NukeOnDelete`) and large enough (`MaxCapacity` in `HKCU\...\Explorer\BitBucket\Volume\{GUID}`, default 5% of the drive). If it can't take the file, the original is kept (and not replaced), and the log says why.
- **When done** (app only, next to the Encode button): *Nothing / Sleep / Shut down*. After the last run of the queue ends without a cancel, a 60-second countdown with Cancel, then `Application.SetSuspendState` (sleep) or `shutdown.exe /s /t 0`. The choice resets to *Nothing* afterwards. A tray balloon announces the finish when the window isn't in front.
- **Keep awake** (app only): `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)` while a run is going and not paused; the display may still turn off.
- **Pause** (app only): the script and every process below it (found with a Toolhelp snapshot, looked at twice) are suspended with `NtSuspendProcess`, each exactly once, and the same ones resumed with `NtResumeProcess`. Cancel resumes first, then ends the tree. Speed, fps and time left come from the last 30 s of ffmpeg's progress (a gap of over 5 s between reports starts the window again), since ffmpeg's own figures are averages since it started.
- **Usage** (app only): a `UsageMeter` in a third column of the tracks pane (hidden below a 1000 px window), fed once a second from a pool thread: CPU from `GetSystemTimes`, RAM from `GlobalMemoryStatusEx`, GPU from the `GPU Engine` performance counters (`ReadCategory`, *Utilization Percentage* added up per engine over all processes, the busiest engine of each card shown; Intel Quick Sync shows on the 3D and video decode engines). There is one GPU bar per graphics card: `FindGpuCards` lists the adapters with DXGI (`CreateDXGIFactory1` / `EnumAdapters1`, LUID and vendor id), leaves out software and Microsoft adapters (Basic Render, Remote Desktop) and cards with no engines in the counters, and names them by maker (*Intel*, *NVIDIA*, *AMD*, numbered when two match). A single card is labelled *GPU*. With four or more rows the rows get a little lower. Purple below 70%, `Caution` yellow 70-90%, red above 90%.
- **Limit** (app only, `UsageLimit=` 50-100 in steps of 5, 100 = off): the script is put in a job object with a hard CPU rate cap (`JobObjectCpuRateControlInformation`); every 2 s any process of the tree that isn't in the job is added. During a GPU encode step (`@@STEP` text with "Encoding video (" and not "CPU x265"), or for every step when the job can't be made, a thread suspends the tree for the rest of each 200 ms cycle (`NtSuspendProcess` on handles opened with `PROCESS_SUSPEND_RESUME`). Suspends nest with Pause; Cancel lets go of the cycle first. Save in Settings applies the new limit to the running encode.
- **Old logs** (app only, `DeleteOldLogs=`, off by default): at start-up and after Save in Settings, `*.log` files in the log folder not written for 30 days are deleted on a background thread; the CSVs are kept. The app's log folder follows `ENCODEMEDIA_DATA` like the script's.
- **Update check** (app only, off by default, `CheckUpdates=`): asks `https://api.github.com/repos/djaycva/cVa-Encoder-for-Plex/releases/latest` for `tag_name` and `html_url` only, on a background thread. A newer version shows a header button that opens the release page. Nothing is downloaded.
- **Settings window**: the explanations are behind info dots (`InfoDot` after a section heading via `HelpHead`, or `ToggleSwitch.Help`, drawn after the switch text; a click on that dot doesn't flip the switch). Hovering, or tabbing to a dot, shows the text in a `HelpCard`, a borderless window that never takes the focus (`WS_EX_NOACTIVATE`). Empty text boxes show placeholder text (`EM_SETCUEBANNER`).
- **Settings** (`%APPDATA%\EncodeMedia\settings.ini`): defaults from the Settings window are `DefTickAudio`, `DefTickSubs`, `DefQuality`, `DefBitrate`, `DefResolution`, `DefHdr`, `DefEncoder`, `DefKeepTags`, `DefKeepChapters`, `DefKeepCover`, `DefKeepTrackNames`, `DefOutputFolder`, `DefReplace`, `RecycleSource`, `CheckUpdates`, `AlwaysShowLog`, `DefSubLang`, `DeleteOldLogs`, `RemoveBlackBars`, `UsageLimit`. The others (`OutputFolder`, `Quality`, `Bitrate`, `Resolution`, `Remove*`, `Theme`, `LastInputDir`) remember the last session.
- Window: a header with the size summary ("75.7 GB in 3 movies, about 19 GB after encoding"; during a run, what was saved so far) and text links (output folder, logs, Show log, Settings, dark/light, and an update button when one is found); the *Movies* list beside the *Encode with* pane (quality, resolution, encoder, what to remove, originals, save to); the selected movie's audio and subtitle tracks across the full width (about a quarter of the height); and a footer with the progress, *When done* and Encode N movies / Cancel.
  - Movie rows are drawn whole in the list's first column (the other columns are 0 wide and only hold data): name, what the movie gets or its status, a bar whose length is the original size with the estimated (or, when done, real) size filled in, and the two sizes. The estimate is the middle of the quality range (or the average kbps) plus the kept audio (copied tracks at typical bitrates, converted ones at the E-AC-3 / AAC rates), times the length from `-ListAudio`, never more than the original. The real size is parsed from the `@@RESULT` summary ("X -> Y").
  - Dark theme: graphite (#15171B window, #1C1F24 panes) with a purple accent (#8B6CF0, sizes #A98CFF); the light theme keeps its blue accent. Fonts: Segoe UI, with Bahnschrift for the summary and sizes (Segoe UI when missing). The log is in a separate, resizable window owned by the main one ("Show log"; it opens by itself when a file fails). It is placed below the main window the first time, closing it only hides it, and the main window never changes size. All controls are custom-drawn in `EncodeMedia.cs` (panes, buttons, switches, choice lists, progress bar, the summary line), so it still builds with the compiler that ships with Windows. The lists (`FlatListView`) never show a horizontal scroll bar (the style is removed in `WM_NCCALCSIZE`), since their rows are always fitted to the width.
- Dark mode by default; the sun/moon button in the header switches to light and is remembered (`Theme=` in settings.ini).
- Dolby Vision: extract RPU (and HDR10+) -> encode -> re-inject -> mux with mkvmerge. Profile 7 (UHD Blu-ray) RPUs are converted to profile 8.1 (`dovi_tool -m 2`), since the output is single-layer.
- HDR10 static metadata (mastering display, MaxCLL/MaxFALL): checked after every HDR encode; if the encoder did not carry it over, the source values are written into the MKV video track.
- Source deletion is only done when the video track of the output is as long as the source's (within 2 s); the whole-file length is not used, because audio can run longer than the picture.
- Per-file audio and subtitle track selection; each audio track copied or converted to E-AC-3 (640/448/224/128 kbps for 5.1/3-5 ch/stereo/mono) or AAC (ffmpeg's native encoder, 384/320/192/96 kbps), at most 5.1 (`-ac 6`). A track already in the target format with 6 channels or fewer is copied. The app's default for new movies is `DefAudio=copy|eac3|aac` in settings.ini (E-AC-3 leaves AC-3 tracks alone).
- **Subtitle files**: the 10th field of the file list. After the encode, `Add-ExternalSubs` muxes them in with mkvmerge (`--language`, `--forced-display-flag`, the file name as track name unless track names are removed). `.srt/.ass/.ssa` files that aren't valid UTF-8 get `--sub-charset` with the PC's ANSI code page. The app guesses the language from the name parts after the first dot (`en`, `eng`, `ger`, `English`, `pt-BR`) and keeps added files when a disc title's tracks are read again. With `DefSubLang=` (Settings, *Language of added subtitle files*, stored as a 2-letter code) every added file gets that language and the question is skipped; the forced flag still comes from the name. When a folder is added (`AddPaths`), `OfferFolderSubs` looks for `.srt/.ass/.ssa/.sup` in it and in a `Subs` / `Sub` / `Subtitles` folder (and the folders one level inside that), assigns them (one movie: all; several: the longest movie name the file name starts with, or the folder name inside `Subs`), asks once with a Yes/No list, then adds them (`AddFolderSubs`).
- **Subtitle tracks ffmpeg can't read** (ffprobe `codec_name` empty, `unknown` or `none`, such as USF or HDMV TextST): the plain route doesn't map them (ffmpeg would fail with "Subtitle codec none is not supported"); `Add-SourceSubs` copies them from the source with mkvmerge after the encode, after the other subtitle tracks, with their language, flags and names. If that fails, they are left out with a note and the movie still finishes. The Dolby Vision route muxes with mkvmerge anyway.
- Never overwrites outputs or sources; optional source deletion after the output is verified.

## Command line

```
src\Run-Encode.bat -FileList list.txt -OutputFolder E:\Movies -Quality High -Resolution 1080p -KeepSource
src\Run-Encode.bat -Quality VeryHigh  # encodes %LOCALAPPDATA%\EncodeMedia\Pending into the app's saved output folder
src\Run-Encode.bat -InputFile "D:\Discs\Film (2012)" -DiscTitle 2 -Encoder CPU -OutputFolder E:\Movies
```

Options of `Encode-Media.ps1`:

| Option | What it does |
|---|---|
| `-InputFile <paths>` / `-FileList <file>` | What to encode (files, folders, disc folders, `.iso`). |
| `-OutputFolder <folder>` | Where the results go. |
| `-Quality Low\|Medium\|High\|VeryHigh\|<n>k` | Preset, or an average bitrate such as `9000k`. |
| `-Resolution 1080p\|720p` | Largest picture size (never scaled up). |
| `-Hdr Keep\|HDR10\|SDR` | HDR sources: keep everything (default), HDR10 only (no Dolby Vision / HDR10+), or convert to SDR. Per movie in a file list. |
| `-NoCrop` | Keep black bars (by default they are found and cropped). |
| `-Encoder Auto\|NVENC\|QSV\|CPU` | Which encoder to use (default Auto). |
| `-KeepSource` | Don't delete the originals (without it they are deleted after a verified encode). |
| `-ReplaceSource` | Put the result where the original is and remove the original. |
| `-RecycleSource` | Send removed originals to the Recycle Bin; if it can't take one, keep it. |
| `-DiscTitle <n>` | Blu-ray / DVD title to encode (0 = main title). |
| `-KeepTags`, `-KeepChapters`, `-KeepCover`, `-KeepTrackNames` | Keep what is removed by default. |
| `-AudioMode Copy\|Eac3\|Aac`, `-AudioTracks 1,3` | Audio handling and which tracks to keep. |
| `-ListAudio` | Print the titles, the length (`DUR|seconds`, for the app's size estimate), and the audio and subtitle tracks of `-InputFile`, then exit (used by the app). |
| `-GuiMode` | Print `@@` progress lines for the app. |

The app passes a file list with one tab-separated line per movie:

```
path  audio  subs  convert  quality  1080p|720p  delete|keep  replace|""  discTitle|""  subtitleFiles|""  keep|hdr10|sdr
```

`audio` / `subs` are comma-separated track numbers. `convert` lists the audio tracks to convert, each as `number:eac3` or `number:aac` (a bare number means E-AC-3), e.g. `1:aac,3:eac3`. `subtitleFiles` is `path*language*forced`, several joined with `|`, e.g. `D:\Film.en.srt*en*0`.

### Testing hooks

These environment variables make testing safe on a PC that is also used for real encodes:

| Variable | Effect |
|---|---|
| `ENCODEMEDIA_DATA=<folder>` | Use this folder instead of `%LOCALAPPDATA%\EncodeMedia` for logs and the summary CSV. |
| `ENCODEMEDIA_TEST_FREE=<bytes>` | Pretend every drive has this much free space (tests the free-space stop). |
| `ENCODEMEDIA_TEST_POWER=1` | *Sleep* / *Shut down* count down for 3 s and only report what they would do. |
