# cVa Encoder for Plex

Shrink your Plex movie library without losing what matters. cVa Encoder for Plex is a free Windows app that re-encodes movies to 10-bit HEVC (H.265) using your graphics card, so a 20-60 GB file usually ends up around 3-10 GB, while keeping Dolby Vision, HDR10+ and the audio and subtitle tracks you pick.

![cVa Encoder for Plex](docs/screenshot-dark.png)

- **Fast:** uses the video encoder on your GPU, NVIDIA (NVENC) or Intel Quick Sync, or the CPU (x265) on any PC
- **HDR kept:** Dolby Vision (profile 7 discs converted to 8.1, which Plex plays), HDR10+ and HDR10
- **Predictable sizes:** quality presets aimed at a bitrate range, or a fixed average bitrate
- **Your tracks only:** tick the audio and subtitle tracks to keep in each movie; audio can be copied or converted to E-AC-3 or AAC, and you can add your own subtitle files (.srt and others)
- **Blu-ray and DVD:** encodes disc folders, discs in a drive and `.iso` images, picking the main title for you (or the one you choose)
- **Clean files:** removes black bars (letterboxing) so they don't use bitrate, and optionally tags, chapters, cover art and track names
- **Tidy library:** optionally replaces each original with its encoded file, sending the original to the Recycle Bin
- **Safe by default:** every result is checked before an original is touched; deleting or replacing originals is off unless you turn it on, and the app checks for free space before each movie
- **Hands-off:** queue more movies while it encodes; the PC stays awake while encoding (pause any time), and can sleep or shut down when everything is done

Not affiliated with Plex, Inc. "Plex" is used only to say what the app is for.

## Requirements

- Windows 10 or 11, 64-bit
- For fast encoding, one of these:
  - an **NVIDIA** graphics card (GTX 10-series or newer)
  - an **Intel** processor with Quick Sync graphics (7th generation or newer for 10-bit HEVC; 11th generation or newer recommended)

  Without them (for example with only an AMD graphics card), the app encodes on the **CPU**, which works on any PC but is many times slower.
- [MKVToolNix](https://mkvtoolnix.download). The installer offers to install it for you.
- Free disk space on the output drive of roughly the size of the largest movie (the app checks this before each movie). For a Blu-ray or DVD, add room for a copy of the title.

## Download and install

1. Open the [latest release](https://github.com/djaycva/cVa-Encoder-for-Plex/releases/latest) and download **`cVa-Encoder-for-Plex-Setup-<version>.exe`** under *Assets*.
2. Run the downloaded file. The installer isn't code-signed, so Windows may show **"Windows protected your PC"**. Click **More info**, then **Run anyway**.
3. Follow the installer. If MKVToolNix isn't found, it asks to install it:
   - **Yes** installs it with winget (needs internet).
   - **No** skips it; you'll need to install it yourself before encoding.
4. Start **cVa Encoder for Plex** from the Start menu or the desktop shortcut.

**Updating:** download the newer setup and run it. It upgrades in place and keeps your settings. To hear about new versions, use **Check now** in Settings, or switch on the check at start-up (see [Settings](#settings-your-defaults)).

## Getting started

### The main window at a glance

- **Top:** how much your movies take now and about how much after encoding (during a run: how much you've saved so far). On the right: **Output folder**, **Logs**, **Show log**, **Settings** and the dark/light switch.
- **Movies** (left): one row per movie, with a size bar and the size before and after. **Add files**, **Add folder**, the bin button (remove the selected movies) and **Clear** are above the list.
- **Encode with** (right): quality, resolution, encoder, what to remove from the files, what to do with the originals, and where to save.
- **Audio of ..., Subtitles and Usage** (below the list): the tracks of the selected movie, and how busy the PC is (CPU, RAM and GPU).
- **Bottom:** the progress, *When done*, **Pause**, **Cancel** and **Encode N movies**.

### Step by step

1. **Choose where to save.** Under *Save to* in the *Encode with* pane on the right, click **Change** and pick a folder, such as a new folder in your Plex movies library. Use a different folder from the originals: files are never overwritten, so a movie that is already an `.mkv` in that same folder would be skipped.
2. **Add movies.** Click **Add files** or **Add folder**, or drag movies or folders onto the *Movies* list. Supported: `.mkv .mp4 .mov .m4v .avi .ts .m2ts .wmv .webm`, plus Blu-ray and DVD discs (see below).
3. **Tick the tracks to keep.** Click a movie in the list. Its audio and subtitle tracks appear below the list (*Audio of ...* and *Subtitles*). **Nothing is ticked at first.** Tick at least one audio track for every movie, plus any subtitles you want (**Select all** above each list ticks every track; press it again to clear them). Unticked tracks are left out.
   - **Audio output:** each audio track is copied as it is, or converted to **E-AC-3** or **AAC** (at most 5.1; 7.1 is downmixed, stereo stays stereo). Highlight one or more audio tracks, then choose **Copy**, **E-AC-3** or **AAC** under the list (*Highlighted audio*). The tag at the end of each track shows the result (*copy*, *E-AC-3 5.1*, ...; *left out* when unticked). Converting TrueHD or DTS to E-AC-3 makes a track most devices play directly; AAC suits phones, tablets and web browsers. A track that is already in the chosen format (5.1 or less) is copied. Settings chooses what new movies start with.
   - **Add subtitle file:** adds a subtitle file (`.srt`, `.ass`, `.ssa` or `.sup`) to the selected movie as an extra subtitle track. The app reads the language and "forced" from the file name where it can (for example `Film (2012).en.forced.srt`) and asks you to confirm them. Added files show as **+** with a *SRT file* tag (or the file's format); untick one to leave it out, or highlight it and press **Delete** to remove it. With a language set in Settings, files get that language without the question.
   - **Subtitle files in an added folder:** when you add a folder (**Add folder** or drag and drop) that has subtitle files next to the movies, or in a `Subs` / `Subtitles` folder inside it, the app asks once whether to add them. In a folder with one movie, every file goes to that movie; with several movies, a file goes to the movie whose name it starts with (or whose name is its folder inside `Subs`), and files that match none are left out. Each file gets the language from Settings; if none is set, you're asked for each file (Cancel skips that one). `.srt` files that aren't UTF-8 are read in your PC's code page, so accented letters come out right.
4. **Pick a quality** under *Encode with*: *Low*, *Medium*, *High*, *Very high*, or *kbps* to type an average bitrate (see the table below). The line above the choices shows the range and which movies it applies to. With no movie selected, the choice applies to every movie. With movies selected, it applies only to those, so each movie can have its own quality.
5. **Pick a resolution:** 1080p or 720p. Like the quality, it applies to the selected movies, or to all of them when none is selected; each movie's row shows its quality and resolution. Larger pictures are scaled down; smaller ones are never scaled up.
6. **Pick what happens to HDR** (under *Resolution*), set the same way per movie:
   - **Keep all** (default): Dolby Vision, HDR10+ and HDR10 stay.
   - **HDR10**: Dolby Vision and HDR10+ are left out and the HDR10 picture is kept, for TVs or players that show Dolby Vision badly (wrong colours, a purple or green tint).
   - **SDR**: the movie is converted to normal colours for screens without HDR. This runs on the CPU, so it's slower.

   Movies that aren't HDR are never changed. Dolby Vision profile 5 files (mostly streaming rips, with no HDR10 layer) always keep Dolby Vision.
7. **Leave the encoder on Auto** unless you have a reason not to (see [Other options](#other-options)).
8. Click **Encode N movies** (bottom right). The running movie shows its step and a progress line in its row, and the bottom of the window shows the speed and time left. While it encodes, Windows doesn't go to sleep by itself (the screen can still turn off). **Pause** stops the encode where it is, for example while you play a game, and **Resume** carries on; while paused the PC can sleep again. You can cancel at any time, paused or not.
   - **Usage** (right of *Subtitles*): bars for the CPU, memory (RAM, used of total) and GPU of the whole PC, other programs included, updated every second. The GPU bar shows the busiest part of the graphics card, as Task Manager does. A PC with two graphics cards (for example Intel built into the processor plus an NVIDIA card) gets a bar for each, named by maker; virtual adapters such as Remote Desktop are left out. A bar is purple below 70%, yellow from 70% to 90% and red above 90%. With a limit set in Settings, a white line on the CPU and GPU bars marks it. On a narrow window the bars are hidden.

**Sizes:** the big line at the top adds up your movies, for example *75.7 GB in 3 movies, about 19 GB after encoding*. Each movie's row shows its size as a bar: the whole bar is the original, the filled part the size after encoding, and the numbers on the right are the original (struck through) and the new size. Before encoding, the new size is an estimate from the quality and the film's length (plus the audio you keep); after a movie is done, its real size is shown. During a run, the top line counts what you've saved so far.

**Adding movies while encoding:** you can keep adding movies (Add files, Add folder, or drag and drop) while a run is going. New movies show **New · not queued**. Tick their tracks, pick their quality, resolution and HDR, then press **Add to queue** (the Encode button turns into it during a run). It queues the selected new movies, or all new movies if none is selected, and they show **Queued · next run**. Queued movies start by themselves when the current run ends, with the same output folder and "Remove from" options, and one summary appears at the end. Movies you never queued stay in the list for a later run. Movies already in the running encode can't be changed or removed until it ends (Cancel stops it).

![Encoding in progress](docs/screenshot-encoding.png)

**Blu-ray and DVD:** add a disc folder (one that holds `BDMV` or `VIDEO_TS`, or that folder itself), a disc in a drive, or an `.iso` image (with **Add files**). A folder of disc folders works too. Each disc is one movie, shown as *Name [Blu-ray]* or *[DVD]*. The app encodes the main title: on a Blu-ray the longest playlist (so a film split over several stream files is joined correctly; this needs MKVToolNix), on a DVD the largest title set. To pick another title, such as an extended cut, select the disc and click **Change title** next to *Audio of ...*. The app first copies the title, unchanged, into the temp folder (lossless), then encodes it like any other movie. The result is named after the disc folder, the `.iso` or the disc label. Copy-protected (encrypted) discs can't be read: use a decrypted backup. Disc folders are never deleted or replaced; an `.iso` file can be.

**Free space:** before each movie the app estimates how much room the temp files and the result need, and stops that movie with a clear message if the drive is too full (instead of failing halfway).

Encoded movies appear in the output folder only when they are complete. While a movie is being worked on, its files are kept in an `EncodeMedia-Temp` folder there, which Plex ignores.

### Which quality should I pick?

| Preset | Video bitrate | Typical 2-hour movie* | Good for |
|---|---|---|---|
| Low | 2-3 Mbps | 2-3 GB | phones, tablets, saving the most space |
| Medium | 3-5 Mbps | 3-5 GB | most TVs; animation |
| **High** (default) | 5-8 Mbps | 5-7 GB | big TVs; a good balance |
| Very high | 8-10 Mbps | 7-9 GB | large screens, grainy films |
| kbps (average bitrate) | your choice | bitrate × length | an exact size (like HandBrake's "Avg Bitrate") |

\* Video only. Kept audio tracks add to this, and a lossless track such as TrueHD Atmos can add several GB.

Before each movie, the presets spend 1-2 minutes encoding short samples. This finds the setting that lands in the range, and the whole movie is then encoded at a constant quality. A preset never aims above the original's own bitrate, so a file can't grow.

### Other options

- **Black bars:** before each movie the app looks for black bars above and below (or beside) the picture at 6 points in the film, and cuts them away, so a 2.39:1 film becomes for example 1920x800 instead of 1920x1080. Only what is black at all 6 points is cut, so a film whose picture changes shape (IMAX scenes) keeps its full picture. Plex plays both the same way. Switch it off in Settings (*Remove black bars*).
- **Encoder:** *Auto* (NVENC if it works, else QSV, else the CPU), *NVENC* (NVIDIA graphics), *QSV* (Intel Quick Sync Video) or *CPU*. One encoder is used for the whole run. *CPU* uses x265 (10-bit) and works on any PC, but is many times slower than a graphics card: a 2-hour film can take several hours. If the chosen graphics encoder can't be started on the PC, the run stops with a message; choose *Auto* then. A single encode can't be split between the CPU and the graphics card.
- **Remove** (in *Encode with*): tags, chapters, cover art (and other attachments) and track names are left out of the encoded files. All are on by default; switch off what you want to keep.
- **Originals: Delete** (delete the source files): removes each original, but only after its encoded file has been checked to be complete. Originals go to the **Recycle Bin** (a Settings choice, on by default). Where the Recycle Bin can't take a file (network or USB drives, a Recycle Bin that is switched off or too small for the file), the original is kept instead. With the Settings choice off, originals are deleted permanently. It turns itself off again after every run. During a run you can switch it on or off for the movies you add to the queue: whatever it is set to when you press **Add to queue** is used for those movies (they show "delete source"); the running encode keeps the choice it started with. While it is on, a line under it says whether originals go to the Recycle Bin or are deleted permanently. **Keep a backup** until you're happy with the results.
- **Originals: Replace** (replace the original files): once a movie's encode has been checked (its video is the same length as the original's), the new `.mkv` is saved where the original is, and the original is removed (to the Recycle Bin, as for *Delete*). For example, `Movies\Film.mp4` becomes `Movies\Film.mkv`, and `Movies\Film.mkv` is swapped for the new one. Switching it on also switches on *Delete*. If the check fails, the original is kept and the result goes to the output folder instead. Like *Delete*, it is reset after each run (to your Settings choice), and during a run it applies to the movies you add to the queue (they show "replace original").
- **When done** (next to the Encode button): *Nothing*, *Sleep* or *Shut down*. After the whole queue (including movies added during the run) has finished, a 60-second countdown appears with **Cancel**, then the PC sleeps or shuts down. It is used once and then goes back to *Nothing*; a cancelled run never triggers it. When the app isn't in front, a Windows notification also tells you the queue has finished.
- **Show log** (top right): opens the log in its own window, which you can move and resize; the main window keeps its size. Close it (or press **Hide log**) to put it away; it keeps everything written so far. It opens by itself when a movie fails.
- **Top right:** **Output folder**, **Logs** (the log folder), **Show log**, **Settings**, and the sun/moon button for dark or light mode. When an update check finds a newer version, a **Version X available** button appears there too.

### Settings (your defaults)

**Settings** (top right) opens the window, where you choose what the app starts with. Point at the small ⓘ next to a setting to see what it does.

![Settings window](docs/screenshot-settings.png)

- **Tracks of new movies:** tick all audio tracks and/or all subtitle tracks automatically when a movie is added (otherwise nothing is ticked).
- **Language of added subtitle files:** a code or name such as *en* or *English*. Every subtitle file you add (with **Add subtitle file** or from a folder) gets this language, and you aren't asked. Leave it empty to be asked for each file; the app then suggests the language from the file name.
- **Audio of new movies:** *Copy* (passthrough, the default), *E-AC-3* (converts every track that isn't already E-AC-3 or AC-3) or *AAC* (converts every track that isn't already AAC). You can still change each track in the main window.
- **Quality**, **Resolution** and **HDR and Dolby Vision** for new movies (including an average bitrate in kbps), and the **Encoder** the app starts with.
- **Remove black bars** (on by default): crops letterboxing, see *Black bars* above.
- **Keep from the original:** tags, chapters, cover art and attachments, track names. Ticked items are kept; the rest are removed.
- **Save to:** the default output folder. Leave it empty to start with the folder you used last.
- **Replace the original files:** start with *Replace the original files* (and so *Delete the source files*) ticked.
- **Send removed originals to the Recycle Bin** (on by default): used by *Delete* and *Replace*. Off = deleted permanently.
- **Updates:** **Check now**, or switch on *Check for updates when the app starts*. It only asks github.com for the latest version number; nothing is downloaded or installed by itself. When a newer version exists, a button at the top right opens its download page. Off by default.
- **Always show the log:** opens the log window at start-up and whenever an encode starts.
- **Delete logs older than 30 days** (off by default): when the app starts, the logs of single movies that are older than 30 days are deleted. The summary (`encode_summary.csv`) is always kept.
- **Limit encoding** (a slider, 50% to 100%; 100% = no limit, the default): keeps the PC usable while it encodes. The CPU work is held to that share of the processor. A graphics-card encode (NVENC or QSV) is paused for short moments so it runs only that share of the time, so its GPU bar moves a little. A lower limit makes encodes slower: at 50% they take about twice as long. A change applies right away, also to the encode that is running. Memory isn't limited.

Changes you make in the main window apply until you close the app; the next start uses your Settings again.

![Light mode](docs/screenshot-light.png)

## Troubleshooting

**Windows says "Windows protected your PC".** This is expected for apps that aren't code-signed. Click **More info**, then **Run anyway**.

**"No audio track is ticked".** The movie's row says *Tick an audio track to include it*. Click the movie and tick the audio track(s) to keep.

**A movie failed.** The log window opens by itself. For full details, click **Logs** (top right). It opens `%LOCALAPPDATA%\EncodeMedia\Logs`, which has one log per movie plus `encode_summary.csv`. Common causes:
- MKVToolNix isn't installed.
- The graphics driver is outdated. Update it from NVIDIA or Intel.
- *NVENC* or *QSV* is chosen as the encoder, but that one isn't available on this PC. Choose *Auto*.
- The output drive is full.

**A movie was skipped.** An encoded file with the same name already exists in the output folder (or, with *Replace the original files*, next to the original). Nothing is overwritten, so move or delete the old one first.

**"Not enough free space".** The message names the drive and how much is needed. Free up space there, or choose an output folder on another drive.

**A Blu-ray or DVD failed at "Copying the title".** The disc is most likely copy-protected. Use a decrypted backup of it.

**The CPU encoder is very slow.** That's normal: x265 on the CPU is many times slower than a graphics card. Use *Auto*, *NVENC* (NVIDIA) or *QSV* (Intel) if the PC has one of them.

**The Blu-ray encoded the wrong title** (for example a short bonus feature). Select the disc, click **Change title**, and pick the longer one. The main title is the longest playlist, so a disc with a longer extended cut picks that.

**The original wasn't deleted or replaced.** The log says why. The usual reason is that the Recycle Bin can't take the file (network or USB drive, or the Recycle Bin is off or too small), so the original was kept. The encoded movie is then in the output folder. Switch off *Send removed originals to the Recycle Bin* in Settings to delete such files permanently instead.

**The file is bigger or smaller than I expected.** The bitrate range covers the video only; audio comes on top. Very clean or very grainy films can land slightly outside the range. Try the next preset up or down, or choose *kbps* for an average bitrate.

**Where are my settings?** In `%APPDATA%\EncodeMedia\settings.ini`. Logs are in `%LOCALAPPDATA%\EncodeMedia\Logs`.

**How do I uninstall?** Go to **Settings > Apps > Installed apps > cVa Encoder for Plex > Uninstall**. It asks whether to delete your settings and logs too. Your encoded movies are never touched.

Found a bug or have an idea? [Open an issue](https://github.com/djaycva/cVa-Encoder-for-Plex/issues). Please attach the log of the movie concerned.

## Support the project

The app is free. If it saves you time or disk space, you can support it with the **Sponsor** button at the top of this page ([GitHub Sponsors](https://github.com/sponsors/djaycva)). It's entirely optional.

## Privacy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The only network use is the installer's optional MKVToolNix install with winget, which it asks about first, and the update check, which only runs when you press **Check now** or switch it on in Settings (it is off by default) and only asks github.com for the latest version number.

## For developers

How it's built, how the encoding works, and the command-line options: see the [developer guide](docs/DEVELOPMENT.md).

## License

The app's code is released under the [MIT License](LICENSE). It comes with no warranty.

The installer also includes these programs, each under its own license:
- FFmpeg (GPL-3.0)
- dovi_tool (MIT)
- hdr10plus_tool (MIT)

See [THIRD-PARTY-NOTICES](installer/licenses/THIRD-PARTY-NOTICES.txt). The license texts are installed to `licenses\` in the program folder.

Plex is a trademark of Plex, Inc. Dolby Vision is a trademark of Dolby Laboratories. HDR10+ is a trademark of HDR10+ Technologies, LLC.
