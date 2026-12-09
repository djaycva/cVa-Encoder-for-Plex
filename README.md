# cVa Encoder for Plex

Shrink your Plex movie library without losing what matters. cVa Encoder for Plex is a free Windows app that re-encodes movies to 10-bit HEVC (H.265) using your graphics card, so a 20-60 GB file usually ends up around 3-10 GB, while keeping Dolby Vision, HDR10+ and the audio and subtitle tracks you pick.

![cVa Encoder for Plex](docs/screenshot-dark.png)

- **Fast:** uses the video encoder on your GPU: NVIDIA (NVENC) or Intel Quick Sync
- **HDR kept:** Dolby Vision (profile 7 discs converted to 8.1, which Plex plays), HDR10+ and HDR10
- **Predictable sizes:** quality presets aimed at a bitrate range, or a fixed average bitrate
- **Your tracks only:** tick the audio and subtitle tracks to keep in each movie; audio can be copied or converted to E-AC-3 5.1
- **Clean files:** optionally removes tags, chapters, cover art and track names
- **Safe by default:** never overwrites anything; deleting the originals is off unless you turn it on

Not affiliated with Plex, Inc. "Plex" is used only to say what the app is for.

## Requirements

- Windows 10 or 11, 64-bit
- One of these:
  - an **NVIDIA** graphics card (GTX 10-series or newer)
  - an **Intel** processor with Quick Sync graphics (7th generation or newer for 10-bit HEVC; 11th generation or newer recommended)

  AMD graphics cards are not supported.
- [MKVToolNix](https://mkvtoolnix.download). The installer offers to install it for you.
- Free disk space on the output drive of roughly the size of the largest movie

## Download and install

1. Open the [latest release](https://github.com/djaycva/cVa-Encoder-for-Plex/releases/latest) and download **`cVa-Encoder-for-Plex-Setup-<version>.exe`** under *Assets*.
2. Run the downloaded file. The installer isn't code-signed, so Windows may show **"Windows protected your PC"**. Click **More info**, then **Run anyway**. (Signing is on the way: see the [code signing policy](#code-signing-policy).)
3. Follow the installer. If MKVToolNix isn't found, it asks to install it:
   - **Yes** installs it with winget (needs internet).
   - **No** skips it; you'll need to install it yourself before encoding.
4. Start **cVa Encoder for Plex** from the Start menu or the desktop shortcut.

**Updating:** download the newer setup and run it. It upgrades in place and keeps your settings.

## Getting started

1. **Choose where to save.** Under *Save to* on the right, click **Change** and pick a folder, such as a new folder in your Plex movies library. Use a different folder from the originals: files are never overwritten, so a movie that is already an `.mkv` in that same folder would be skipped.
2. **Add movies.** Click **Add files** or **Add folder**, or drag movies or folders onto the queue. Supported: `.mkv .mp4 .mov .m4v .avi .ts .m2ts .wmv .webm`.
3. **Tick the tracks to keep.** Click a movie in the queue. Its audio and subtitle tracks appear in *Tracks* below. **Nothing is ticked at first.** Tick at least one audio track for every movie, plus any subtitles you want. Unticked tracks are left out.
   - To convert an audio track (for example TrueHD or DTS) to E-AC-3 5.1, which most devices play directly, highlight it and click **Convert highlighted audio to E-AC-3 5.1 / copy**.
4. **Pick a quality** (see the table below). With no movie selected, the choice applies to every movie. With movies selected, it applies only to those, so each movie can have its own quality.
5. **Pick a resolution:** 1080p or 720p. Larger pictures are scaled down; smaller ones are never scaled up.
6. Click **Start**. Each movie shows its progress, speed and time left. You can cancel at any time.

**Adding movies while encoding:** you can keep adding movies (Add files, Add folder, or drag and drop) while a run is going. New movies show **New · not queued**. Tick their tracks, pick their quality, then press **Add to queue** (the Start button turns into it during a run). It queues the selected new movies, or all new movies if none is selected, and they show **Queued · next run**. Queued movies start by themselves when the current run ends, with the same output folder and options, and one summary appears at the end. Movies you never queued stay in the list for a later Start. Movies already in the running encode can't be changed or removed until it ends (Cancel stops it).

![Encoding in progress](docs/screenshot-encoding.png)

Encoded movies appear in the output folder only when they are complete. While a movie is being worked on, its files are kept in an `EncodeMedia-Temp` folder there, which Plex ignores.

### Which quality should I pick?

| Preset | Video bitrate | Typical 2-hour movie* | Good for |
|---|---|---|---|
| Low | 2-3 Mbps | 2-3 GB | phones, tablets, saving the most space |
| Medium | 3-5 Mbps | 3-5 GB | most TVs; animation |
| **High** (default) | 5-8 Mbps | 5-7 GB | big TVs; a good balance |
| Very high | 8-10 Mbps | 7-9 GB | large screens, grainy films |
| Extreme | 10-15 Mbps | 9-13 GB | when quality matters more than space |
| Average bitrate | your choice | bitrate × length | an exact size (like HandBrake's "Avg Bitrate") |

\* Video only. Kept audio tracks add to this, and a lossless track such as TrueHD Atmos can add several GB.

Before each movie, the presets spend 1-2 minutes encoding short samples. This finds the setting that lands in the range, and the whole movie is then encoded at a constant quality. A preset never aims above the original's own bitrate, so a file can't grow.

### Other options

- **Remove from the encoded files:** tags, chapters, cover art and track names. All are on by default; switch off what you want to keep.
- **Delete the source files:** deletes each original **permanently** (not to the Recycle Bin), but only after its encoded file has been checked to be complete. It turns itself off again after every run. **Keep a backup** until you're happy with the results.
- **Top-right buttons:** open the output folder, open the logs, and switch between dark and light mode.

![Light mode](docs/screenshot-light.png)

## Troubleshooting

**Windows says "Windows protected your PC".** This is expected for apps that aren't code-signed. Click **More info**, then **Run anyway**.

**"No audio track is ticked".** Click each movie in the queue and tick the audio track(s) to keep.

**A movie failed.** The log opens by itself at the bottom of the window. For full details, click the logs button (top right). It opens `%LOCALAPPDATA%\EncodeMedia\Logs`, which has one log per movie plus `encode_summary.csv`. Common causes:
- MKVToolNix isn't installed.
- The graphics driver is outdated. Update it from NVIDIA or Intel.
- The PC has neither an NVIDIA card nor Intel Quick Sync (for example only an AMD card).
- The output drive is full.

**A movie was skipped.** An encoded file with the same name already exists in the output folder. Nothing is overwritten, so move or delete the old one first.

**The file is bigger or smaller than I expected.** The bitrate range covers the video only; audio comes on top. Very clean or very grainy films can land slightly outside the range. Try the next preset up or down, or use *Average bitrate*.

**Where are my settings?** In `%APPDATA%\EncodeMedia\settings.ini`. Logs are in `%LOCALAPPDATA%\EncodeMedia\Logs`.

**How do I uninstall?** Go to **Settings > Apps > Installed apps > cVa Encoder for Plex > Uninstall**. It asks whether to delete your settings and logs too. Your encoded movies are never touched.

Found a bug or have an idea? [Open an issue](https://github.com/djaycva/cVa-Encoder-for-Plex/issues). Please attach the log of the movie concerned.

## Support the project

The app is free. If it saves you time or disk space, you can support it with the **Sponsor** button at the top of this page ([GitHub Sponsors](https://github.com/sponsors/djaycva)). It's entirely optional.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

Signed files are built by [GitHub Actions](.github/workflows/build.yml) from the source in this repository. Each release is signed only after a maintainer approves it. Only the app (`EncodeMedia.exe`) and the installer are signed with this certificate. The bundled FFmpeg, dovi_tool and hdr10plus_tool programs are included as published by their authors.

Team roles:
- Committers and reviewers: [djaycva](https://github.com/djaycva)
- Approvers: [djaycva](https://github.com/djaycva)

Changes from anyone else (pull requests) are reviewed by a committer before they are merged.

**Privacy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The only network use is the installer's optional MKVToolNix install with winget, which it asks about first.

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
