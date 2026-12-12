#Requires -Version 5.1
<#
.SYNOPSIS
    HEVC batch re-encoder (NVIDIA NVENC or Intel QSV, picked automatically) with Dolby Vision / HDR10+ support,
    per-file logs and a CSV summary.

.DESCRIPTION
    Scans the Pending folder (top level only) and re-encodes every .mkv/.mp4/.mov to 10-bit HEVC.
    With -FileList or -InputFile it encodes exactly the files you give it instead (this is how EncodeMedia.exe
    hands over the files you picked), and -OutputFolder chooses where the results are saved.
    An existing output file is never overwritten, and neither is a source file.
    The encoder is chosen automatically: NVIDIA NVENC when an NVIDIA GPU is present and works, otherwise Intel QSV.
      - HEVC with Dolby Vision : RPU (and HDR10+ if present) is extracted, the video re-encoded, the metadata
                                 re-injected and the result muxed with mkvmerge.
      - Everything else        : plain encode (QSV handles hevc, h264, mpeg2video, vp9, av1 sources;
                                 NVENC falls back to software decoding for anything else).
    Audio and subtitles are passed through. Chapters and MKV tags are dropped.
    Output fits inside 1080p or 720p (never upscaled). Interlaced sources are deinterlaced.

    One log per file goes to LogDir. One CSV row per file goes to LogDir\encode_summary.csv.

.PARAMETER Quality
    Default quality preset: Low, Medium, High or VeryHigh (a FileList line can give a file its own),
    or an average video bitrate in kbps such as 9000k (like HandBrake's "Avg Bitrate").
    When omitted you are asked to choose from a menu.

.PARAMETER Resolution
    1080p (default) or 720p: the picture is scaled down to fit 1920x1080 or 1280x720, never up.

.PARAMETER InputFile
    A video file to encode instead of scanning the Pending folder. To pass several files use -FileList
    (when started with powershell.exe -File, only one value can be given to this parameter).

.PARAMETER FileList
    Text file with one video file path per line (UTF-8). Used instead of the Pending folder.

.PARAMETER OutputFolder
    Save the encoded files here. Created if it does not exist. When omitted, the folder last chosen in
    EncodeMedia.exe is used (OutputFolder in %APPDATA%\EncodeMedia\settings.ini); there is no built-in default.
    Temporary files go to an "EncodeMedia-Temp" folder inside the output folder and are removed when done.

.PARAMETER GuiMode
    Used by EncodeMedia.exe: no prompts, and progress is written as @@-prefixed lines on stdout for the app to show.

.PARAMETER KeepTags
    Do not remove MKV tags (by default all tags are removed).

.PARAMETER KeepChapters
    Keep the chapters of the source (by default they are dropped).

.PARAMETER KeepTrackNames
    Keep the names of the video, audio and subtitle tracks (by default they are removed).

.PARAMETER KeepCover
    Keep cover art and other attachments such as embedded fonts (by default they are dropped).

.PARAMETER KeepSource
    Never delete the source files, whatever DeleteSourceWhenDone says.

.PARAMETER Encoder
    Auto (default): NVIDIA NVENC if it works, else Intel Quick Sync, else the CPU. NVENC, QSV or CPU: only that one.
    CPU = x265 (software, preset medium): works on any PC, but is many times slower than a graphics card.

.PARAMETER NoCrop
    Keep black bars. By default bars found at every one of 6 points in the film are cropped away.
.PARAMETER Hdr
    Keep (default): Dolby Vision, HDR10+ and HDR10 are kept as they are. HDR10: Dolby Vision (and HDR10+) are left
    out and the HDR10 picture is kept, for players that show Dolby Vision badly. SDR: HDR is converted to normal
    (BT.709) colours by tone mapping, for screens without HDR; this is done on the CPU and slows the encode down.
    Dolby Vision profile 5 has no HDR10 picture underneath and is always kept. SDR sources are never changed.
.PARAMETER RecycleSource
    Deleted sources go to the Recycle Bin instead of being deleted permanently. Where the Recycle Bin can't take a file
    (network or removable drives, Recycle Bin off or too small) the source is kept.

.PARAMETER DiscTitle
    With -ListAudio: which title of a Blu-ray / DVD to list the tracks of (1 = first in the TITLE list; 0 = the main title).

.PARAMETER ReplaceSource
    Replace each original: after the result is verified (video length within 2 seconds) it is saved as <source folder>\<name>.mkv
    and the source is deleted. Unverified results go to the output folder and the source is kept. Disc folders are never replaced.

.PARAMETER AudioMode
    Copy (default): audio tracks are passed through untouched. Eac3: every kept track is converted to E-AC-3
    (Dolby Digital Plus), Aac: to AAC; at most 5.1 (7.1 is downmixed, stereo stays stereo). Tracks that are already
    in the target format with 6 channels or fewer are copied, not re-encoded.

.PARAMETER AudioTracks
    Which audio tracks to keep, for every file. Comma separated: track numbers (1 = first audio track) and/or
    3-letter language codes, for example "1,3" or "eng,tam". Empty = keep all. If nothing matches, all tracks are kept.
    A FileList line may carry its own choice after a TAB character: path<TAB>1,3 (this overrides -AudioTracks).

.PARAMETER ListAudio
    With -InputFile: print the audio (TRACK|...) and subtitle (SUB|...) tracks of that file (used by EncodeMedia.exe) and exit.

.NOTES
    A FileList line may be:  path<TAB>audio tracks<TAB>subtitle tracks<TAB>audio tracks to convert (source track numbers, each optionally with :eac3 or :aac, default eac3; e.g. 1:aac,3)<TAB>quality preset<TAB>resolution (1080p or 720p)<TAB>delete or keep (the source after a verified encode; overrides -KeepSource)<TAB>replace (put the result where the source is, see -ReplaceSource)<TAB>disc title number (0 or empty = the main title)<TAB>subtitle files to add (path*language*forced, several separated by |; e.g. D:\Film.en.srt*en*0)<TAB>HDR (keep, hdr10 or sdr; see -Hdr)
    Inputs may also be Blu-ray / DVD folders (holding BDMV or VIDEO_TS) and .iso images: the main title is copied losslessly to an MKV
    in the temp folder and then encoded. Copy-protected (encrypted) discs can't be read.
    Subtitle tracks: empty = keep all, numbers (1 = first subtitle track) and/or language codes, or "none" = keep no subtitles.

.PARAMETER PauseAtEnd
    Wait for a key press before the window closes (useful when started by double-clicking a shortcut).

.EXAMPLE
    .\Encode-Media.ps1
.EXAMPLE
    .\Encode-Media.ps1 -Quality 18
.EXAMPLE
    .\Encode-Media.ps1 -FileList C:\Temp\list.txt -OutputFolder E:\Movies -Quality 18 -KeepSource
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$Quality = '',
    [ValidateSet('1080p', '720p')][string]$Resolution = '1080p',
    [string[]]$InputFile,
    [string]$FileList,
    [string]$OutputFolder,
    [switch]$KeepSource,
    [switch]$ReplaceSource,
    [switch]$RecycleSource,
    [ValidateSet('Auto', 'NVENC', 'QSV', 'CPU')][string]$Encoder = 'Auto',
    [int]$DiscTitle = 0,
    [switch]$KeepTags,
    [switch]$KeepChapters,
    [switch]$KeepCover,
    [switch]$KeepTrackNames,
    [switch]$NoCrop,
    [ValidateSet('Keep', 'HDR10', 'SDR')][string]$Hdr = 'Keep',
    [ValidateSet('Copy', 'Eac3', 'Aac')][string]$AudioMode = 'Copy',
    [string]$AudioTracks = '',
    [switch]$ListAudio,
    [switch]$PauseAtEnd,
    [switch]$GuiMode
)

$ErrorActionPreference = 'Stop'

# =====================================================================
#  SETTINGS - edit these
# =====================================================================
# ---- TOOLS AND FOLDERS ----
# The bundled tools live in a "tools" folder: next to this script when installed
# (C:\Program Files\Encode Media\tools\...), or one level up in the source folder (<repo>\src\ -> <repo>\tools\).
$ToolsDir = Join-Path $PSScriptRoot 'tools'
if (-not (Test-Path -LiteralPath (Join-Path $ToolsDir 'ffmpeg\ffmpeg.exe'))) { $ToolsDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools' }

# Per-user data (Program Files is read-only): logs and the CLI input folder. Settings are shared with EncodeMedia.exe.
$DataRoot     = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'EncodeMedia'
if ($env:ENCODEMEDIA_DATA) { $DataRoot = $env:ENCODEMEDIA_DATA }   # testing: keeps test logs away from the real ones
$LogDir       = Join-Path $DataRoot 'Logs'          # one <name>.log per file + encode_summary.csv
$InputDir     = Join-Path $DataRoot 'Pending'       # only used when no files are given (command-line use)
$SettingsFile = Join-Path (Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'EncodeMedia') 'settings.ini'
$TempFolderName = 'EncodeMedia-Temp'                # created inside the output folder, removed when empty
$CsvFile      = Join-Path $LogDir 'encode_summary.csv'
$OutputDir    = ''                                  # set in Invoke-Main: -OutputFolder, else the app's saved choice
$WorkDir      = ''

# MKVToolNix: the usual install folders, then the folder in its uninstall registry entry, then PATH.
function Find-MkvToolNix {
    param([string]$Exe)
    $dirs = @()
    foreach ($pf in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
        if ($pf) { $dirs += (Join-Path $pf 'MKVToolNix') }
    }
    foreach ($key in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MKVToolNix',
                       'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\MKVToolNix',
                       'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MKVToolNix')) {
        try {
            $u = [string](Get-ItemProperty -LiteralPath $key -ErrorAction Stop).UninstallString
            if ($u) { $dirs += (Split-Path -Parent $u.Trim('"')) }
        } catch { }
    }
    foreach ($d in $dirs) {
        $p = Join-Path $d $Exe
        if (Test-Path -LiteralPath $p) { return $p }
    }
    $cmd = Get-Command $Exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    return (Join-Path $env:ProgramFiles "MKVToolNix\$Exe")   # not found: Test-Setup reports this path as missing
}
$FFmpeg        = Join-Path $ToolsDir 'ffmpeg\ffmpeg.exe'
$FFprobe       = Join-Path $ToolsDir 'ffmpeg\ffprobe.exe'
$DoviTool      = Join-Path $ToolsDir 'dovi_tool\dovi_tool.exe'
$Hdr10PlusTool = Join-Path $ToolsDir 'hdr10plus_tool\hdr10plus_tool.exe'
$Mkvmerge      = Find-MkvToolNix 'mkvmerge.exe'
$Mkvpropedit   = Find-MkvToolNix 'mkvpropedit.exe'
# ---- END OF TOOLS AND FOLDERS ----

$EnableHdr10Plus = $true      # keep HDR10+ dynamic metadata on Dolby Vision files when the source has it
$StripTags       = $true      # remove all MKV tags (global, per-track, mkvmerge statistics tags); -KeepTags turns it off
$script:RemoveChapters = -not $KeepChapters   # drop the source chapters; -KeepChapters turns it off
$script:RemoveCover    = -not $KeepCover      # drop cover art and attachments; -KeepCover turns it off
$script:RemoveTrackNames = -not $KeepTrackNames   # clear the name of every track; -KeepTrackNames turns it off

$LogFfmpegOutput      = $true   # also copy ffmpeg's full output into each log
$DeleteSourceWhenDone = $true   # permanently delete the source (no Recycle Bin) after a verified encode

# Output size: the picture is scaled down to fit inside this box (never up). 1080p = 1920x1080, 720p = 1280x720.
$MaxWidth  = 1920
$MaxHeight = 1080
if ($Resolution -eq '720p') { $MaxWidth = 1280; $MaxHeight = 720 }

# Speed is always the slowest, best-compressing setting.
$QsvPreset   = 'slow'           # Intel QSV preset
$NvencPreset = 'p7'             # NVIDIA NVENC preset: p7 = slowest / best quality
$X265Preset  = 'medium'         # CPU (x265) preset: slower presets compress a little better but take far longer

# Quality presets: a video bitrate range in Mbps. Before each encode, short samples are encoded and the quality number
# (QSV global_quality / NVENC cq; lower = better and bigger) is adjusted until the predicted bitrate is inside the range.
# qsv / nvenc / cpu (x265 CRF) are the starting numbers; the NVENC and CPU ones are estimates.
$QualityPresets = [ordered]@{
    Low      = @{ Label = 'Low';       MinMbps = 2;  MaxMbps = 3;  qsv = 25; nvenc = 27; cpu = 25 }
    Medium   = @{ Label = 'Medium';    MinMbps = 3;  MaxMbps = 5;  qsv = 23; nvenc = 25; cpu = 23 }
    High     = @{ Label = 'High';      MinMbps = 5;  MaxMbps = 8;  qsv = 21; nvenc = 23; cpu = 21 }
    VeryHigh = @{ Label = 'Very High'; MinMbps = 8;  MaxMbps = 10; qsv = 19; nvenc = 21; cpu = 19 }
}
$QualityAliases = @{ Balanced = 'Medium'; Extreme = 'VeryHigh' }     # names used by earlier versions (Extreme was removed in 2.6)
$QualityLimits  = @(12, 36)     # the quality number is never set outside this (lowest = biggest)
$SampleCount    = 8             # samples spread over the film
$SampleSeconds  = 15
$DefaultPreset = 'High'

# =====================================================================
#  END OF SETTINGS
# =====================================================================

$VideoExtensions = @('.mkv', '.mp4', '.mov', '.iso')
$DecoderMap      = @{ hevc = 'hevc_qsv'; h264 = 'h264_qsv'; mpeg2video = 'mpeg2_qsv'; vp9 = 'vp9_qsv'; av1 = 'av1_qsv' }
$Hdr10Tags       = @('-color_primaries', 'bt2020', '-color_trc', 'smpte2084', '-colorspace', 'bt2020nc', '-color_range', 'tv')
$Sdr709Tags      = @('-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-color_range', 'tv')
$StripDvArgs     = @('-bsf:v', 'dovi_rpu=strip=1')   # removes Dolby Vision metadata an encoder would carry over

$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$script:LogFile   = $null
$script:Step      = 'start'
$script:EncodeQuality = 15          # the number for the active encoder, set per file from the preset
$script:QualityName   = 'High'
$script:FileQuality   = @{}          # full path (lower case) -> quality preset from the file list
$script:FileRes       = @{}          # full path (lower case) -> 1080p / 720p from the file list
$script:FileHdr       = @{}          # full path (lower case) -> keep / hdr10 / sdr from the file list
$script:DropDv        = $false      # this file: leave its Dolby Vision metadata out
$script:FileDelete    = @{}          # full path (lower case) -> $true / $false: delete the source after a verified encode
$script:RunDelete     = $true        # the run's delete choice (after -KeepSource)
$script:FileReplace   = @{}          # full path (lower case) -> $true: put the result where the source was (after verifying it)
$script:FileTitle     = @{}          # full path (lower case) -> disc title number (1 = first in the list; 0 = the main title)
$script:ProbeExtra    = @()          # extra ffprobe options (bigger probe for Blu-ray / DVD sources)
$script:RateRange     = $null        # @(min, max) Mbps of the active preset; $null for a fixed number
$script:PredictedMbps = $null        # video bitrate predicted from the samples
$script:TargetKbps    = 0            # average-bitrate mode ("9000k"); 0 = constant quality
$script:SampleAttempt = -1           # which encode attempt worked for the samples
$script:ActiveEncoder = 'qsv'          # set by Resolve-Encoder: 'nvenc', 'qsv' or 'cpu'
$script:ActivePreset  = $QsvPreset

# ---------------------------------------------------------------------
#  Logging
# ---------------------------------------------------------------------
function Write-Log {
    param([string]$Message)
    if (-not $script:LogFile) { return }
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'), $Message
    [System.IO.File]::AppendAllText($script:LogFile, $line + [Environment]::NewLine, $script:Utf8NoBom)
}

function Write-Info {
    param([string]$Message)
    Write-Host $Message
    Write-Log $Message
}

function Set-Step {
    param([string]$Name)
    $script:Step = $Name
    Write-Log "STEP: $Name"
    Send-Gui "STEP|$Name"
}

# ---------------------------------------------------------------------
#  Messages for EncodeMedia.exe (-GuiMode). One line each on stdout, starting with @@:
#    @@RUN|count                      @@FILE|index|count|full path|job folder
#    @@STEP|text                      @@PROGRESS|percent (-1 = unknown)|detail text
#    @@RESULT|ok/failed/skipped|full path|summary          @@ERROR|message
#    @@DONE|encoded|skipped|failed
#  Every other line is ordinary log text.
# ---------------------------------------------------------------------
function Send-Gui {
    param([string]$Text)
    if ($GuiMode) { [Console]::Out.WriteLine('@@' + ($Text -replace '[\r\n]+', ' ')) }
}

function Send-Progress {
    param([double]$Percent, [string]$Detail)
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    if ($GuiMode) {
        Send-Gui ('PROGRESS|{0}|{1}' -f $Percent.ToString('0.0', $inv), $Detail)
    }
    elseif ($Percent -ge 0) {
        Write-Progress -Activity $script:Step -Status ('{0}%  {1}' -f $Percent.ToString('0.0', $inv), $Detail) -PercentComplete ([int][math]::Min(100, $Percent))
    }
}

function Format-Size {
    param([double]$MB)
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    if ($MB -ge 1024) { return ($MB / 1024).ToString('0.00', $inv) + ' GB' }
    return $MB.ToString('0', $inv) + ' MB'
}

function Format-Clock {
    param([double]$Seconds)
    $t = [TimeSpan]::FromSeconds([math]::Max(0, [math]::Round($Seconds)))
    if ($t.TotalHours -ge 1) { return '{0}:{1:00}:{2:00}' -f [int][math]::Floor($t.TotalHours), $t.Minutes, $t.Seconds }
    return '{0}:{1:00}' -f $t.Minutes, $t.Seconds
}

# ffmpeg's own report (the full console text) is copied into the file's log. Works through the FFREPORT variable.
function Start-FfReport {
    if ($script:FfReportOk) {
        $env:FFREPORT = "file=$($script:LogDirFF)/_ffreport_$PID.tmp:level=32"   # one per run, so two runs never share it
    }
}

function Stop-FfReport {
    param([string]$Label)
    Remove-Item Env:FFREPORT -ErrorAction SilentlyContinue
    $tmp = Join-Path $LogDir "_ffreport_$PID.tmp"
    if ($script:LogFile -and (Test-Path -LiteralPath $tmp)) {
        $text = [System.IO.File]::ReadAllText($tmp)
        $nl = [Environment]::NewLine
        [System.IO.File]::AppendAllText($script:LogFile,
            $nl + "----- ffmpeg output: $Label -----" + $nl + $text + $nl + '----- end of ffmpeg output -----' + $nl,
            $script:Utf8NoBom)
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------------
#  Running external tools. Only the exit code is returned; text output is shown (console or app).
#  ffmpeg calls that include "-progress pipe:1" and mkvmerge calls with "--gui-mode" report a percentage:
#  pass the length of the source in seconds as -Duration for ffmpeg.
# ---------------------------------------------------------------------
function Invoke-Native {
    param([string]$Exe, [string[]]$ArgList, [double]$Duration = 0)
    $ErrorActionPreference = 'Continue'
    $p = @{ OutSec = 0.0; Speed = 0.0; Fps = ''; Frame = 0.0 }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    # ffmpeg's speed and fps are averages since it started, so after a pause (the app can suspend the encode) they
    # stay low for a long time. Speed, fps and time left are worked out from the last 30 seconds instead.
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $recent = New-Object System.Collections.Generic.List[double[]]
    & $Exe @ArgList 2>&1 | ForEach-Object {
        $line = "$_"
        if ($line -match '^(out_time_us|out_time_ms|speed|fps|frame|progress)=\s*(.*)$') {
            $k = $Matches[1]; $v = $Matches[2].Trim()
            $n = 0.0
            if ($k -eq 'out_time_us' -or $k -eq 'out_time_ms') {
                # both keys are in microseconds (out_time_ms is misnamed in ffmpeg)
                if ([double]::TryParse($v, [System.Globalization.NumberStyles]::Float, $inv, [ref]$n)) { $p.OutSec = $n / 1000000.0 }
            }
            elseif ($k -eq 'speed') {
                if ([double]::TryParse($v.TrimEnd('x'), [System.Globalization.NumberStyles]::Float, $inv, [ref]$n)) { $p.Speed = $n }
            }
            elseif ($k -eq 'fps') { $p.Fps = $v }
            elseif ($k -eq 'frame') { if ([double]::TryParse($v, [System.Globalization.NumberStyles]::Float, $inv, [ref]$n)) { $p.Frame = $n } }
            elseif ($k -eq 'progress') {
                $now = $clock.Elapsed.TotalSeconds
                # a gap of more than 5 s between reports (ffmpeg sends one every 0.5 s) means the encode was paused
                if ($recent.Count -gt 0 -and $now - $recent[$recent.Count - 1][0] -gt 5) { $recent.Clear() }
                $recent.Add([double[]]@($now, $p.OutSec, $p.Frame))
                while ($recent.Count -gt 2 -and $now - $recent[1][0] -ge 30) { $recent.RemoveAt(0) }
                $speed = $p.Speed; $fps = $p.Fps
                $span = $now - $recent[0][0]
                if ($span -ge 5) {
                    $speed = ($p.OutSec - $recent[0][1]) / $span
                    if ($p.Frame -gt 0) { $fps = (($p.Frame - $recent[0][2]) / $span).ToString('0.0', $inv) }
                }
                $pct = -1.0
                $parts = @()
                if ($Duration -gt 0) { $pct = [math]::Min(100.0, [math]::Max(0.0, $p.OutSec * 100.0 / $Duration)) }
                if ($speed -gt 0) { $parts += ('{0}x' -f $speed.ToString('0.00', $inv)) }
                if ($fps -and $fps -ne '0.00' -and $fps -ne '0' -and $fps -ne '0.0') { $parts += "$fps fps" }
                if ($Duration -gt 0 -and $speed -gt 0) { $parts += ((Format-Clock (($Duration - $p.OutSec) / $speed)) + ' left') }
                if ($v -eq 'end') { $pct = 100.0 }
                Send-Progress $pct ($parts -join '  |  ')
            }
        }
        elseif ($line -match '^#GUI#progress (\d+)%') {
            Send-Progress ([double]$Matches[1]) ''
        }
        elseif ($line -match '^(bitrate|total_size|out_time|dup_frames|drop_frames|stream_\d+_\d+_q)=') {
            # other ffmpeg -progress keys: not shown
        }
        elseif ($line.Trim()) {
            Write-Host ($line -replace '^#GUI#', '')
        }
    }
    return $LASTEXITCODE
}

# The ffmpeg options that turn on progress reporting and keep its own console output to errors only.
# (The full ffmpeg output still goes to the log file through FFREPORT.)
$FfQuiet = @('-hide_banner', '-nostats', '-loglevel', 'error', '-progress', 'pipe:1', '-stats_period', '1')

function Get-Prop {
    param($Obj, [string]$Name)
    if ($null -eq $Obj) { return $null }
    $p = $Obj.PSObject.Properties[$Name]
    if ($p) { return $p.Value }
    return $null
}

function ConvertTo-Seconds {
    param([string]$Text)
    $v = 0.0
    if ([double]::TryParse($Text, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$v)) {
        return $v
    }
    return $null
}

# Length of the first video track in seconds: from its first packet to the end of its last packet. Only the start and
# the last minute of the file are read, so this is quick even for large files. $Approx = whole-file duration (a hint).
function Get-VideoLengthSeconds {
    param([string]$Path, $Approx)
    $ErrorActionPreference = 'Continue'
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $first = & $FFprobe -v error -select_streams v:0 -read_intervals '%+#5' -show_entries 'packet=pts_time' -of 'csv=p=0' -i $Path
    $from = 0.0
    if ($Approx -and [double]$Approx -gt 90) { $from = [double]$Approx - 60 }
    $tail = & $FFprobe -v error -select_streams v:0 -read_intervals ($from.ToString('0.###', $inv) + '%') -show_entries 'packet=pts_time,duration_time' -of 'csv=p=0' -i $Path
    $start = $null; $end = $null
    foreach ($l in @($first)) {
        $v = 0.0
        if ($l -and [double]::TryParse(([string]$l).Split(',')[0], [System.Globalization.NumberStyles]::Float, $inv, [ref]$v)) {
            if ($null -eq $start -or $v -lt $start) { $start = $v }
        }
    }
    foreach ($l in @($tail)) {
        if (-not $l) { continue }
        $p = ([string]$l).Split(',')
        $t = 0.0; $d = 0.0
        if (-not [double]::TryParse($p[0], [System.Globalization.NumberStyles]::Float, $inv, [ref]$t)) { continue }
        if ($p.Count -gt 1) { [void][double]::TryParse($p[1], [System.Globalization.NumberStyles]::Float, $inv, [ref]$d) }
        if ($null -eq $end -or ($t + $d) -gt $end) { $end = $t + $d }
    }
    if ($null -eq $start -or $null -eq $end -or $end -le $start) { return $null }
    return $end - $start
}

function Get-DurationSeconds {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $out = & $FFprobe -v error -show_entries format=duration -of 'default=noprint_wrappers=1:nokey=1' -i $Path
    if ($LASTEXITCODE -ne 0 -or -not $out) { return $null }
    return (ConvertTo-Seconds ((@($out) | Select-Object -First 1).ToString().Trim()))
}

# ---------------------------------------------------------------------
#  Probing the source
# ---------------------------------------------------------------------
function Get-SourceInfo {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $raw = & $FFprobe -v error -select_streams 'v:0' -show_streams -show_format -of json -i $Path
    if ($LASTEXITCODE -ne 0 -or -not $raw) { return $null }
    try { $j = (@($raw) -join "`n") | ConvertFrom-Json } catch { return $null }
    $v = @($j.streams) | Select-Object -First 1
    if (-not $v) { return $null }

    $fps = [string](Get-Prop $v 'r_frame_rate')
    if ($fps -notmatch '^\d+/\d+$' -or $fps -eq '0/0') { return $null }

    $dv = $null
    $sideData = Get-Prop $v 'side_data_list'
    if ($sideData) {
        $dv = @($sideData) | Where-Object { ([string](Get-Prop $_ 'side_data_type')) -like 'DOVI*' } | Select-Object -First 1
    }
    $fieldOrder = [string](Get-Prop $v 'field_order')

    return [pscustomobject]@{
        Codec      = [string](Get-Prop $v 'codec_name')
        Width      = [int](Get-Prop $v 'width')
        Height     = [int](Get-Prop $v 'height')
        Fps        = $fps
        Transfer   = [string](Get-Prop $v 'color_transfer')
        FieldOrder = $fieldOrder
        Interlaced = (@('tt', 'bb', 'tb', 'bt') -contains $fieldOrder)
        IsHdr      = (([string](Get-Prop $v 'color_transfer')) -eq 'smpte2084')
        HasDv      = [bool]$dv
        DvProfile  = $(if ($dv) { [string](Get-Prop $dv 'dv_profile') } else { '' })
        Duration   = (ConvertTo-Seconds ([string](Get-Prop (Get-Prop $j 'format') 'duration')))
    }
}

# Black bars: cropdetect on the key frames of 6 stretches of the film. The picture kept is everything that wasn't
# black in at least one of them, so a film whose picture changes shape (IMAX scenes) is never cut into. Bars that
# add up to less than 1% of the height (or width) are left alone. Returns $null (nothing to crop) or W, H, X, Y.
function Find-Crop {
    param([string]$InFile, $Info)
    if ($NoCrop -or $Info.Duration -lt 120 -or $Info.Width -le 0 -or $Info.Height -le 0) { return $null }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $x1 = $Info.Width; $y1 = $Info.Height; $x2 = 0; $y2 = 0; $found = 0
    for ($i = 0; $i -lt 6; $i++) {
        Send-Progress (100.0 * $i / 6) ''
        $at = ($Info.Duration * (0.1 + 0.16 * $i)).ToString('0.000', $inv)
        $ffArgs = @('-hide_banner', '-nostats', '-loglevel', 'info', '-skip_frame', 'nokey', '-ss', $at, '-i', $InFile,
                    '-map', '0:v:0', '-t', '90', '-vf', 'cropdetect=limit=0.1:round=2:reset=0', '-an', '-sn', '-dn', '-f', 'null', '-')
        $ErrorActionPreference = 'Continue'
        $last = & $FFmpeg @ffArgs 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -match 'crop=(\d+):(\d+):(\d+):(\d+)' } | Select-Object -Last 1
        $ErrorActionPreference = 'Stop'
        if ($last -and $last -match 'crop=(\d+):(\d+):(\d+):(\d+)') {
            $cw = [int]$Matches[1]; $ch = [int]$Matches[2]; $cx = [int]$Matches[3]; $cy = [int]$Matches[4]
            if ($cw -le 0 -or $ch -le 0) { continue }
            $found++
            $x1 = [math]::Min($x1, $cx); $y1 = [math]::Min($y1, $cy)
            $x2 = [math]::Max($x2, $cx + $cw); $y2 = [math]::Max($y2, $cy + $ch)
        }
    }
    if ($found -lt 3) { return $null }   # mostly black or unreadable: don't guess
    $top = $y1 - ($y1 % 2); $bottom = $Info.Height - $y2; $bottom = $bottom - ($bottom % 2)
    $left = $x1 - ($x1 % 2); $right = $Info.Width - $x2; $right = $right - ($right % 2)
    if (($top + $bottom) -lt $Info.Height * 0.01) { $top = 0; $bottom = 0 }
    if (($left + $right) -lt $Info.Width * 0.01) { $left = 0; $right = 0 }
    $w = $Info.Width - $left - $right; $h = $Info.Height - $top - $bottom
    if (($top + $bottom + $left + $right) -eq 0 -or $w -lt $Info.Width / 2 -or $h -lt $Info.Height / 2) { return $null }
    return [pscustomobject]@{ W = $w; H = $h; X = $left; Y = $top; Top = $top; Bottom = $bottom; Left = $left; Right = $right }
}

# Builds the filter strings for both encoders: deinterlace if needed, crop black bars ($Crop from Find-Crop), scale
# down to fit MaxWidth x MaxHeight (keeping the shape), never upscale.
function Get-FilterPlan {
    param($Info, $Crop = $null)
    $scaledTo = ''
    $w = 0
    $h = 0
    $srcW = $Info.Width; $srcH = $Info.Height
    if ($Crop) { $srcW = $Crop.W; $srcH = $Crop.H }
    $doScale = ($srcW -gt $MaxWidth -or $srcH -gt $MaxHeight)
    if ($doScale) {
        $f = [math]::Min($MaxWidth / $srcW, $MaxHeight / $srcH)
        $w = [int][math]::Floor($srcW * $f); $w = $w - ($w % 2)
        $h = [int][math]::Floor($srcH * $f); $h = $h - ($h % 2)
        $scaledTo = "${w}x${h}"
    }

    # Intel QSV: one vpp_qsv filter (crop, deinterlace and scale in one pass on the GPU)
    $vppArgs = @()
    if ($Info.Interlaced) { $vppArgs += 'deinterlace=2' }
    if ($Crop) { $vppArgs += "cw=$($Crop.W)"; $vppArgs += "ch=$($Crop.H)"; $vppArgs += "cx=$($Crop.X)"; $vppArgs += "cy=$($Crop.Y)" }
    if ($doScale) { $vppArgs += "w=${w}"; $vppArgs += "h=${h}" }
    elseif ($Crop) { $vppArgs += "w=$($Crop.W)"; $vppArgs += "h=$($Crop.H)" }
    $qsvVf8 = $null
    if ($vppArgs.Count -gt 0) { $qsvVf8 = 'vpp_qsv=' + ($vppArgs -join ':') }

    # NVIDIA: CUDA filters (fast path) and software filters (fallback)
    $cudaPre = ''
    $swPre = ''
    if ($Info.Interlaced) { $cudaPre = 'yadif_cuda=mode=0,'; $swPre = 'yadif=mode=0,' }
    if ($Crop) { $swPre += "crop=w=$($Crop.W):h=$($Crop.H):x=$($Crop.X):y=$($Crop.Y)," }   # the CUDA filters can't crop: see Get-EncodeAttempts
    $cudaScale = ''
    $swScale = ''
    if ($doScale) {
        $cudaScale = "w=${w}:h=${h}:"
        $swScale = "scale=w=${w}:h=${h}:flags=lanczos,"
    }

    # HDR to SDR (see -Hdr): to linear light, tone mapped (Hable) into BT.709, after the crop and the scaling
    $tm = 'zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,'

    return [pscustomobject]@{
        ScaledTo = $scaledTo
        Crop     = $Crop
        Sdr      = $false
        SdrVf    = "${swPre}${swScale}${tm}format=yuv420p10le"
        SdrVfQsv = "${swPre}${swScale}${tm}format=p010le"
        QsvVf10  = 'vpp_qsv=' + ((@($vppArgs) + 'format=p010le') -join ':')
        QsvVf8   = $qsvVf8
        NvVfCuda = "${cudaPre}scale_cuda=${cudaScale}format=p010le:interp_algo=lanczos"
        NvVfSw   = "${swPre}${swScale}format=yuv420p10le"
    }
}

# ---------------------------------------------------------------------
#  Audio: which tracks to keep, and copy or E-AC-3
# ---------------------------------------------------------------------
$script:FileAudio = @{}        # full path (lower case) -> audio track choice from the file list
$script:FileConv  = @{}        # full path (lower case) -> audio track numbers to convert ("2,3:aac": 2 to E-AC-3, 3 to AAC)
$script:FileExtSubs = @{}      # full path (lower case) -> subtitle files to add ("path*lang*forced|...")
$script:FileSubs  = @{}        # full path (lower case) -> subtitle track choice from the file list
$script:SubPlan   = $null
$script:SubLater  = @()    # kept subtitle tracks ffmpeg can't read: copied from the source with mkvmerge after the encode
$script:AudioPlan = $null
$script:AudioNote = ''

function Get-AudioStreams {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $raw = & $FFprobe -v error @script:ProbeExtra -select_streams 'a' -show_streams -of json -i $Path
    if ($LASTEXITCODE -ne 0 -or -not $raw) { return @() }
    try { $j = (@($raw) -join "`n") | ConvertFrom-Json } catch { return @() }
    $list = @()
    $ord = 0
    foreach ($st in @($j.streams)) {
        $tags = Get-Prop $st 'tags'
        $disp = Get-Prop $st 'disposition'
        $list += [pscustomobject]@{
            Ord      = $ord
            Track    = $ord + 1
            Index    = [int](Get-Prop $st 'index')
            Codec    = [string](Get-Prop $st 'codec_name')
            Channels = [int](Get-Prop $st 'channels')
            Lang     = [string](Get-Prop $tags 'language')
            Title    = [string](Get-Prop $tags 'title')
            Default  = [int](Get-Prop $disp 'default')
        }
        $ord++
    }
    return $list
}

function Select-AudioStreams {
    param($Streams, [string]$Spec)
    $Streams = @($Streams)
    $script:AudioNote = ''
    if (-not $Spec -or -not $Spec.Trim()) { return $Streams }
    $tokens = @($Spec -split '[,;\s]+' | Where-Object { $_ })
    if (($tokens | Where-Object { $_ -ieq 'all' }) -or $tokens.Count -eq 0) { return $Streams }
    $picked = @()
    foreach ($st in $Streams) {
        $hit = $false
        foreach ($t in $tokens) {
            if ($t -match '^\d+$') { if ([int]$t -eq $st.Track) { $hit = $true } }
            elseif ($st.Lang -and ($st.Lang -ieq $t)) { $hit = $true }
        }
        if ($hit) { $picked += $st }
    }
    if ($picked.Count -eq 0) {
        $script:AudioNote = "Audio selection '$Spec' matched no track, so all audio tracks were kept; "
        return $Streams
    }
    return $picked
}

function Get-SubStreams {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $raw = & $FFprobe -v error @script:ProbeExtra -select_streams 's' -show_streams -of json -i $Path
    if ($LASTEXITCODE -ne 0 -or -not $raw) { return @() }
    try { $j = (@($raw) -join "`n") | ConvertFrom-Json } catch { return @() }
    $list = @()
    $ord = 0
    foreach ($st in @($j.streams)) {
        $tags = Get-Prop $st 'tags'
        $disp = Get-Prop $st 'disposition'
        $list += [pscustomobject]@{
            Ord     = $ord
            Track   = $ord + 1
            Index   = [int](Get-Prop $st 'index')
            Codec   = [string](Get-Prop $st 'codec_name')
            # ffmpeg can't copy a format it doesn't know (codec "unknown" or missing, such as USF or HDMV TextST)
            Readable = ([string](Get-Prop $st 'codec_name')) -notin @('', 'unknown', 'none')
            Lang    = [string](Get-Prop $tags 'language')
            Title   = [string](Get-Prop $tags 'title')
            Default = [int](Get-Prop $disp 'default')
            Forced  = [int](Get-Prop $disp 'forced')
        }
        $ord++
    }
    return $list
}

# Subtitle choice: empty/all = keep all, 'none' = keep no subtitles, otherwise track numbers and/or language codes.
function Get-SubPlan {
    param([string]$Path, [string]$Spec)
    $all = @(Get-SubStreams $Path)
    $note = ''
    $sel = $all
    if ($Spec -and $Spec.Trim() -and $all.Count -gt 0) {
        $tokens = @($Spec -split '[,;\s]+' | Where-Object { $_ })
        if ($tokens | Where-Object { $_ -ieq 'none' }) { $sel = @() }
        elseif (-not ($tokens | Where-Object { $_ -ieq 'all' })) {
            $picked = @()
            foreach ($st in $all) {
                $hit = $false
                foreach ($t in $tokens) {
                    if ($t -match '^\d+$') { if ([int]$t -eq $st.Track) { $hit = $true } }
                    elseif ($st.Lang -and ($st.Lang -ieq $t)) { $hit = $true }
                }
                if ($hit) { $picked += $st }
            }
            if ($picked.Count -eq 0) { $note = "Subtitle selection '$Spec' matched no track, so all subtitle tracks were kept; " }
            else { $sel = $picked }
        }
    }
    $sel = @($sel)
    return [pscustomobject]@{
        All     = $all
        Items   = $sel
        Subset  = ($all.Count -gt 0 -and $sel.Count -lt $all.Count)
        Note    = $note
        Summary = ('{0} of {1} subtitle track(s) kept' -f $sel.Count, $all.Count)
    }
}

function Get-AudioPlan {
    param([string]$Path, [string]$Spec, [string]$ConvSpec = '')
    $all = @(Get-AudioStreams $Path)
    # "2,3:aac" -> track 2 to E-AC-3 (a bare number means E-AC-3), track 3 to AAC
    $conv = @{}
    foreach ($tok in @($ConvSpec -split '[,;\s]+' | Where-Object { $_ })) {
        if ($tok -match '^(\d+)(?::(eac3|aac))?$') { $conv[$Matches[1]] = $(if ($Matches[2]) { $Matches[2].ToLowerInvariant() } else { 'eac3' }) }
    }
    $sel = @(Select-AudioStreams $all $Spec)
    $items = @()
    foreach ($st in $sel) {
        $target = ''
        if ($conv.ContainsKey([string]$st.Track)) { $target = $conv[[string]$st.Track] }
        elseif ($AudioMode -eq 'Eac3') { $target = 'eac3' }
        elseif ($AudioMode -eq 'Aac') { $target = 'aac' }
        # already in the target format with 5.1 or fewer channels: copied, not re-encoded
        $transcode = $target -and -not ($st.Codec -eq $target -and $st.Channels -le 6)
        if (-not $transcode) { $target = '' }
        $kbps = 0
        if ($target -eq 'eac3') {
            if ($st.Channels -ge 6) { $kbps = 640 } elseif ($st.Channels -ge 3) { $kbps = 448 } elseif ($st.Channels -eq 2) { $kbps = 224 } else { $kbps = 128 }
        }
        elseif ($target -eq 'aac') {
            if ($st.Channels -ge 6) { $kbps = 384 } elseif ($st.Channels -ge 3) { $kbps = 320 } elseif ($st.Channels -eq 2) { $kbps = 192 } else { $kbps = 96 }
        }
        $items += [pscustomobject]@{ Stream = $st; Transcode = [bool]$transcode; Target = $target; Kbps = $kbps }
    }
    $nTrans = @($items | Where-Object { $_.Transcode }).Count
    $nE = @($items | Where-Object { $_.Target -eq 'eac3' }).Count; $nA = @($items | Where-Object { $_.Target -eq 'aac' }).Count
    $convText = @(); if ($nE) { $convText += "$nE to E-AC-3" }; if ($nA) { $convText += "$nA to AAC" }
    if (-not $convText) { $convText = @('0 converted') }
    return [pscustomobject]@{
        All          = $all
        Items        = $items
        Subset       = ($all.Count -gt 0 -and $items.Count -lt $all.Count)
        AnyTranscode = ($nTrans -gt 0)
        Summary      = ('{0} of {1} audio track(s) kept, {2}, {3} copied' -f $items.Count, $all.Count, ($convText -join ', '), ($items.Count - $nTrans))
    }
}

# Subtitle files to add, from "path*lang*forced|path*lang*forced". Missing files are skipped with a note.
function Get-ExternalSubs {
    param([string]$Spec)
    $list = @()
    foreach ($e in @($Spec -split '\|' | Where-Object { $_.Trim() })) {
        $f = $e.Split('*')
        $p = $f[0].Trim().Trim('"')
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { Write-Info "Subtitle file not found, skipped: $p"; continue }
        $lang = $(if ($f.Count -gt 1 -and $f[1].Trim()) { $f[1].Trim() } else { 'und' })
        $forced = ($f.Count -gt 2 -and $f[2].Trim() -eq '1')
        $list += [pscustomobject]@{ Path = $p; Lang = $lang; Forced = $forced }
    }
    return $list
}

# True when the bytes are valid UTF-8 (or start with a UTF-8 / UTF-16 byte-order mark).
function Test-Utf8File {
    param([string]$Path)
    $b = [System.IO.File]::ReadAllBytes($Path)
    if ($b.Length -ge 2 -and (($b[0] -eq 0xFF -and $b[1] -eq 0xFE) -or ($b[0] -eq 0xFE -and $b[1] -eq 0xFF))) { return $true }
    try { [void](New-Object System.Text.UTF8Encoding($false, $true)).GetString($b); return $true } catch { return $false }
}

# Muxes the subtitle files into the finished file (mkvmerge), after the subtitle tracks it already has.
function Add-ExternalSubs {
    param([string]$PartFile, $Subs)
    $tmp = "$PartFile.subs"
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    $mk = @('-q', '-o', $tmp)   # quiet: only warnings and errors
    if ($script:StripTags) { $mk += '--disable-track-statistics-tags' }
    $mk += $PartFile
    foreach ($es in $Subs) {
        $mk += @('--language', "0:$($es.Lang)", '--default-track-flag', '0:no')
        if ($es.Forced) { $mk += @('--forced-display-flag', '0:yes') }
        if (-not $script:RemoveTrackNames) { $mk += @('--track-name', "0:$([System.IO.Path]::GetFileNameWithoutExtension($es.Path))") }
        $ext = [System.IO.Path]::GetExtension($es.Path).ToLowerInvariant()
        if ($ext -in @('.srt', '.ass', '.ssa') -and -not (Test-Utf8File $es.Path)) {
            # not UTF-8: read it in the PC's own code page (what Notepad and most players assume)
            $cp = [System.Text.Encoding]::Default.WebName
            Write-Info "Subtitle file is not UTF-8, reading it as $cp`: $([System.IO.Path]::GetFileName($es.Path))"
            $mk += @('--sub-charset', "0:$cp")
        }
        $mk += $es.Path
    }
    $rc = Invoke-Native $Mkvmerge $mk
    Write-Log "mkvmerge (subtitle files) exit code: $rc"
    if ($rc -ge 2 -or -not (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue; return $false }
    Move-Item -LiteralPath $tmp -Destination $PartFile -Force
    return $true
}

# Copies subtitle tracks that ffmpeg can't read from the source into the finished file (mkvmerge knows more formats).
# They are added after the other subtitle tracks, with their language, flags and names.
function Add-SourceSubs {
    param([string]$PartFile, [string]$Source, $Items)
    if (-not (Test-Path -LiteralPath $Mkvmerge)) { return $false }
    $tmp = "$PartFile.srcsubs"
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    $mk = @('-q', '-o', $tmp)
    if ($script:StripTags) { $mk += '--disable-track-statistics-tags' }
    $mk += $PartFile
    $mk += @('-D', '-A', '-B', '-M', '--no-chapters', '--no-global-tags', '--no-track-tags', '-s', ((@($Items | ForEach-Object { $_.Index })) -join ','), $Source)
    $rc = Invoke-Native $Mkvmerge $mk
    Write-Log "mkvmerge (subtitle tracks from the source) exit code: $rc"
    if ($rc -ge 2 -or -not (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue; return $false }
    Move-Item -LiteralPath $tmp -Destination $PartFile -Force
    return $true
}

# ffmpeg -map and codec arguments for the planned audio tracks. Without a usable plan: keep everything, copied.
function Get-AudioFfArgs {
    param($AudioPlan)
    if (-not $AudioPlan -or $AudioPlan.All.Count -eq 0) {
        return [pscustomobject]@{ Map = @('-map', '0:a?'); Codec = @('-c:a', 'copy') }
    }
    $map = @()
    $codec = @()
    $j = 0
    foreach ($it in $AudioPlan.Items) {
        $map += @('-map', "0:a:$($it.Stream.Ord)")
        if ($it.Transcode) {
            $codec += @("-c:a:$j", $it.Target, "-b:a:$j", "$($it.Kbps)k")
            if ($it.Stream.Channels -gt 6) { $codec += @("-ac:a:$j", '6') }
        }
        else { $codec += @("-c:a:$j", 'copy') }
        $j++
    }
    return [pscustomobject]@{ Map = $map; Codec = $codec }
}

# Prints the audio tracks of the given files as TRACK|number|codec|channels|language|title|default lines (for EncodeMedia.exe).
# For a Blu-ray / DVD also TITLE|number|label|seconds|bytes|main lines (the titles to choose from; -DiscTitle picks one).
# DUR|seconds gives the length (used by the app to estimate the encoded size).
function Invoke-ListAudio {
    try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
    if (-not (Test-Path -LiteralPath $FFprobe)) { [Console]::Out.WriteLine("ERROR|ffprobe was not found: $FFprobe"); exit 1 }
    foreach ($f in @($InputFile)) {
        $probe = $f
        $disc = $null
        if (Test-DiscSource $f) {
            # a Blu-ray / DVD: the tracks of the chosen title, in the order the disc copy will have them
            try { $disc = Open-DiscSource $f $DiscTitle } catch { [Console]::Out.WriteLine("ERROR|$($_.Exception.Message)"); exit 1 }
            foreach ($tt in $disc.Titles) {
                [Console]::Out.WriteLine(('TITLE|{0}|{1}|{2}|{3}|{4}' -f $tt.Number, ($tt.Label -replace '[\|\r\n\t]', ' '), [math]::Round($tt.Seconds), $tt.Bytes, [int]($tt.Number -eq $disc.MainNumber)))
            }
            $probe = $disc.Input
            $script:ProbeExtra = $DiscProbe
        }
        elseif (-not (Test-Path -LiteralPath $f -PathType Leaf)) { [Console]::Out.WriteLine("ERROR|File not found: $f"); exit 1 }
        try {
            if ($disc -and $disc.Mode -eq 'mkvmerge') {
                try { $mt = Get-MkvmergeTracks $disc.Input } catch { [Console]::Out.WriteLine("ERROR|$($_.Exception.Message)"); exit 1 }
                $audio = $mt.Audio; $subs = $mt.Subs
            }
            else {
                $audio = @(Get-AudioStreams $probe); $subs = @(Get-SubStreams $probe)
            }
            # the length in seconds (for the app's size estimate): the disc title's, or the file's
            $secs = 0
            if ($disc) { $secs = [double]$disc.Seconds }
            else {
                $d = & $FFprobe -v error -show_entries format=duration -of csv=p=0 -- $probe 2>$null
                $null = [double]::TryParse(("$d").Trim(), [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$secs)
            }
            [Console]::Out.WriteLine(('DUR|{0}' -f [math]::Round($secs)))
            foreach ($a in @($audio)) {
                $title = ($a.Title -replace '[\|\r\n\t]', ' ')
                [Console]::Out.WriteLine(('TRACK|{0}|{1}|{2}|{3}|{4}|{5}' -f $a.Track, $a.Codec, $a.Channels, $a.Lang, $title, $a.Default))
            }
            foreach ($sb in @($subs)) {
                $stitle = ($sb.Title -replace '[\|\r\n\t]', ' ')
                [Console]::Out.WriteLine(('SUB|{0}|{1}|{2}|{3}|{4}|{5}' -f $sb.Track, $sb.Codec, $sb.Lang, $stitle, $sb.Default, $sb.Forced))
            }
        }
        finally { Close-DiscSource $disc; $script:ProbeExtra = @() }
    }
    exit 0
}

# ---------------------------------------------------------------------
#  Blu-ray and DVD. A disc folder (one that holds BDMV or VIDEO_TS) or an .iso image counts as one movie: one of its
#  titles (the main one unless another is chosen) is first copied losslessly into an MKV in the job folder, and that
#  MKV is then encoded like any other file.
#  Blu-ray titles are the playlists (BDMV\PLAYLIST\*.mpls), copied with mkvmerge, which joins films that are split over
#  several clips. Main title = the longest playlist that doesn't repeat a clip. Without playlists: the .m2ts files.
#  DVD titles are the title sets (VTS_xx_1.VOB, _2, ...); main title = the one with the most data.
#  Copy-protected (encrypted) discs can't be read: use a decrypted backup.
# ---------------------------------------------------------------------
$DiscProbe = @('-analyzeduration', '300M', '-probesize', '300M')   # subtitles on discs can start late
$MinTitleSeconds = 120   # shorter Blu-ray playlists (menus, trailers) are not listed

# The folder that holds BDMV or VIDEO_TS (the BDMV / VIDEO_TS folder itself may be given), or $null.
function Get-DiscRoot {
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path -PathType Container)) { return $null }
    $p = $Path
    $leaf = Split-Path -Leaf $p.TrimEnd('\')
    if ($leaf -ieq 'BDMV' -or $leaf -ieq 'VIDEO_TS') { $p = Split-Path -Parent $p.TrimEnd('\'); if (-not $p) { return $null } }
    if (Test-Path -LiteralPath (Join-Path $p 'BDMV\STREAM') -PathType Container) { return $p }
    if (Test-Path -LiteralPath (Join-Path $p 'VIDEO_TS') -PathType Container) { return $p }
    return $null
}

function Test-DiscSource {
    param([string]$Path)
    if ((Test-Path -LiteralPath $Path -PathType Leaf) -and ([System.IO.Path]::GetExtension($Path) -ieq '.iso')) { return $true }
    return [bool](Get-DiscRoot $Path)
}

# Name for the output file: the disc folder's name (a drive's volume label for a disc in a drive), or the .iso's name.
function Get-DiscName {
    param([string]$Path)
    if (Test-Path -LiteralPath $Path -PathType Leaf) { return [System.IO.Path]::GetFileNameWithoutExtension($Path) }
    $root = Get-DiscRoot $Path
    $name = Split-Path -Leaf $root.TrimEnd('\')
    if (-not $name -or $name -match ':') {
        $name = ''
        try { $name = ([System.IO.DriveInfo]::new($root.Substring(0, 1))).VolumeLabel } catch { }
        if (-not $name) { $name = 'Disc' }
    }
    return ($name -replace '[\\/:*?"<>|]', '_')
}

function Format-Hms {
    param([double]$Seconds)
    $t = [TimeSpan]::FromSeconds([math]::Round($Seconds))
    return '{0}:{1:00}:{2:00}' -f [int][math]::Floor($t.TotalHours), $t.Minutes, $t.Seconds
}

# Reads a Blu-ray playlist (.mpls): its clips (in play order) and length. $null if it can't be read.
function Read-Mpls {
    param([string]$Path)
    try {
        $b = [System.IO.File]::ReadAllBytes($Path)
        if ($b.Length -lt 20 -or [System.Text.Encoding]::ASCII.GetString($b, 0, 4) -ne 'MPLS') { return $null }
        $u32 = { param($o) ([uint32]$b[$o] -shl 24) -bor ([uint32]$b[$o + 1] -shl 16) -bor ([uint32]$b[$o + 2] -shl 8) -bor [uint32]$b[$o + 3] }
        $u16 = { param($o) ([int]$b[$o] -shl 8) -bor [int]$b[$o + 1] }
        $pl = [int](& $u32 8)
        $items = & $u16 ($pl + 6)
        $pos = $pl + 10
        $clips = @()
        $ticks = 0.0
        for ($i = 0; $i -lt $items; $i++) {
            $len = & $u16 $pos
            $clips += [System.Text.Encoding]::ASCII.GetString($b, $pos + 2, 5)
            $in = [double](& $u32 ($pos + 14)); $out = [double](& $u32 ($pos + 18))
            if ($out -gt $in) { $ticks += ($out - $in) }
            $pos += $len + 2
        }
        return [pscustomobject]@{ Clips = $clips; Seconds = $ticks / 45000.0 }
    }
    catch { return $null }
}

# The titles of a disc, longest / biggest first: Number (1 = first), Label, Seconds, Bytes, Mode, Input, Main.
function Get-DiscTitles {
    param([string]$Root)
    $list = @()
    $bd = Join-Path $Root 'BDMV\STREAM'
    if (Test-Path -LiteralPath $bd -PathType Container) {
        $sizes = @{}
        foreach ($m in @(Get-ChildItem -LiteralPath $bd -File | Where-Object { $_.Extension -ieq '.m2ts' })) { $sizes[$m.BaseName] = [long]$m.Length }
        $plDir = Join-Path $Root 'BDMV\PLAYLIST'
        $seen = @{}
        if (Test-Path -LiteralPath $plDir -PathType Container) {
            foreach ($p in @(Get-ChildItem -LiteralPath $plDir -File | Where-Object { $_.Extension -ieq '.mpls' })) {
                $m = Read-Mpls $p.FullName
                if (-not $m -or $m.Seconds -lt $MinTitleSeconds) { continue }
                $sig = ($m.Clips -join ',') + '|' + [math]::Round($m.Seconds)
                if ($seen.ContainsKey($sig)) { continue }   # the same film under another playlist number
                $seen[$sig] = $true
                $bytes = [long]0
                foreach ($c in ($m.Clips | Select-Object -Unique)) { if ($sizes.ContainsKey($c)) { $bytes += $sizes[$c] } }
                $repeats = (@($m.Clips | Select-Object -Unique).Count -lt $m.Clips.Count)
                $clipPaths = @($m.Clips | ForEach-Object { Join-Path $bd "$_.m2ts" } | Where-Object { Test-Path -LiteralPath $_ })
                $list += [pscustomobject]@{ Label = "$($p.Name), $(Format-Hms $m.Seconds), $($m.Clips.Count) clip(s)"; Seconds = $m.Seconds; Bytes = $bytes
                                            Mode = 'mkvmerge'; Input = $p.FullName; Repeats = $repeats; Number = 0; ClipPaths = $clipPaths }
            }
        }
        if ($list.Count -gt 0) {
            $list = @($list | Sort-Object @{ Expression = 'Seconds'; Descending = $true }, @{ Expression = 'Bytes'; Descending = $true })
            $main = @($list | Where-Object { -not $_.Repeats }) | Select-Object -First 1   # playlists that repeat clips are often decoys
            if (-not $main) { $main = $list[0] }
        }
        else {
            # no usable playlists: each .m2ts file is a title
            foreach ($m in @(Get-ChildItem -LiteralPath $bd -File | Where-Object { $_.Extension -ieq '.m2ts' } | Sort-Object Length -Descending)) {
                $list += [pscustomobject]@{ Label = "$($m.Name), $([math]::Round($m.Length / 1GB, 2)) GB"; Seconds = 0; Bytes = [long]$m.Length
                                            Mode = 'ffmpeg'; Input = $m.FullName; Repeats = $false; Number = 0 }
            }
            if ($list.Count -eq 0) { throw "No .m2ts files in $bd" }
            $main = $list[0]
        }
        $kind = 'Blu-ray'
    }
    else {
        $vobs = @(Get-ChildItem -LiteralPath (Join-Path $Root 'VIDEO_TS') -File | Where-Object { $_.Name -match '^VTS_\d\d_[1-9]\.VOB$' })
        foreach ($set in @($vobs | Group-Object { $_.Name.Substring(4, 2) })) {
            $parts = @($set.Group | Sort-Object Name)
            $bytes = [long](($parts | Measure-Object Length -Sum).Sum)
            $inp = $parts[0].FullName
            if ($parts.Count -gt 1) { $inp = 'concat:' + (($parts | ForEach-Object { $_.FullName }) -join '|') }
            $list += [pscustomobject]@{ Label = "Title set $($set.Name), $([math]::Round($bytes / 1GB, 2)) GB, $($parts.Count) VOB"; Seconds = 0; Bytes = $bytes
                                        Mode = 'ffmpeg'; Input = $inp; Repeats = $false; Number = 0 }
        }
        if ($list.Count -eq 0) { throw "No title VOB files in $(Join-Path $Root 'VIDEO_TS')" }
        $list = @($list | Sort-Object Bytes -Descending)
        $main = $list[0]
        $kind = 'DVD'
    }
    $list = @($list | Select-Object -First 20)
    for ($i = 0; $i -lt $list.Count; $i++) { $list[$i].Number = $i + 1 }
    return [pscustomobject]@{ Kind = $kind; Titles = $list; Main = $main }
}

# Mounts an .iso if needed and picks a title ($Title = its number in the list; 0 = the main title).
# Returns Kind, Mode (mkvmerge = a Blu-ray playlist, else ffmpeg), Input, Bytes, Seconds, Title (label), Number,
# MainNumber, Titles, Mounted.
function Open-DiscSource {
    param([string]$Path, [int]$Title = 0)
    $mounted = $null
    $root = $null
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $img = Get-DiskImage -ImagePath $Path -ErrorAction Stop
        if (-not $img.Attached) {
            $img = Mount-DiskImage -ImagePath $Path -Access ReadOnly -StorageType ISO -PassThru -ErrorAction Stop
            $mounted = $Path
        }
        $letter = $null
        for ($i = 0; $i -lt 20 -and -not $letter; $i++) {
            $letter = (Get-DiskImage -ImagePath $Path | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1).DriveLetter
            if (-not $letter) { Start-Sleep -Milliseconds 500 }
        }
        if ($letter) { $root = Get-DiscRoot "$($letter):\" }
        if (-not $root) {
            if ($mounted) { Dismount-DiskImage -ImagePath $Path -ErrorAction SilentlyContinue | Out-Null }
            throw "No BDMV or VIDEO_TS folder was found in the disc image: $Path"
        }
    }
    else {
        $root = Get-DiscRoot $Path
        if (-not $root) { throw "Not a Blu-ray or DVD folder: $Path" }
    }
    try { $dt = Get-DiscTitles $root }
    catch { Close-DiscSource ([pscustomobject]@{ Mounted = $mounted }); throw }
    $pick = $dt.Main
    if ($Title -gt 0 -and $Title -le $dt.Titles.Count) { $pick = $dt.Titles[$Title - 1] }
    $mode = $pick.Mode; $inp = $pick.Input
    if ($mode -eq 'mkvmerge') {
        # mkvmerge joins the clips of a playlist; if it is missing or can't read this playlist, ffmpeg joins the clips instead
        $ok = $false
        if (Test-Path -LiteralPath $Mkvmerge) {
            $ErrorActionPreference = 'Continue'
            $raw = & $Mkvmerge -J $inp
            try { $ok = [bool](Get-Prop (Get-Prop ((@($raw) -join "`n") | ConvertFrom-Json) 'container') 'recognized') } catch { }
        }
        if (-not $ok) {
            $clips = @($pick.ClipPaths)
            if ($clips.Count -eq 0) { Close-DiscSource ([pscustomobject]@{ Mounted = $mounted }); throw "The clips of playlist $(Split-Path -Leaf $inp) were not found." }
            $mode = 'ffmpeg'
            $inp = $(if ($clips.Count -gt 1) { 'concat:' + ($clips -join '|') } else { $clips[0] })
        }
    }
    return [pscustomobject]@{ Kind = $dt.Kind; Mode = $mode; Input = $inp; Bytes = $pick.Bytes; Seconds = $pick.Seconds
                              Title = $pick.Label; Number = $pick.Number; MainNumber = $dt.Main.Number; Titles = $dt.Titles; Mounted = $mounted }
}

function Close-DiscSource {
    param($Disc)
    if ($Disc -and $Disc.Mounted) { try { Dismount-DiskImage -ImagePath $Disc.Mounted -ErrorAction Stop | Out-Null } catch { } }
}

# Audio and subtitle tracks of a Blu-ray playlist as mkvmerge will copy them (same fields as Get-AudioStreams / Get-SubStreams).
function Get-MkvmergeTracks {
    param([string]$Source)
    $ErrorActionPreference = 'Continue'
    $raw = & $Mkvmerge -J $Source
    $j = $null
    try { $j = (@($raw) -join "`n") | ConvertFrom-Json } catch { }
    if (-not $j -or -not (Get-Prop (Get-Prop $j 'container') 'recognized')) { throw "MKVToolNix could not read the Blu-ray playlist: $Source" }
    $codecs = @{ 'A_TRUEHD' = 'truehd'; 'A_MLP' = 'truehd'; 'A_DTS' = 'dts'; 'A_AC3' = 'ac3'; 'A_EAC3' = 'eac3'; 'A_FLAC' = 'flac'; 'A_AAC' = 'aac'
                 'A_MPEG/L2' = 'mp2'; 'A_MPEG/L3' = 'mp3'; 'A_PCM/INT/LIT' = 'pcm_bluray'; 'A_PCM/INT/BIG' = 'pcm_bluray'; 'A_OPUS' = 'opus'
                 'S_HDMV/PGS' = 'hdmv_pgs_subtitle'; 'S_HDMV/TEXTST' = 'hdmv_text_subtitle'; 'S_TEXT/UTF8' = 'subrip'; 'S_VOBSUB' = 'dvd_subtitle' }
    $audio = @(); $subs = @()
    foreach ($t in @(Get-Prop $j 'tracks')) {
        if (-not $t) { continue }
        $p = Get-Prop $t 'properties'
        $cid = [string](Get-Prop $p 'codec_id')
        $codec = $(if ($codecs.ContainsKey($cid)) { $codecs[$cid] } else { ([string](Get-Prop $t 'codec')).ToLowerInvariant() })
        $lang = [string](Get-Prop $p 'language')
        if ($lang -eq 'und') { $lang = '' }
        $type = [string](Get-Prop $t 'type')
        if ($type -eq 'audio') {
            $audio += [pscustomobject]@{ Track = $audio.Count + 1; Codec = $codec; Channels = [int](Get-Prop $p 'audio_channels'); Lang = $lang
                                         Title = [string](Get-Prop $p 'track_name'); Default = [int][bool](Get-Prop $p 'default_track') }
        }
        elseif ($type -eq 'subtitles') {
            $subs += [pscustomobject]@{ Track = $subs.Count + 1; Codec = $codec; Lang = $lang; Title = [string](Get-Prop $p 'track_name')
                                        Default = [int][bool](Get-Prop $p 'default_track'); Forced = [int][bool](Get-Prop $p 'forced_track') }
        }
    }
    return [pscustomobject]@{ Audio = $audio; Subs = $subs }
}

# The job (temp) folder name for a source: the disc name for a Blu-ray / DVD, else the file name.
function Get-JobBase {
    param($Item)
    if (Test-DiscSource $Item.FullName) { return (Get-DiscName $Item.FullName) }
    return $Item.BaseName
}

# Copies the chosen title into an MKV with every track. Blu-ray playlist: mkvmerge (joins the clips; disc PCM audio
# becomes plain PCM). Otherwise ffmpeg (disc PCM audio becomes FLAC). Both lossless.
function Copy-DiscTitle {
    param($Disc, [string]$Dest)
    if ($Disc.Mode -eq 'mkvmerge') {
        $rc = Invoke-Native $Mkvmerge @('--gui-mode', '-o', "$Dest.part", $Disc.Input)
        Write-Log "mkvmerge (disc copy) exit code: $rc"
        # 1 = finished with warnings (common for discs)
        if ($rc -gt 1 -or -not (Test-Path -LiteralPath "$Dest.part")) { return $false }
        Move-Item -LiteralPath "$Dest.part" -Destination $Dest -Force
        return $true
    }
    $script:ProbeExtra = $DiscProbe
    try { $audio = @(Get-AudioStreams $Disc.Input) } finally { $script:ProbeExtra = @() }
    $dur = 0.0
    $d = & $FFprobe -v error @DiscProbe -show_entries format=duration -of 'default=noprint_wrappers=1:nokey=1' -i $Disc.Input
    if ($d) { $x = ConvertTo-Seconds ((@($d) | Select-Object -First 1).ToString().Trim()); if ($x) { $dur = $x } }
    $a = @('-y') + $FfQuiet + @('-fflags', '+genpts') + $DiscProbe + @('-i', $Disc.Input, '-map', '0:v:0', '-map', '0:a?', '-map', '0:s?', '-c', 'copy')
    foreach ($s in $audio) { if ($s.Codec -like 'pcm_*') { $a += @("-c:a:$($s.Ord)", 'flac') } }
    $a += @('-max_interleave_delta', '0', '-f', 'matroska', "$Dest.part")
    Start-FfReport
    $rc = Invoke-Native $FFmpeg $a -Duration $dur
    Stop-FfReport 'disc copy'
    Write-Log "ffmpeg (disc copy) exit code: $rc"
    if ($rc -ne 0 -or -not (Test-Path -LiteralPath "$Dest.part")) { return $false }
    Move-Item -LiteralPath "$Dest.part" -Destination $Dest -Force
    return $true
}

# ---------------------------------------------------------------------
#  Free space and the Recycle Bin
# ---------------------------------------------------------------------
# Free bytes on the drive of a path, or $null when it can't be told (network paths).
function Get-FreeBytes {
    param([string]$Path)
    try {
        $root = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($Path))
        if (-not $root -or $root.StartsWith('\\')) { return $null }
        if ($env:ENCODEMEDIA_TEST_FREE) { return [long]$env:ENCODEMEDIA_TEST_FREE }   # testing only
        return [long]([System.IO.DriveInfo]::new($root)).AvailableFreeSpace
    }
    catch { return $null }
}

# Fails with a clear message when the drive of $Path has less than $Need bytes free. Unknown (network) drives pass.
function Test-FreeSpace {
    param([string]$Path, [long]$Need, [string]$What)
    $free = Get-FreeBytes $Path
    if ($null -eq $free -or $Need -le 0) { return $true }
    $root = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($Path))
    Write-Log ("Free space on {0}: {1:0.0} GB, needed for {2}: about {3:0.0} GB" -f $root, ($free / 1GB), $What, ($Need / 1GB))
    if ($free -ge $Need) { return $true }
    Set-Step 'Checking free space'
    Write-Info ("Not enough free space on {0} for {1}: about {2:0.0} GB is needed, {3:0.0} GB is free. Free up space or choose another output folder." -f $root, $What, ($Need / 1GB), ($free / 1GB))
    return $false
}

function Get-FolderBytes {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return [long]0 }
    return [long]((Get-ChildItem -LiteralPath $Path -File -Recurse -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum)
}

# $true when a file of this size can go to the Recycle Bin on its drive: a local fixed drive whose Recycle Bin isn't
# switched off and is big enough (otherwise Windows would delete it permanently without asking).
function Test-CanRecycle {
    param([string]$Path, [long]$Bytes)
    try {
        $root = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($Path))
        if (-not $root -or $root.StartsWith('\\')) { return $false }
        $di = [System.IO.DriveInfo]::new($root)
        if ($di.DriveType -ne [System.IO.DriveType]::Fixed) { return $false }
        $maxMB = [long]($di.TotalSize / 1MB * 0.05)        # the Windows default when nothing is set
        $vol = Get-CimInstance Win32_Volume -Filter ("DriveLetter='{0}'" -f $root.Substring(0, 2)) -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($vol -and $vol.DeviceID -match '(\{[0-9A-Fa-f\-]+\})') {
            $key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\$($Matches[1])"
            $k = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
            if ($k) {
                if ((Get-Prop $k 'NukeOnDelete') -eq 1) { return $false }
                $mc = Get-Prop $k 'MaxCapacity'
                if ($mc) { $maxMB = [long]$mc }
            }
        }
        return ($Bytes -le $maxMB * 1MB)
    }
    catch { return $false }
}

$script:RecycleReady = $false
function Initialize-Recycle {
    if ($script:RecycleReady) { return }
    Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class EmRecycle {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
                            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    public static int Recycle(string path) {
        SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
        op.wFunc = 3;                                  // FO_DELETE
        op.pFrom = path + "\0\0";
        op.fFlags = 0x40 | 0x10 | 0x04 | 0x400;        // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        return SHFileOperation(ref op);
    }
}
"@
    $script:RecycleReady = $true
}

# Removes the source: to the Recycle Bin with -RecycleSource (checked beforehand with Test-CanRecycle), else permanently.
function Remove-Source {
    param([string]$Path)
    if ($RecycleSource) {
        Initialize-Recycle
        $rc = [EmRecycle]::Recycle($Path)
        if ($rc -ne 0 -or (Test-Path -LiteralPath $Path)) { throw "Could not move the source to the Recycle Bin (error $rc): $Path" }
        return 'moved to the Recycle Bin'
    }
    Remove-Item -LiteralPath $Path -Force
    return 'deleted'
}

# ---------------------------------------------------------------------
#  The list of encode attempts for the active encoder. Each attempt is tried in order until one succeeds.
#  Mode is 'plain' or 'dv'; Tags are the colour tags to write.
# ---------------------------------------------------------------------
function Get-EncodeAttempts {
    param([string]$Mode, $Info, $Plan, [string[]]$Tags)
    $q = [string]$script:EncodeQuality
    $list = @()
    # average bitrate: VBR around the target, peaks allowed up to 2x (as HandBrake's "Avg Bitrate")
    $kb = [int]$script:TargetKbps
    $abr = @('-b:v', "${kb}k", '-maxrate', "$($kb * 2)k", '-bufsize', "$($kb * 4)k")

    if ($script:ActiveEncoder -eq 'qsv') {
        $dec = 'hevc_qsv'
        if ($Mode -eq 'plain') { $dec = $DecoderMap[$Info.Codec] }
        $pre   = @('-hwaccel', 'qsv', '-hwaccel_output_format', 'qsv', '-c:v', $dec)
        $rate  = @('-global_quality', $q)     # constant quality (ICQ), no bitrate limit
        if ($kb -gt 0) { $rate = $abr }
        $enc10 = @('-c:v', 'hevc_qsv', '-profile:v', 'main10', '-preset', $QsvPreset) + $rate
        $pfx = ''
        if ($Mode -eq 'dv') { $pfx = '4/7 ' }
        $list += @{ Label = "${pfx}Encoding video (Intel QSV, 10-bit)"; Pre = $pre; Vf = $Plan.QsvVf10; Enc = $enc10; Tags = $Tags }
        if ($Mode -eq 'dv') {
            $list += @{ Label = '4/7 Encoding video (Intel QSV, retry without colour tags)'; Pre = $pre; Vf = $Plan.QsvVf10; Enc = $enc10; Tags = @() }
        }
        elseif (-not $Info.IsHdr) {
            # an 8-bit fallback would break HDR, so only SDR sources get one
            $enc8 = @('-c:v', 'hevc_qsv', '-profile:v', 'main', '-preset', $QsvPreset) + $rate
            $list += @{ Label = 'Encoding video (Intel QSV, 8-bit fallback)'; Pre = $pre; Vf = $Plan.QsvVf8; Enc = $enc8; Tags = @() }
        }
    }
    elseif ($script:ActiveEncoder -eq 'cpu') {
        # x265 on the CPU: constant quality (CRF), or the average bitrate; software decoding and filters
        $x265 = @('-c:v', 'libx265', '-preset', $X265Preset, '-profile:v', 'main10', '-pix_fmt', 'yuv420p10le')
        $xp = 'log-level=error'
        if ($Info.IsHdr) { $xp += ':hdr10-opt=1:repeat-headers=1' }
        $rate = @('-crf', $q)
        if ($kb -gt 0) { $rate = $abr }
        $pfx = ''
        if ($Mode -eq 'dv') { $pfx = '4/7 ' }
        $list += @{ Label = "${pfx}Encoding video (CPU x265, 10-bit)"; Pre = @(); Vf = $Plan.NvVfSw; Enc = $x265 + $rate + @('-x265-params', $xp); Tags = $Tags }
        if ($Mode -eq 'dv') {
            $list += @{ Label = '4/7 Encoding video (CPU x265, retry without colour tags)'; Pre = @(); Vf = $Plan.NvVfSw; Enc = $x265 + $rate + @('-x265-params', $xp); Tags = @() }
        }
    }
    else {
        # constant quality (VBR with -cq and no bitrate target), no bitrate limit
        $full = @('-c:v', 'hevc_nvenc', '-profile:v', 'main10', '-preset', $NvencPreset, '-tune', 'hq', '-rc', 'vbr', '-cq', $q, '-b:v', '0',
                  '-spatial-aq', '1', '-temporal-aq', '1', '-rc-lookahead', '32', '-multipass', 'fullres')
        $safe = @('-c:v', 'hevc_nvenc', '-profile:v', 'main10', '-preset', $NvencPreset, '-rc', 'vbr', '-cq', $q, '-b:v', '0')
        if ($kb -gt 0) {
            # average bitrate: VBR with a target, two-pass inside one run (multipass fullres)
            $full = @('-c:v', 'hevc_nvenc', '-profile:v', 'main10', '-preset', $NvencPreset, '-tune', 'hq', '-rc', 'vbr') + $abr +
                    @('-spatial-aq', '1', '-temporal-aq', '1', '-rc-lookahead', '32', '-multipass', 'fullres')
            $safe = @('-c:v', 'hevc_nvenc', '-profile:v', 'main10', '-preset', $NvencPreset, '-rc', 'vbr') + $abr
        }
        $pfx = ''
        if ($Mode -eq 'dv') { $pfx = '4/7 ' }
        if ($Plan.Crop) {
            # cropping: decoded on the GPU, cropped and scaled on the CPU (scale_cuda can't crop), encoded on the GPU
            $list += @{ Label = "${pfx}Encoding video (NVIDIA NVENC, 10-bit)"; Pre = @('-hwaccel', 'cuda'); Vf = $Plan.NvVfSw; Enc = $full; Tags = $Tags }
        }
        else {
            $list += @{ Label = "${pfx}Encoding video (NVIDIA NVENC, 10-bit)"; Pre = @('-hwaccel', 'cuda', '-hwaccel_output_format', 'cuda'); Vf = $Plan.NvVfCuda; Enc = $full; Tags = $Tags }
        }
        $list += @{ Label = "${pfx}Encoding video (NVENC, retry with software decoding)"; Pre = @(); Vf = $Plan.NvVfSw; Enc = $full; Tags = $Tags }
        $list += @{ Label = "${pfx}Encoding video (NVENC, retry with basic settings)"; Pre = @(); Vf = $Plan.NvVfSw; Enc = $safe; Tags = $Tags }
    }
    if ($Plan.Sdr) {
        # HDR to SDR: decoded and tone mapped on the CPU (the GPU filters can't), then encoded on the chosen encoder
        $sdr = @()
        foreach ($a in $list) {
            if (@($a.Enc) -contains 'main') { continue }   # the 8-bit fallback
            $vf = $(if ($script:ActiveEncoder -eq 'qsv') { $Plan.SdrVfQsv } else { $Plan.SdrVf })
            $pre = @()
            if (@($a.Pre) -contains 'cuda') { $pre = @('-hwaccel', 'cuda') }   # NVIDIA still decodes; the frames come back to the CPU
            $sdr += @{ Label = ($a.Label -replace ', 10-bit\)', ', 10-bit, HDR to SDR)'); Pre = $pre; Vf = $vf; Enc = $a.Enc; Tags = $a.Tags }
        }
        $list = $sdr
    }
    return $list
}

# Runs the attempts in order. Returns $true on the first success, $false if all fail.
function Invoke-EncodeAttempts {
    param([string]$InFile, [string[]]$Mapping, [string[]]$Tail, [string]$Target, [object[]]$Attempts, [double]$Duration = 0)
    $i = 0
    foreach ($a in $Attempts) {
        $i++
        if ($i -gt 1) { Write-Host "Previous attempt failed, retrying: $($a.Label)" }
        Set-Step $a.Label
        $ffArgs = @('-y') + $FfQuiet + @($a.Pre) + @('-i', $InFile) + @($Mapping)
        if ($a.Vf)   { $ffArgs += @('-vf', $a.Vf) }
        $ffArgs += @($a.Enc)
        if ($a.Tags) { $ffArgs += @($a.Tags) }
        if ($Tail)   { $ffArgs += @($Tail) }
        $ffArgs += $Target

        Start-FfReport
        $rc = Invoke-Native $FFmpeg $ffArgs -Duration $Duration
        Stop-FfReport $a.Label
        Write-Log "ffmpeg exit code: $rc"
        if ($rc -eq 0) { return $true }
    }
    return $false
}

# ---------------------------------------------------------------------
#  Bitrate range: encode short samples and pick the quality number whose predicted video bitrate is inside the
#  preset's range. Returns the number to use (the starting number when the film is too short or sampling fails).
# ---------------------------------------------------------------------
function Measure-SampleMbps {
    param([string]$InFile, [string]$Mode, $Info, $Plan, [int]$Q, [string]$SampleFile, [int]$Try)
    $script:EncodeQuality = $Q
    $attempts = @(Get-EncodeAttempts -Mode $Mode -Info $Info -Plan $Plan -Tags @())
    if ($script:SampleAttempt -ge 0 -and $script:SampleAttempt -lt $attempts.Count) { $attempts = @($attempts[$script:SampleAttempt]) + $attempts }
    $span = [math]::Max(0.0, $Info.Duration - $SampleSeconds - 10)
    $bytes = 0.0
    for ($i = 0; $i -lt $SampleCount; $i++) {
        Set-Step ("Finding the quality for {0}-{1} Mbps (try {2}, sample {3}/{4})" -f $script:RateRange[0], $script:RateRange[1], $Try, ($i + 1), $SampleCount)
        Send-Progress (100.0 * $i / $SampleCount) ''
        $at = $span * (0.08 + 0.84 * $i / [math]::Max(1, $SampleCount - 1))
        $ss = $at.ToString('0.000', [System.Globalization.CultureInfo]::InvariantCulture)
        $done = $false
        $n = 0
        foreach ($a in $attempts) {
            $ffArgs = @('-y', '-hide_banner', '-nostats', '-loglevel', 'error', '-ss', $ss, '-t', [string]$SampleSeconds) + @($a.Pre) +
                      @('-i', $InFile, '-map', '0:v:0', '-an', '-sn', '-dn')
            if ($a.Vf) { $ffArgs += @('-vf', $a.Vf) }
            $ffArgs += @($a.Enc) + @('-f', 'hevc', $SampleFile)
            $ErrorActionPreference = 'Continue'
            & $FFmpeg @ffArgs 2>&1 | Out-Null
            if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $SampleFile)) {
                $bytes += (Get-Item -LiteralPath $SampleFile).Length
                $done = $true
                if ($script:SampleAttempt -lt 0) { $script:SampleAttempt = $n }
                break
            }
            $n++
        }
        Remove-Item -LiteralPath $SampleFile -Force -ErrorAction SilentlyContinue
        if (-not $done) { return -1.0 }
    }
    Send-Progress 100 ''
    return $bytes * 8.0 / ($SampleCount * $SampleSeconds) / 1000000.0
}

# Video bitrate of the source in Mbps: the track's BPS tag (written by mkvmerge) or bit_rate, else the whole file minus
# the audio tracks. 0 when it cannot be told.
function Get-SourceVideoMbps {
    param([string]$Path, [double]$Duration)
    $ErrorActionPreference = 'Continue'
    $j = $null
    try { $j = (& $FFprobe -v error -show_entries 'stream=codec_type,bit_rate:stream_tags:format=bit_rate,size' -of json $Path 2>$null | Out-String) | ConvertFrom-Json } catch { }
    if (-not $j) { return 0.0 }
    function Bps($s) {
        $n = 0.0
        foreach ($v in @((Get-Prop $s 'bit_rate'), (Get-Prop (Get-Prop $s 'tags') 'BPS'), (Get-Prop (Get-Prop $s 'tags') 'BPS-eng'))) {
            if ($v -and [double]::TryParse([string]$v, [ref]$n) -and $n -gt 0) { return $n }
        }
        return 0.0
    }
    $streams = @($j.streams)
    $video = @($streams | Where-Object { $_.codec_type -eq 'video' })
    if ($video.Count -gt 0) { $v = Bps $video[0]; if ($v -gt 0) { return $v / 1e6 } }
    $total = 0.0
    $fmt = Get-Prop $j 'format'
    if (-not [double]::TryParse([string](Get-Prop $fmt 'bit_rate'), [ref]$total) -or $total -le 0) {
        $size = 0.0
        if ($Duration -gt 0 -and [double]::TryParse([string](Get-Prop $fmt 'size'), [ref]$size)) { $total = $size * 8 / $Duration }
    }
    if ($total -le 0) { return 0.0 }
    foreach ($a in @($streams | Where-Object { $_.codec_type -eq 'audio' })) { $total -= (Bps $a) }
    return [math]::Max(0.0, $total / 1e6)
}

function Find-QualityForRange {
    param([string]$InFile, [string]$Mode, $Info, $Plan, [string]$JobDir, [hashtable]$Ctx)
    $start = [int]$script:EncodeQuality
    $lo = $script:RateRange[0]; $hi = $script:RateRange[1]
    if (-not $Info.Duration -or $Info.Duration -lt ($SampleCount * $SampleSeconds * 2)) {
        Write-Info "Film too short to sample; using quality $start."
        return $start
    }
    # never aim above the source: re-encoding at a higher bitrate than the source only makes the file bigger
    $srcV = Get-SourceVideoMbps $InFile $Info.Duration
    if ($srcV -gt 0) {
        Write-Info ("Source video bitrate: {0:0.0} Mbps" -f $srcV)
        $cap = $srcV * 0.9
        if ($hi -gt $cap) {
            $hi = [math]::Round($cap, 1)
            if ($lo -gt $hi * 0.75) { $lo = [math]::Round($hi * 0.75, 1) }
            Write-Info ("The source is only {0:0.0} Mbps, so the range is lowered to {1}-{2} Mbps (a higher bitrate would not add quality)." -f $srcV, $lo, $hi)
            $Ctx.Notes += ("Range lowered to {0}-{1} Mbps (source {2:0.0} Mbps); " -f $lo, $hi, $srcV)
        }
    }
    Write-Info "Finding the quality number for $lo-$hi Mbps video ($SampleCount samples of $SampleSeconds s)..."
    $script:SampleAttempt = -1
    $sample = Join-Path $JobDir 'sample.hevc'
    $tried = @{}     # quality number -> measured Mbps
    $q = $start
    $inRange = { param($r) $r -ge $lo -and $r -le $hi }
    # the samples predict the whole film to within about 5-10%, so a result must be that far inside the range to be kept
    $safe = { param($r) $r -ge ($lo * 1.07) -and $r -le ($hi * 0.93) }
    for ($try = 1; $try -le 4; $try++) {
        $r = Measure-SampleMbps -InFile $InFile -Mode $Mode -Info $Info -Plan $Plan -Q $q -SampleFile $sample -Try $try
        if ($r -le 0) { break }
        $tried[$q] = $r
        Write-Info ("  quality {0}: {1:0.0} Mbps" -f $q, $r)
        if (& $safe $r) { break }
        # aim for the middle of the range
        $tgt = [math]::Sqrt($lo * $hi)
        # slope from two measurements when there are any, else about 3.5 quality steps per halving of the bitrate
        $k = 3.5
        $others = @($tried.Keys | Where-Object { $_ -ne $q })
        if ($others.Count -gt 0) {
            $o = $others | Sort-Object { [math]::Abs($_ - $q) } | Select-Object -First 1
            $d = [math]::Log($tried[$o] / $r, 2)
            if ([math]::Abs($d) -gt 0.05) { $k = [math]::Min(8.0, [math]::Max(1.5, ($q - $o) / $d)) }
        }
        $next = [int][math]::Round($q + $k * [math]::Log($r / $tgt, 2))
        if ($next -eq $q) { $next = $q + $(if ($r -gt $hi) { 1 } else { -1 }) }
        $next = [math]::Min($QualityLimits[1], [math]::Max($QualityLimits[0], $next))
        if ($tried.ContainsKey($next)) { break }
        $q = $next
    }
    if ($tried.Count -eq 0) {
        Write-Info "Sampling failed; using quality $start."
        $Ctx.Notes += 'Bitrate sampling failed; '
        return $start
    }
    # a measured number safely inside the range, else just inside, else the closest; ties go to the better quality
    $best = $tried.Keys | Sort-Object {
        $r = $tried[$_]
        if (& $safe $r) { -1 } elseif (& $inRange $r) { 0 } elseif ($r -gt $hi) { [math]::Log($r / $hi) } else { [math]::Log($lo / $r) }
    }, { $_ } | Select-Object -First 1
    $r = $tried[$best]
    $script:PredictedMbps = $r
    if (& $inRange $r) { Write-Info ("Using quality {0} (predicted {1:0.0} Mbps)." -f $best, $r) }
    else {
        Write-Info ("No quality number inside {0}-{1} Mbps within {2}-{3}; using {4} (predicted {5:0.0} Mbps)." -f $lo, $hi, $QualityLimits[0], $QualityLimits[1], $best, $r)
        $Ctx.Notes += ("Bitrate range not reachable, predicted {0:0.0} Mbps; " -f $r)
    }
    return [int]$best
}

# ---------------------------------------------------------------------
#  Plain route: any source without Dolby Vision
# ---------------------------------------------------------------------
function Invoke-PlainEncode {
    param([string]$InFile, [string]$OutFile, $Info, $Plan, [hashtable]$Ctx)
    $Ctx.Route = 'Plain'
    Write-Info "Plain $($script:ActiveEncoder.ToUpper()) encode, no Dolby Vision. Quality $($script:QualityName) ($($script:EncodeQuality))."

    $aud     = Get-AudioFfArgs $script:AudioPlan
    $subMap  = @('-map', '0:s?')
    if ($script:SubPlan -and $script:SubPlan.All.Count -gt 0) {
        $subMap = @()
        foreach ($sb in $script:SubPlan.Items) {
            if ($sb.Readable) { $subMap += @('-map', "0:s:$($sb.Ord)") } else { $script:SubLater += $sb }
        }
    }
    $chapMap = @('-map_chapters', '-1')
    if (-not $script:RemoveChapters) { $chapMap = @('-map_chapters', '0') }
    $coverMap = @()
    if (-not $script:RemoveCover) { $coverMap = @('-map', '0:t?') }
    $mapping = @('-map', '0:v:0') + @($aud.Map) + @($subMap) + @($coverMap) + @($chapMap)
    $tail    = @($aud.Codec) + @('-c:s', 'copy')
    $tags    = @()
    if ($Info.IsHdr) { $tags = $Hdr10Tags }
    elseif ($Plan.Sdr) { $tags = $Sdr709Tags }
    if ($script:DropDv) { $tags += $StripDvArgs }

    $tail   += @('-f', 'matroska')     # the target is a .part file, so name the format
    $attempts = @(Get-EncodeAttempts -Mode 'plain' -Info $Info -Plan $Plan -Tags $tags)
    $ok = Invoke-EncodeAttempts -InFile $InFile -Mapping $mapping -Tail $tail -Target $OutFile -Attempts $attempts -Duration $Info.Duration
    if (@($ok) | Select-Object -Last 1) { return $true }

    Write-Info 'Encoding failed.'
    Remove-Item -LiteralPath $OutFile -Force -ErrorAction SilentlyContinue
    return $false
}

# HDR10 static metadata of the first video track: mastering display (colour primaries, white point, luminance) and
# content light level (MaxCLL / MaxFALL). Read from the first frame (SEI), else from the container. Missing parts are $null.
function Get-HdrMeta {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $lists = @()
    try {
        $fr = (& $FFprobe -v error -select_streams v:0 -read_intervals '%+#1' -show_frames -show_entries 'frame=side_data_list' -of json -i $Path) -join "`n" | ConvertFrom-Json
        if ($fr.frames) { $lists += ,@($fr.frames[0].side_data_list) }
    } catch { }
    try {
        $st = (& $FFprobe -v error -select_streams v:0 -show_entries 'stream=side_data_list' -of json -i $Path) -join "`n" | ConvertFrom-Json
        if ($st.streams) { $lists += ,@($st.streams[0].side_data_list) }
    } catch { }
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    function Rat($v) {
        $s = [string]$v
        if (-not $s) { return $null }
        $p = $s.Split('/')
        $a = 0.0; $b = 1.0
        if (-not [double]::TryParse($p[0], [System.Globalization.NumberStyles]::Float, $inv, [ref]$a)) { return $null }
        if ($p.Count -gt 1 -and -not [double]::TryParse($p[1], [System.Globalization.NumberStyles]::Float, $inv, [ref]$b)) { return $null }
        if ($b -eq 0) { return $null }
        return $a / $b
    }
    $m = @{ Mastering = $null; Cll = $null }
    foreach ($list in $lists) {
        foreach ($sd in @($list)) {
            if (-not $sd) { continue }
            $type = [string](Get-Prop $sd 'side_data_type')
            if (-not $m.Mastering -and $type -eq 'Mastering display metadata' -and (Get-Prop $sd 'max_luminance')) {
                $m.Mastering = @{
                    RedX = Rat (Get-Prop $sd 'red_x'); RedY = Rat (Get-Prop $sd 'red_y')
                    GreenX = Rat (Get-Prop $sd 'green_x'); GreenY = Rat (Get-Prop $sd 'green_y')
                    BlueX = Rat (Get-Prop $sd 'blue_x'); BlueY = Rat (Get-Prop $sd 'blue_y')
                    WhiteX = Rat (Get-Prop $sd 'white_point_x'); WhiteY = Rat (Get-Prop $sd 'white_point_y')
                    MaxLum = Rat (Get-Prop $sd 'max_luminance'); MinLum = Rat (Get-Prop $sd 'min_luminance')
                }
            }
            elseif (-not $m.Cll -and $type -eq 'Content light level metadata') {
                $m.Cll = @{ MaxCll = [int](Get-Prop $sd 'max_content'); MaxFall = [int](Get-Prop $sd 'max_average') }
            }
        }
    }
    return $m
}

# Makes sure an HDR10 output carries the source's mastering display and MaxCLL/MaxFALL values. Encoders that pass them
# through (QSV here) need nothing; if the output lacks them, they are written into the MKV video track with mkvpropedit.
function Repair-HdrMeta {
    param([string]$InFile, [string]$OutFile, [hashtable]$Ctx)
    $src = Get-HdrMeta $InFile
    if (-not $src.Mastering -and -not $src.Cll) { Write-Log 'Source has no HDR10 static metadata.'; return }
    $out = Get-HdrMeta $OutFile
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $set = @()
    if ($src.Mastering -and -not $out.Mastering) {
        $mm = $src.Mastering
        $pairs = [ordered]@{
            'chromaticity-coordinates-red-x' = $mm.RedX; 'chromaticity-coordinates-red-y' = $mm.RedY
            'chromaticity-coordinates-green-x' = $mm.GreenX; 'chromaticity-coordinates-green-y' = $mm.GreenY
            'chromaticity-coordinates-blue-x' = $mm.BlueX; 'chromaticity-coordinates-blue-y' = $mm.BlueY
            'white-coordinates-x' = $mm.WhiteX; 'white-coordinates-y' = $mm.WhiteY
            'max-luminance' = $mm.MaxLum; 'min-luminance' = $mm.MinLum
        }
        foreach ($k in $pairs.Keys) {
            if ($null -ne $pairs[$k]) { $set += @('--set', ('{0}={1}' -f $k, ([double]$pairs[$k]).ToString('0.######', $inv))) }
        }
    }
    if ($src.Cll -and -not $out.Cll -and ($src.Cll.MaxCll -gt 0 -or $src.Cll.MaxFall -gt 0)) {
        $set += @('--set', "max-content-light=$($src.Cll.MaxCll)", '--set', "max-frame-light=$($src.Cll.MaxFall)")
    }
    if ($set.Count -eq 0) {
        Write-Info 'HDR10 metadata (mastering display, MaxCLL/MaxFALL) carried over by the encoder.'
        return
    }
    $rc = Invoke-Native $Mkvpropedit (@($OutFile, '--edit', 'track:v1') + $set)
    Write-Log "mkvpropedit (HDR metadata) exit code: $rc"
    if ($rc -ge 2) {
        Write-Info 'WARNING: could not write the HDR10 metadata into the output.'
        $Ctx.Notes += 'HDR10 metadata missing; '
        return
    }
    Write-Info 'HDR10 metadata was missing from the encoded video; copied from the source into the MKV.'
    $Ctx.Notes += 'HDR10 metadata added to MKV; '
}

# Number of tracks (video, audio, subtitles - not attachments) in an MKV, numbered 1.. the way mkvpropedit counts them.
function Get-TrackCount {
    param([string]$Path)
    $ErrorActionPreference = 'Continue'
    $out = & $FFprobe -v error -show_entries stream=codec_type -of csv=p=0 -i $Path
    if ($LASTEXITCODE -ne 0 -or -not $out) { return 0 }
    return @(@($out) | Where-Object { $_ -and $_.Trim() -ne 'attachment' }).Count
}

# mkvmerge options for the source file: what to leave out (chapters, tags, cover art / attachments).
function Get-MkvSourceFlags {
    $f = @()
    if ($script:RemoveChapters) { $f += '--no-chapters' }
    if ($script:StripTags) { $f += @('--no-global-tags', '--no-track-tags') }
    if ($script:RemoveCover) { $f += '--no-attachments' }
    return $f
}

# mkvmerge options for the chosen subtitle tracks: nothing = all, -S = none, -s ids = those tracks.
function Get-MkvSubArgs {
    $sp = $script:SubPlan
    if (-not $sp -or $sp.All.Count -eq 0 -or -not $sp.Subset) { return @() }
    if ($sp.Items.Count -eq 0) { return @('-S') }
    return @('-s', ((@($sp.Items | ForEach-Object { $_.Index })) -join ','))
}

# ---------------------------------------------------------------------
#  Dolby Vision route
# ---------------------------------------------------------------------
function Invoke-DvPipeline {
    param([string]$InFile, [string]$OutFile, [string]$JobDir, $Info, $Plan, [hashtable]$Ctx)
    $Ctx.Route = 'Dolby Vision'
    Write-Log 'Route: Dolby Vision pipeline'

    $src   = Join-Path $JobDir 'source.hevc'
    $rpu   = Join-Path $JobDir 'rpu.bin'
    $json  = Join-Path $JobDir 'hdr10plus.json'
    $enc   = Join-Path $JobDir 'encoded.hevc'
    $dv    = Join-Path $JobDir 'dv.hevc'
    $final = Join-Path $JobDir 'final.hevc'
    $useHdr10Plus = $EnableHdr10Plus

    if (Test-Path -LiteralPath $final) {
        Write-Info 'Found a finished stream from an earlier run, skipping to the mux.'
        $Ctx.Notes += 'Resumed from earlier run; '
        # hdr10plus.json is deleted when extraction fails, so if it is still here HDR10+ was injected on the earlier run
        $useHdr10Plus = (Test-Path -LiteralPath $json)
    }
    else {
        Write-Host ''
        Write-Host '[1/7] Extracting source HEVC bitstream...'
        Set-Step '1/7 Extract source HEVC bitstream'
        $rc = Invoke-Native $FFmpeg (@('-y') + $FfQuiet + @('-i', $InFile, '-map', '0:v:0', '-c:v', 'copy', '-bsf:v', 'hevc_mp4toannexb', '-f', 'hevc', $src)) -Duration $Info.Duration
        Write-Log "ffmpeg exit code: $rc"
        if ($rc -ne 0) {
            Write-Info 'Failed to extract HEVC bitstream.'
            Remove-Item -LiteralPath $src -Force -ErrorAction SilentlyContinue
            return $false
        }

        Write-Host ''
        Write-Host '[2/7] Extracting Dolby Vision RPU...'
        Set-Step '2/7 Extract Dolby Vision RPU'
        # Profile 7 (UHD Blu-ray, dual layer) cannot go into a single-layer file as it is: dovi_tool mode 2 converts its
        # RPU to profile 8.1, whose base layer is HDR10 - exactly what the re-encoded video is.
        $rpuArgs = @('extract-rpu', '-i', $src, '-o', $rpu)
        # black bars cropped away: the RPU's letterbox (active area) offsets are set to 0 to match
        if ($script:CropUsed) { $rpuArgs = @('--crop') + $rpuArgs }
        if ($Info.DvProfile -eq '7') {
            $rpuArgs = @('-m', '2') + $rpuArgs
            Write-Info 'Dolby Vision profile 7 source: converting the RPU to profile 8.1.'
            $Ctx.Notes += 'DV profile 7 converted to 8.1; '
        }
        $rc = Invoke-Native $DoviTool $rpuArgs
        Write-Log "dovi_tool extract-rpu exit code: $rc"
        if ($rc -ne 0) {
            Write-Info 'Failed to extract Dolby Vision RPU.'
            Remove-Item -LiteralPath $src, $rpu -Force -ErrorAction SilentlyContinue
            return $false
        }

        if ($useHdr10Plus) {
            Write-Host ''
            Write-Host '[3/7] Extracting HDR10+ metadata...'
            Set-Step '3/7 Extract HDR10+ metadata'
            $rc = Invoke-Native $Hdr10PlusTool @('extract', '-o', $json, $src)
            Write-Log "hdr10plus_tool extract exit code: $rc"
            if ($rc -ne 0) {
                Write-Info 'No HDR10+ metadata found, continuing with Dolby Vision only.'
                Remove-Item -LiteralPath $json -Force -ErrorAction SilentlyContinue
                $useHdr10Plus = $false
            }
        }
        Remove-Item -LiteralPath $src -Force -ErrorAction SilentlyContinue

        Write-Host ''
        Write-Host "[4/7] Encoding with $($script:ActiveEncoder.ToUpper()), 10-bit, quality $($script:QualityName) ($($script:EncodeQuality))..."
        # Profile 8 has an HDR10-compatible base layer, so it gets BT.2020/PQ tags.
        # Profile 5 uses the proprietary IPTPQc2 colour space: it must NOT be tagged BT.2020/PQ, only its full range flag is kept.
        $dvTags = $Hdr10Tags
        if ($Info.DvProfile -eq '5') { $dvTags = @('-color_range', 'pc') }
        Write-Log ('Colour tags for encode: ' + ($dvTags -join ' '))
        $mapping  = @('-map', '0:v:0', '-an', '-sn')
        $tail     = @('-f', 'hevc')
        $attempts = @(Get-EncodeAttempts -Mode 'dv' -Info $Info -Plan $Plan -Tags $dvTags)
        $ok = Invoke-EncodeAttempts -InFile $InFile -Mapping $mapping -Tail $tail -Target $enc -Attempts $attempts -Duration $Info.Duration
        if (-not (@($ok) | Select-Object -Last 1)) {
            Write-Info 'Encoding failed.'
            Remove-Item -LiteralPath $enc -Force -ErrorAction SilentlyContinue
            return $false
        }

        Write-Host ''
        Write-Host '[5/7] Injecting Dolby Vision RPU...'
        Set-Step '5/7 Inject Dolby Vision RPU'
        $rc = Invoke-Native $DoviTool @('inject-rpu', '-i', $enc, '--rpu-in', $rpu, '-o', "$dv.part")
        Write-Log "dovi_tool inject-rpu exit code: $rc"
        if ($rc -ne 0) {
            Write-Info 'Dolby Vision injection failed. The encoded stream was kept in the job folder.'
            Remove-Item -LiteralPath "$dv.part" -Force -ErrorAction SilentlyContinue
            return $false
        }
        Move-Item -LiteralPath "$dv.part" -Destination $dv -Force
        Remove-Item -LiteralPath $enc -Force -ErrorAction SilentlyContinue

        if ($useHdr10Plus) {
            Write-Host ''
            Write-Host '[6/7] Injecting HDR10+ metadata...'
            Set-Step '6/7 Inject HDR10+ metadata'
            $rc = Invoke-Native $Hdr10PlusTool @('inject', '-i', $dv, '-j', $json, '-o', "$final.part")
            Write-Log "hdr10plus_tool inject exit code: $rc"
            if ($rc -ne 0) {
                Write-Info 'HDR10+ injection failed. The Dolby Vision stream was kept in the job folder.'
                Remove-Item -LiteralPath "$final.part" -Force -ErrorAction SilentlyContinue
                return $false
            }
            Move-Item -LiteralPath "$final.part" -Destination $final -Force
            Remove-Item -LiteralPath $dv -Force -ErrorAction SilentlyContinue
        }
        else {
            Move-Item -LiteralPath $dv -Destination $final -Force
        }
    }
    $Ctx.Hdr10Plus = $(if ($useHdr10Plus) { 'Yes' } else { 'No' })

    Write-Host ''
    Write-Host '[7/7] Muxing final MKV...'
    Set-Step '7/7 Mux final MKV'
    $mk = @('--gui-mode', '-o', $OutFile)     # --gui-mode: machine-readable progress lines
    if ($script:StripTags) { $mk += '--disable-track-statistics-tags' }
    $mk += @('--default-duration', "0:$($Info.Fps)p", $final)
    $ap = $script:AudioPlan
    if ($ap -and $ap.AnyTranscode) {
        # audio goes through ffmpeg into its own file first, then mkvmerge takes audio from there and everything else from the source
        $audioFile = Join-Path $JobDir 'audio.mka'
        Remove-Item -LiteralPath $audioFile -Force -ErrorAction SilentlyContinue
        Set-Step '7/7 Convert audio'
        Write-Info "Audio: $($ap.Summary)"
        $aud = Get-AudioFfArgs $ap
        Start-FfReport
        $rc = Invoke-Native $FFmpeg (@('-y') + $FfQuiet + @('-i', $InFile, '-vn', '-sn', '-dn') + @($aud.Map) + @($aud.Codec) + @('-map_chapters', '-1', $audioFile)) -Duration $Info.Duration
        Stop-FfReport 'audio conversion'
        Write-Log "ffmpeg audio exit code: $rc"
        if ($rc -ne 0) {
            Write-Info 'Audio conversion failed. The finished video stream was kept in the job folder; re-run to retry.'
            Remove-Item -LiteralPath $audioFile -Force -ErrorAction SilentlyContinue
            return $false
        }
        Set-Step '7/7 Mux final MKV'
        $mk += @('--no-chapters', '--no-global-tags', '--no-track-tags', '-D', '-S', $audioFile)
        $mk += @(Get-MkvSourceFlags)
        $mk += @('-D', '-A')
        $mk += @(Get-MkvSubArgs)
        $mk += $InFile
    }
    else {
        $mk += @(Get-MkvSourceFlags)
        $mk += '-D'
        if ($ap -and $ap.Subset) {
            $mk += @('-a', ((@($ap.Items | ForEach-Object { $_.Stream.Index })) -join ','))
        }
        $mk += @(Get-MkvSubArgs)
        $mk += $InFile
    }
    $rc = Invoke-Native $Mkvmerge $mk
    Write-Log "mkvmerge exit code: $rc"
    if ($rc -ge 2) {
        Write-Info 'Muxing failed. The finished stream was kept in the job folder; re-run to retry the mux only.'
        Remove-Item -LiteralPath $OutFile -Force -ErrorAction SilentlyContinue
        return $false
    }

    $outInfo = Get-SourceInfo $OutFile
    if ($outInfo -and $outInfo.HasDv) {
        Write-Info "Dolby Vision configuration record found in the output (profile $($outInfo.DvProfile))."
        if ($outInfo.DvProfile -eq '7') {
            Write-Info 'WARNING: the output is still marked Dolby Vision profile 7.'
            $Ctx.Notes += 'Output still DV profile 7; '
        }
    }
    else {
        Write-Info 'WARNING: No Dolby Vision configuration record found in the output.'
        $Ctx.Notes += 'No DV config record in output; '
    }
    return $true
}

# ---------------------------------------------------------------------
#  CSV summary
# ---------------------------------------------------------------------
function Add-SummaryRow {
    param([hashtable]$Ctx)
    $row = [pscustomobject][ordered]@{
        Started        = $Ctx.Started
        File           = $Ctx.File
        Result         = $Ctx.Result
        FailedStep     = $Ctx.FailedStep
        Route          = $Ctx.Route
        Encoder        = $Ctx.Encoder
        SourceCodec    = $Ctx.Codec
        SourceRes      = $Ctx.Resolution
        OutputRes      = $Ctx.OutputRes
        Interlaced     = $Ctx.Interlaced
        DvProfile      = $Ctx.DvProfile
        Hdr10Plus      = $Ctx.Hdr10Plus
        Audio          = $Ctx.Audio
        Subtitles      = $Ctx.Subtitles
        Quality        = $Ctx.Quality
        Preset         = $Ctx.Preset
        SourceMB       = $Ctx.SourceMB
        OutputMB       = $Ctx.OutputMB
        ReductionPct   = $Ctx.ReductionPct
        SourceKbps     = $Ctx.SourceKbps
        OutputKbps     = $Ctx.OutputKbps
        SourceSeconds  = $Ctx.SourceSeconds
        OutputSeconds  = $Ctx.OutputSeconds
        ElapsedSeconds = $Ctx.ElapsedSeconds
        Elapsed        = $Ctx.Elapsed
        SourceDeleted  = $Ctx.SourceDeleted
        Notes          = $Ctx.Notes.Trim()
    }
    try {
        $row | Export-Csv -LiteralPath $CsvFile -Append -NoTypeInformation -Encoding UTF8
    }
    catch {
        # most likely the CSV is open in Excel; do not lose the row
        $alt = Join-Path $LogDir ('encode_summary_{0}.csv' -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
        try {
            $row | Export-Csv -LiteralPath $alt -NoTypeInformation -Encoding UTF8
            Write-Info "WARNING: could not write $CsvFile ($($_.Exception.Message)). Row saved to $alt"
        }
        catch {
            Write-Info "WARNING: could not write the CSV summary row: $($_.Exception.Message)"
        }
    }
}

# ---------------------------------------------------------------------
#  Encode one file. Returns $true / $false.
# ---------------------------------------------------------------------
function Invoke-EncodeFile {
    param([System.IO.FileSystemInfo]$File, [hashtable]$Ctx)

    $inFile  = $File.FullName       # what is encoded (for a Blu-ray / DVD: its copy in the job folder, set below)
    $srcPath = $File.FullName       # the source as given: a file, a disc folder or an .iso
    $isDisc  = Test-DiscSource $srcPath
    $isDiscFolder = $isDisc -and (Test-Path -LiteralPath $srcPath -PathType Container)
    $base    = $File.BaseName
    if ($isDisc) { $base = Get-DiscName $srcPath }
    $qKey = $srcPath.ToLowerInvariant()
    # replace the original: the result goes where the source is (after it has been verified), the source is deleted
    $replace = [bool]$ReplaceSource -or $script:FileReplace.ContainsKey($qKey)
    if ($replace -and $isDiscFolder) { $replace = $false; $noReplaceDisc = $true } else { $noReplaceDisc = $false }
    $outFile = Join-Path $OutputDir ($base + '.mkv')
    if ($replace) { $outFile = Join-Path (Split-Path -Parent $srcPath) ($base + '.mkv') }
    $jobDir  = Join-Path $WorkDir $base
    # the file is built in the temp folder and only moved into the output folder when it is complete,
    # so a cancelled or failed encode never leaves a half-written .mkv where Plex can see it
    $partFile = Join-Path $jobDir ($base + '.mkv.part')
    $script:LogFile = Join-Path $LogDir ($base + '.log')

    [System.IO.File]::AppendAllText($script:LogFile, [Environment]::NewLine, $script:Utf8NoBom)
    Write-Log '================ START ================'
    Write-Log "Input: $srcPath"
    Write-Log "Output: $outFile"
    # quality for this file: its own preset from the file list, else the run's default
    $qSpec = $script:DefaultQualitySpec
    if ($script:FileQuality.ContainsKey($qKey) -and $script:FileQuality[$qKey]) { $qSpec = $script:FileQuality[$qKey] }
    Use-Quality $qSpec
    # maximum size for this file: its own from the file list, else the run's -Resolution
    $res = $Resolution
    if ($script:FileRes.ContainsKey($qKey)) { $res = $script:FileRes[$qKey] }
    if ($res -eq '720p') { $script:MaxWidth = 1280; $script:MaxHeight = 720 } else { $script:MaxWidth = 1920; $script:MaxHeight = 1080 }
    # delete the source after a verified encode: this file's own choice from the file list, else the run's
    $script:DeleteSourceWhenDone = $script:RunDelete
    if ($script:FileDelete.ContainsKey($qKey)) { $script:DeleteSourceWhenDone = $script:FileDelete[$qKey] }
    if ($replace) { $script:DeleteSourceWhenDone = $true }
    if ($isDiscFolder -and $DeleteSourceWhenDone) {
        $script:DeleteSourceWhenDone = $false
        Write-Info 'This is a disc folder: it is never deleted or replaced. The result is saved in the output folder.'
        $Ctx.Notes += 'Disc folder kept; '
    }
    elseif ($noReplaceDisc) { Write-Info 'This is a disc folder: it is never replaced. The result is saved in the output folder.' }
    # Recycle Bin: only where Windows really keeps the file (else it would be deleted permanently without asking)
    if ($RecycleSource -and $DeleteSourceWhenDone -and -not (Test-CanRecycle $srcPath ([long]$File.Length))) {
        $script:DeleteSourceWhenDone = $false
        $msg = 'The Recycle Bin is not available for this file (a network or removable drive, the Recycle Bin is switched off, or it is too small for the file), so the source is kept'
        if ($replace) {
            $replace = $false
            $outFile = Join-Path $OutputDir ($base + '.mkv')
            $msg += ' and not replaced; the result is saved in the output folder'
        }
        Write-Info ($msg + '.')
        $Ctx.Notes += 'Recycle Bin not available, source kept; '
    }
    Write-Log ("Settings: encoder {0}, quality {1} ({2}), preset {3}, max size {4}x{5}, HDR10+ {6}, strip tags {7}, delete source {8}, replace original {9}, remove chapters {10}, remove cover/attachments {11}" -f `
        $script:ActiveEncoder.ToUpper(), $script:QualityName, $script:EncodeQuality, $script:ActivePreset, $MaxWidth, $MaxHeight, $EnableHdr10Plus, $script:StripTags, $DeleteSourceWhenDone, $replace, $script:RemoveChapters, $script:RemoveCover)
    Write-Log "Remove track names: $($script:RemoveTrackNames)"
    Write-Host "Input:  $srcPath"
    Write-Host "Output: $outFile"
    Write-Host "Log:    $($script:LogFile)"

    $Ctx.Quality = "$($script:QualityName) ($($script:EncodeQuality))"
    $Ctx.Preset  = $script:ActivePreset
    $Ctx.Encoder = $script:ActiveEncoder.ToUpper()
    $srcBytes = 0
    if (-not $isDisc) { $srcBytes = $File.Length }

    # ----- never overwrite anything: not the source itself (unless replacing it), and not another existing file -----
    $sameAsSource = $false
    try { $sameAsSource = ([System.IO.Path]::GetFullPath($outFile) -ieq [System.IO.Path]::GetFullPath($srcPath)) } catch { }
    if ($sameAsSource -and -not $replace) {
        Write-Info 'Skipped: the output file would overwrite the source file. Choose a different output folder.'
        $Ctx.Skipped = $true
        $Ctx.Notes += 'Output path equals the source; '
        return $true
    }
    if (-not $sameAsSource -and (Test-Path -LiteralPath $outFile)) {
        Write-Info 'Skipped: an output file with this name already exists. Delete or rename it to encode this file again.'
        $Ctx.Skipped = $true
        $Ctx.Notes += 'Output already exists; '
        return $true
    }

    New-Item -ItemType Directory -Path $jobDir -Force | Out-Null

    # ----- Blu-ray / DVD: copy the main title into the job folder first (kept there if a later step fails, for a re-run) -----
    if ($isDisc) {
        Set-Step 'Copying the title from the disc'
        $disc = $null
        $wantTitle = 0
        if ($script:FileTitle.ContainsKey($qKey)) { $wantTitle = $script:FileTitle[$qKey] }
        try {
            $disc = Open-DiscSource $srcPath $wantTitle
            $srcBytes = $disc.Bytes
            $which = $(if ($disc.Number -eq $disc.MainNumber) { 'main title' } else { "title $($disc.Number)" })
            Write-Info "$($disc.Kind) source, $which`: $($disc.Title) ($(Format-Size ([math]::Round($disc.Bytes / 1MB, 1))))"
            $discCopy = Join-Path $jobDir ('{0}.title{1}.disc.mkv' -f $base, $disc.Number)
            if (Test-Path -LiteralPath $discCopy) { Write-Info 'Using the disc copy from an earlier attempt.' }
            elseif (-not (Test-FreeSpace $jobDir ([long]($disc.Bytes * 1.02) + 1GB) 'the copy of the disc title')) { return $false }
            elseif (-not (Copy-DiscTitle $disc $discCopy)) {
                Write-Info 'Copying the title from the disc failed. Copy-protected (encrypted) discs cannot be read: use a decrypted backup.'
                return $false
            }
        }
        catch {
            Write-Info "Could not open the disc: $($_.Exception.Message)"
            return $false
        }
        finally { Close-DiscSource $disc }
        $inFile = $discCopy
    }
    $Ctx.SourceMB = [math]::Round($srcBytes / 1MB, 1)
    Write-Log "Source size: $($Ctx.SourceMB) MB"

    # ----- probe -----
    Set-Step 'Reading the source'
    $info = Get-SourceInfo $inFile
    if (-not $info) {
        Write-Info 'Could not read video properties with ffprobe.'
        return $false
    }
    $Ctx.Codec      = $info.Codec
    $Ctx.Resolution = "$($info.Width)x$($info.Height)"
    $Ctx.Interlaced = $(if ($info.Interlaced) { 'Yes' } else { 'No' })
    $Ctx.DvProfile  = $info.DvProfile
    $Ctx.SourceSeconds = $(if ($info.Duration) { [math]::Round($info.Duration) } else { '' })
    if ($info.Duration -and $info.Duration -gt 0) { $Ctx.SourceKbps = [math]::Round($srcBytes * 8 / $info.Duration / 1000) }

    # ----- enough free space? (estimated from the preset's top bitrate; the job folder holds the video, the audio
    # and the finished file at the same time) -----
    $encBytes = [long](Get-Item -LiteralPath $inFile).Length
    $estOut = $encBytes
    if ($info.Duration -and $info.Duration -gt 0) {
        $vMbps = 12.0
        if ($script:TargetKbps -gt 0) { $vMbps = $script:TargetKbps / 1000.0 } elseif ($script:RateRange) { $vMbps = [double]$script:RateRange[1] }
        $estOut = [long][math]::Min([double]$encBytes, $vMbps * 1000000 / 8 * $info.Duration + 0.15 * $encBytes)
    }
    $already = (Get-FolderBytes $jobDir) - $(if ($isDisc) { $encBytes } else { 0 })
    if (-not (Test-FreeSpace $jobDir ([long](2 * $estOut + 1GB - [math]::Max(0, $already))) 'the temp files')) { return $false }
    if ($replace) {
        $dstRoot = [System.IO.Path]::GetPathRoot($outFile); $wrkRoot = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($jobDir))
        if ($dstRoot -ine $wrkRoot -and -not (Test-FreeSpace $outFile ([long]($estOut + 512MB)) 'the new file next to the original')) { return $false }
    }

    $yn = @{ $true = 'Yes'; $false = 'No' }
    Write-Info ("Source: codec {0}, {1}x{2}, {3} fps, interlaced {4}, Dolby Vision {5}, DV profile {6}, PQ HDR {7}" -f `
        $info.Codec, $info.Width, $info.Height, $info.Fps, $yn[[bool]$info.Interlaced], $yn[[bool]$info.HasDv], $info.DvProfile, $yn[[bool]$info.IsHdr])

    # ----- HDR: keep, HDR10 only (no Dolby Vision) or SDR -----
    $hdrMode = $script:Hdr.ToLowerInvariant()
    if ($script:FileHdr.ContainsKey($qKey)) { $hdrMode = $script:FileHdr[$qKey] }
    $srcHdr = ($info.IsHdr -or $info.Transfer -eq 'arib-std-b67')   # PQ (HDR10, Dolby Vision) or HLG
    $toSdr = $false
    $script:DropDv = $false
    if ($hdrMode -ne 'keep' -and $info.HasDv -and $info.DvProfile -eq '5') {
        Write-Info 'Dolby Vision profile 5 has no HDR10 picture underneath, so it is kept as Dolby Vision.'
        $Ctx.Notes += 'Dolby Vision profile 5 kept; '
        $hdrMode = 'keep'
    }
    if ($hdrMode -eq 'hdr10' -and $info.HasDv) {
        Write-Info 'HDR10 only: Dolby Vision (and HDR10+) are left out; the HDR10 picture is kept.'
        $Ctx.Notes += 'Dolby Vision left out (HDR10 only); '
        $script:DropDv = $true
    }
    elseif ($hdrMode -eq 'sdr' -and $srcHdr) {
        Write-Info 'Converting HDR to SDR (tone mapping on the CPU, so the encode is slower).'
        $Ctx.Notes += 'HDR converted to SDR; '
        $script:DropDv = [bool]$info.HasDv
        $toSdr = $true
    }
    Write-Log "HDR: $hdrMode (source HDR $($yn[[bool]$srcHdr]), Dolby Vision $($yn[[bool]$info.HasDv]))"

    $spec = $AudioTracks
    $key = $qKey   # per-file choices are keyed by the path in the file list (for a disc: the disc, not its copy)
    if ($script:FileAudio.ContainsKey($key) -and $script:FileAudio[$key]) { $spec = $script:FileAudio[$key] }
    $convSpec = ''
    if ($script:FileConv.ContainsKey($key) -and $script:FileConv[$key]) { $convSpec = $script:FileConv[$key] }
    $script:AudioPlan = Get-AudioPlan $inFile $spec $convSpec
    if ($script:AudioNote) { Write-Info $script:AudioNote.Trim(); $Ctx.Notes += $script:AudioNote }
    $Ctx.Audio = $script:AudioPlan.Summary
    foreach ($it in $script:AudioPlan.Items) {
        $st = $it.Stream
        $how = 'copy'; if ($it.Transcode) { $how = "-> $(if ($it.Target -eq 'aac') { 'AAC' } else { 'E-AC-3' }) $($it.Kbps)k" }
        Write-Info ("Audio track {0}: {1}, {2} ch, {3}, {4}" -f $st.Track, $st.Codec, $st.Channels, $(if ($st.Lang) { $st.Lang } else { 'und' }), $how)
    }
    if ($script:AudioPlan.All.Count -gt 0) { Write-Info "Audio: $($script:AudioPlan.Summary)" }

    $subSpec = ''
    if ($script:FileSubs.ContainsKey($key) -and $script:FileSubs[$key]) { $subSpec = $script:FileSubs[$key] }
    $script:SubPlan = Get-SubPlan $inFile $subSpec
    $script:SubLater = @()
    if ($script:SubPlan.Note) { Write-Info $script:SubPlan.Note.Trim(); $Ctx.Notes += $script:SubPlan.Note }
    $Ctx.Subtitles = $script:SubPlan.Summary
    foreach ($sb in $script:SubPlan.Items) {
        Write-Info ("Subtitle track {0}: {1}, {2}{3}{4}" -f $sb.Track, $(if ($sb.Readable) { $sb.Codec } else { 'a format ffmpeg can''t read (copied with mkvmerge)' }), $(if ($sb.Lang) { $sb.Lang } else { 'und' }), $(if ($sb.Forced) { ', forced' } else { '' }), $(if ($sb.Title) { ", $($sb.Title)" } else { '' }))
    }
    if ($script:SubPlan.All.Count -gt 0) { Write-Info "Subtitles: $($script:SubPlan.Summary)" }
    $extSubs = @()
    if ($script:FileExtSubs.ContainsKey($key)) { $extSubs = @(Get-ExternalSubs $script:FileExtSubs[$key]) }
    foreach ($es in $extSubs) { Write-Info ("Subtitle file to add: {0}, {1}{2}" -f $es.Path, $es.Lang, $(if ($es.Forced) { ', forced' } else { '' })) }
    if ($extSubs.Count -gt 0) { $Ctx.Subtitles = "$($Ctx.Subtitles), $($extSubs.Count) file(s) added" }

    $crop = $null
    if (-not $NoCrop) {
        Set-Step 'Looking for black bars'
        $crop = Find-Crop $inFile $info
        if ($crop) {
            Write-Info ("Black bars: cropping {0}x{1} to {2}x{3} (top {4}, bottom {5}, left {6}, right {7})." -f $info.Width, $info.Height, $crop.W, $crop.H, $crop.Top, $crop.Bottom, $crop.Left, $crop.Right)
            $Ctx.Notes += "Cropped to $($crop.W)x$($crop.H); "
        }
        else { Write-Info 'No black bars to crop.' }
    }
    $script:CropUsed = [bool]$crop
    $plan = Get-FilterPlan $info $crop
    if ($toSdr) {
        $plan.Sdr = $true
        $info = $info.PSObject.Copy()   # from here on the picture is SDR: no HDR tags, no HDR metadata check
        $info.IsHdr = $false
        $info.Transfer = 'bt709'
    }
    if ($plan.ScaledTo) { Write-Info "Downscaling to $($plan.ScaledTo)"; $Ctx.OutputRes = $plan.ScaledTo }
    elseif ($crop)      { Write-Info 'No scaling needed.'; $Ctx.OutputRes = "$($crop.W)x$($crop.H)" }
    else                { Write-Info 'No scaling needed.'; $Ctx.OutputRes = $Ctx.Resolution }
    if ($info.Interlaced) { Write-Info 'Interlaced source, deinterlacing enabled.' }


    # ----- quality number for the preset's bitrate range -----
    $isDv = ($info.Codec -eq 'hevc' -and $info.HasDv -and $hdrMode -eq 'keep')
    $canEncode = ($isDv -or $script:ActiveEncoder -ne 'qsv' -or $DecoderMap.ContainsKey($info.Codec))
    $resuming = ($isDv -and (Test-Path -LiteralPath (Join-Path $jobDir 'final.hevc')))
    $script:PredictedMbps = $null
    if ($script:RateRange -and $canEncode -and -not $resuming) {
        $mode = $(if ($isDv) { 'dv' } else { 'plain' })
        $script:EncodeQuality = Find-QualityForRange -InFile $inFile -Mode $mode -Info $info -Plan $plan -JobDir $jobDir -Ctx $Ctx
        $Ctx.Quality = "$($script:QualityName) ($($script:EncodeQuality))"
        if ($script:PredictedMbps) { $Ctx.Quality += (', predicted {0:0.0} Mbps' -f $script:PredictedMbps) }
    }
    if ($script:TargetKbps -gt 0 -and $canEncode) {
        $srcV = Get-SourceVideoMbps $inFile $info.Duration
        if ($srcV -gt 0 -and $script:TargetKbps / 1000.0 -gt $srcV) {
            Write-Info ("Average bitrate {0} kbps is above the source's video bitrate ({1:0.0} Mbps); the file may come out larger than needed." -f $script:TargetKbps, $srcV)
            $Ctx.Notes += ("Bitrate above source ({0:0.0} Mbps); " -f $srcV)
        }
    }

    # ----- encode -----
    $ok = $false
    if ($isDv) {
        $ok = Invoke-DvPipeline -InFile $inFile -OutFile $partFile -JobDir $jobDir -Info $info -Plan $plan -Ctx $Ctx
    }
    elseif ($script:ActiveEncoder -ne 'qsv' -or $DecoderMap.ContainsKey($info.Codec)) {
        $ok = Invoke-PlainEncode -InFile $inFile -OutFile $partFile -Info $info -Plan $plan -Ctx $Ctx
    }
    else {
        $script:Step = "route, unsupported codec $($info.Codec)"
        Write-Info "Unsupported video codec for QSV: $($info.Codec). Supported: $($DecoderMap.Keys -join ', ')."
        return $false
    }
    $ok = (@($ok) | Select-Object -Last 1) -eq $true
    if (-not $ok) { return $false }

    # ----- finish: subtitle tracks of the source that ffmpeg couldn't copy -----
    if ($script:SubLater.Count -gt 0) {
        Set-Step 'Copying subtitle tracks'
        $later = ($script:SubLater | ForEach-Object { $_.Track }) -join ', '
        if (Add-SourceSubs -PartFile $partFile -Source $inFile -Items $script:SubLater) {
            Write-Info "Subtitle track(s) $later copied with mkvmerge (after the other subtitle tracks)."
        }
        else {
            Write-Info "Subtitle track(s) $later couldn't be copied$(if (-not (Test-Path -LiteralPath $Mkvmerge)) { ' (MKVToolNix is not installed)' }), so they are left out. The rest of the movie is fine."
            $Ctx.Notes += "Subtitle track(s) $later left out (format not readable); "
        }
    }

    # ----- finish: add the chosen subtitle files (.srt and others) as extra subtitle tracks -----
    if ($extSubs.Count -gt 0) {
        Set-Step 'Adding subtitle files'
        if (-not (Add-ExternalSubs -PartFile $partFile -Subs $extSubs)) {
            Write-Info 'Adding the subtitle file(s) failed. Check that each file is a valid subtitle file.'
            return $false
        }
    }

    # ----- finish: HDR10 metadata (profile 5 Dolby Vision has no HDR10 base layer, so it is left alone) -----
    if ($info.IsHdr -and $info.DvProfile -ne '5' -and (Test-Path -LiteralPath $Mkvpropedit)) {
        Set-Step 'Checking HDR metadata'
        Repair-HdrMeta -InFile $inFile -OutFile $partFile -Ctx $Ctx
    }

    # ----- finish: strip tags -----
    $keepSource = $false
    if ($script:StripTags) {
        Set-Step 'Removing tags'
        $rc = Invoke-Native $Mkvpropedit @($partFile, '--tags', 'all:')
        Write-Log "mkvpropedit exit code: $rc"
        if ($rc -ge 2) {
            Write-Info 'Tag stripping failed, keeping the source file.'
            $Ctx.Notes += 'Tag stripping failed; '
            $keepSource = $true
        }
    }

    # ----- finish: remove track names (the "title" of every video, audio and subtitle track) -----
    if ($script:RemoveTrackNames) {
        Set-Step 'Removing track names'
        $nTracks = Get-TrackCount $partFile
        if ($nTracks -gt 0) {
            $pe = @($partFile)
            for ($t = 1; $t -le $nTracks; $t++) { $pe += @('--edit', "track:$t", '--delete', 'name') }
            $rc = Invoke-Native $Mkvpropedit $pe
            Write-Log "mkvpropedit (track names) exit code: $rc"
            if ($rc -ge 2) {
                Write-Info 'Removing the track names failed, keeping the source file.'
                $Ctx.Notes += 'Track name removal failed; '
                $keepSource = $true
            }
        }
    }

    # ----- verify (before the job folder, which may hold a disc copy, is removed): video track length within 2 s -----
    $verified = $false
    $wantDelete = $DeleteSourceWhenDone -and -not $keepSource
    if ($wantDelete) {
        # compare the length of the VIDEO track only: the whole-file duration can differ because an audio track
        # runs longer than the picture (seen on some MP4 sources), which used to block deletion of good encodes
        Set-Step 'Verifying the result'
        $srcVid = Get-VideoLengthSeconds $inFile $info.Duration
        $outVid = Get-VideoLengthSeconds $partFile $info.Duration
        if ($srcVid -and $outVid) {
            $diff = [math]::Abs($srcVid - $outVid)
            Write-Log ("Video length: source {0:0.00} s, output {1:0.00} s, difference {2:0.00} s" -f $srcVid, $outVid, $diff)
            if ($diff -le 2) { $verified = $true }
        }
        else {
            Write-Log 'Video length could not be measured for one of the files.'
        }
    }
    if ($replace -and -not $verified) {
        # never touch the original without a verified result: save it in the output folder instead
        $outFile = Join-Path $OutputDir ($base + '.mkv')
        $clash = $false
        try { $clash = ([System.IO.Path]::GetFullPath($outFile) -ieq [System.IO.Path]::GetFullPath($srcPath)) } catch { }
        if ($clash -or (Test-Path -LiteralPath $outFile)) {
            Write-Info "WARNING: Could not verify the result, so the original was not replaced. The result was left in $partFile"
            $Ctx.Notes += 'Output not verified, original kept, result left in the temp folder; '
            $Ctx.SourceDeleted = 'No'
            return $true
        }
        Write-Info 'WARNING: Could not verify the result, so the original was not replaced. The result is saved in the output folder.'
        $Ctx.Notes += 'Output not verified, original kept; '
        $replace = $false
        $wantDelete = $false
        $sameAsSource = $false
    }

    # ----- finish: move the completed file into place (same drive as the temp folder: instant; else a copy) -----
    $Ctx.SourceDeleted = $(if ($DeleteSourceWhenDone) { 'No' } else { 'Not requested' })
    if ($replace -and $sameAsSource) {
        # same name as the original (an .mkv): copy next to it under a temporary name, then swap
        Set-Step 'Replacing the original file'
        $newFile = $outFile + '.encodemedia-new'
        if (Test-Path -LiteralPath $newFile) { Remove-Item -LiteralPath $newFile -Force }
        Move-Item -LiteralPath $partFile -Destination $newFile
        try { $how = Remove-Source $srcPath }
        catch {
            # the original couldn't be removed: it stays, and the new file goes to the output folder (or stays next to it)
            Write-Info "WARNING: $($_.Exception.Message). The original was kept."
            $alt = Join-Path $OutputDir ($base + '.mkv')
            if (-not (Test-Path -LiteralPath $alt)) { Move-Item -LiteralPath $newFile -Destination $alt; Write-Info "The result was saved in the output folder: $alt" }
            else { Write-Info "The result was left in $newFile" }
            $Ctx.Notes += 'Original could not be removed, kept; '
            return $true
        }
        Rename-Item -LiteralPath $newFile -NewName ([System.IO.Path]::GetFileName($outFile))
        Write-Log "Original $how."
        $Ctx.SourceDeleted = 'Yes'
        $Ctx.Replaced = $true
        $Ctx.Notes += 'Original replaced; '
        Write-Info "Original replaced: $outFile"
    }
    else {
        Set-Step $(if ($replace) { 'Moving next to the original' } else { 'Moving to the output folder' })
        if (Test-Path -LiteralPath $outFile) {
            Write-Info "An output file with this name appeared while encoding, so the result was left in $partFile"
            return $false
        }
        Move-Item -LiteralPath $partFile -Destination $outFile
        Write-Info "Encode complete: $outFile"
        if ($wantDelete) {
            if ($verified) {
                $how = $null
                try { $how = Remove-Source $srcPath }
                catch { Write-Info "WARNING: $($_.Exception.Message). The source was kept."; $Ctx.Notes += 'Source could not be removed, kept; ' }
                if ($how) {
                    if ($replace) { Write-Info "Original file replaced (the source was $how)." } else { Write-Info "Source file $how." }
                    $Ctx.SourceDeleted = $(if ($RecycleSource) { 'Recycle Bin' } else { 'Yes' })
                    if ($replace) { $Ctx.Replaced = $true; $Ctx.Notes += 'Original replaced; ' }
                }
            }
            else {
                Write-Info 'WARNING: Could not verify the output, so the source file was kept.'
                $Ctx.Notes += 'Output not verified, source kept; '
            }
        }
    }

    # the job folder is no longer needed (never reached on failure, so a re-run can resume)
    $full = [System.IO.Path]::GetFullPath($jobDir)
    $workFull = [System.IO.Path]::GetFullPath($WorkDir)
    if ($full.StartsWith($workFull, [System.StringComparison]::OrdinalIgnoreCase) -and ($full.TrimEnd('\', '/') -ne $workFull.TrimEnd('\', '/'))) {
        Remove-Item -LiteralPath $jobDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    # ----- stats -----
    $outDur = Get-DurationSeconds $outFile
    $outBytes = 0
    if (Test-Path -LiteralPath $outFile) { $outBytes = (Get-Item -LiteralPath $outFile).Length }
    $Ctx.OutputMB = [math]::Round($outBytes / 1MB, 1)
    Write-Log "Source size: $($Ctx.SourceMB) MB, output size: $($Ctx.OutputMB) MB"
    if ($srcBytes -gt 0) {
        $Ctx.ReductionPct = [math]::Round(100 - ($outBytes * 100 / $srcBytes), 1)
        Write-Log "Size reduction: $($Ctx.ReductionPct) percent"
    }
    if ($outDur -and $outDur -gt 0) {
        $Ctx.OutputSeconds = [math]::Round($outDur)
        $Ctx.OutputKbps = [math]::Round($outBytes * 8 / $outDur / 1000)
        Write-Log "Average output bitrate: about $($Ctx.OutputKbps) kbps"
        Write-Log "Output duration: $($Ctx.OutputSeconds) seconds"
    }
    if ($info.Duration) { Write-Log "Source duration: $($Ctx.SourceSeconds) seconds" }
    return $true
}

# One file: timing, error handling, log result and CSV row. Returns $true / $false.
function Invoke-FileJob {
    param([System.IO.FileSystemInfo]$File)

    $ctx = @{
        Started = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); File = $File.Name; Result = 'Failed'; FailedStep = ''
        Route = ''; Encoder = ''; Codec = ''; Resolution = ''; OutputRes = ''; Interlaced = ''; DvProfile = ''; Hdr10Plus = 'No'
        Quality = ''; Preset = ''; SourceMB = ''; OutputMB = ''; ReductionPct = ''; SourceKbps = ''; OutputKbps = ''
        SourceSeconds = ''; OutputSeconds = ''; ElapsedSeconds = ''; Elapsed = ''; SourceDeleted = 'No'; Notes = ''; Skipped = $false; Audio = ''; Subtitles = ''
    }
    $script:Step = 'start'
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $ok = $false
    try {
        $result = Invoke-EncodeFile -File $File -Ctx $ctx
        $ok = (@($result) | Select-Object -Last 1) -eq $true
    }
    catch {
        Write-Info "ERROR: $($_.Exception.Message)"
        $ctx.Notes += "Exception: $($_.Exception.Message); "
        $ok = $false
    }
    $sw.Stop()

    $ctx.ElapsedSeconds = [math]::Round($sw.Elapsed.TotalSeconds)
    $ctx.Elapsed = '{0:00}:{1:00}:{2:00}' -f [int][math]::Floor($sw.Elapsed.TotalHours), $sw.Elapsed.Minutes, $sw.Elapsed.Seconds
    $state = 'failed'
    if ($ok -and $ctx.Skipped) {
        $ctx.Result = 'Skipped'
        $state = 'skipped'
        Write-Log 'RESULT: SKIPPED'
        Send-Gui ("RESULT|skipped|{0}|{1}" -f $File.FullName, $ctx.Notes.Trim().TrimEnd(';'))
    }
    elseif ($ok) {
        $ctx.Result = 'Success'
        $state = 'ok'
        Write-Log 'RESULT: SUCCESS'
        $sum = "$($ctx.Elapsed)"
        if ($ctx.OutputMB -ne '') {
            $chg = '-' + $ctx.ReductionPct + '%'
            if ([double]$ctx.ReductionPct -lt 0) { $chg = '+' + (-[double]$ctx.ReductionPct) + '%' }
            $sum = ('{0} -> {1} ({2}), {3}' -f (Format-Size $ctx.SourceMB), (Format-Size $ctx.OutputMB), $chg, $ctx.Elapsed)
        }
        if ($ctx.Replaced) { $sum += ', original replaced' }
        elseif ($ctx.SourceDeleted -eq 'Yes') { $sum += ', source deleted' }
        elseif ($ctx.SourceDeleted -eq 'Recycle Bin') { $sum += ', source in the Recycle Bin' }
        Send-Gui ("RESULT|ok|{0}|{1}" -f $File.FullName, $sum)
    }
    else {
        $ctx.Result = 'Failed'
        $ctx.FailedStep = $script:Step
        Write-Log "RESULT: FAILED during step: $($script:Step)"
        Send-Gui ("RESULT|failed|{0}|failed during: {1}" -f $File.FullName, $script:Step)
        # keep the job folder only if it holds something worth resuming from
        $jd = Join-Path $WorkDir (Get-JobBase $File)
        if ((Test-Path -LiteralPath $jd) -and -not (Get-ChildItem -LiteralPath $jd -Force | Select-Object -First 1)) {
            Remove-Item -LiteralPath $jd -Force -ErrorAction SilentlyContinue
        }
    }
    Write-Log "Elapsed: $($ctx.Elapsed)"
    Add-SummaryRow $ctx
    return $state
}

# ---------------------------------------------------------------------
#  Start-up checks, quality prompt
# ---------------------------------------------------------------------
# Every exit goes through here so the window can wait for a key press (-PauseAtEnd) and the message stays readable.
function Exit-Script {
    param([int]$Code)
    if ($PauseAtEnd) {
        Write-Host ''
        Write-Host 'Press any key to close this window...'
        try   { $null = $Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown') }
        catch { try { $null = Read-Host } catch { } }
    }
    exit $Code
}

function Stop-WithError {
    param([string]$Message)
    Write-Host $Message -ForegroundColor Red
    Send-Gui "ERROR|$Message"
    Remove-EmptyTempFolder
    Exit-Script 1
}

# The temp folder inside the output folder is removed once nothing is left in it (failed DV jobs stay, so they can resume).
function Remove-EmptyTempFolder {
    if (-not $WorkDir -or -not (Test-Path -LiteralPath $WorkDir -PathType Container)) { return }
    $left = @(Get-ChildItem -LiteralPath $WorkDir -Force | Where-Object { $_.Name -ne '.plexignore' })
    if ($left.Count -eq 0) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
}

function Test-Setup {
    if (-not (Test-Path -LiteralPath $Mkvmerge)) {
        Stop-WithError ("MKVToolNix was not found. Install it, for example with:  winget install -e --id MoritzBunkus.MKVToolNix")
    }
    foreach ($t in @($FFmpeg, $FFprobe, $DoviTool)) {
        if (-not (Test-Path -LiteralPath $t)) { Stop-WithError "Missing tool: $t" }
    }
    if (-not $script:FilesMode -and -not (Test-Path -LiteralPath $InputDir -PathType Container)) {
        try { New-Item -ItemType Directory -Path $InputDir -Force | Out-Null } catch { }
        Stop-WithError "The input folder did not exist, so it was created: $InputDir`nPut the files to encode there, or pick files in EncodeMedia.exe."
    }
    foreach ($d in @($OutputDir, $WorkDir, $LogDir)) {
        if (-not (Test-Path -LiteralPath $d -PathType Container)) {
            try { New-Item -ItemType Directory -Path $d -Force | Out-Null } catch { Stop-WithError "Cannot create folder: $d" }
        }
    }
    # keep Plex (and similar scanners) from picking up half-finished files in the temp folder
    $pi = Join-Path $WorkDir '.plexignore'
    if (-not (Test-Path -LiteralPath $pi)) { try { [System.IO.File]::WriteAllText($pi, "*`r`n") } catch { } }
    if ($script:EnableHdr10Plus -and -not (Test-Path -LiteralPath $Hdr10PlusTool)) {
        Write-Host 'WARNING: hdr10plus_tool not found; HDR10+ processing disabled.' -ForegroundColor Yellow
        $script:EnableHdr10Plus = $false
    }
    if ($script:StripTags -and -not (Test-Path -LiteralPath $Mkvpropedit)) {
        Write-Host 'WARNING: mkvpropedit not found; tags will not be stripped.' -ForegroundColor Yellow
        $script:StripTags = $false
    }
    if ($script:RemoveTrackNames -and -not (Test-Path -LiteralPath $Mkvpropedit)) {
        Write-Host 'WARNING: mkvpropedit not found; track names will not be removed.' -ForegroundColor Yellow
        $script:RemoveTrackNames = $false
    }

    # report files left behind by runs that were cancelled or closed (their process is gone) are removed
    foreach ($old in @(Get-ChildItem -LiteralPath $LogDir -Filter '_ffreport_*.tmp' -File -ErrorAction SilentlyContinue)) {
        $oldPid = 0
        if ($old.BaseName -match '_(\d+)$') { $oldPid = [int]$Matches[1] }
        if ($oldPid -ne $PID -and -not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) {
            Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue
        }
    }

    # ffmpeg wants the report path with forward slashes and an escaped drive colon
    $script:LogDirFF = ($LogDir -replace '\\', '/') -replace ':', '\:'
    $script:FfReportOk = $false
    if ($LogFfmpegOutput) {
        $ErrorActionPreference = 'Continue'
        $env:FFREPORT = "file=$($script:LogDirFF)/_ffreport_test_$PID.tmp:level=32"
        & $FFmpeg -hide_banner -loglevel error -f lavfi -i 'nullsrc=s=16x16:d=0.1' -f null - 2>&1 | Out-Null
        Remove-Item Env:FFREPORT -ErrorAction SilentlyContinue
        $testFile = Join-Path $LogDir "_ffreport_test_$PID.tmp"
        if (Test-Path -LiteralPath $testFile) {
            Remove-Item -LiteralPath $testFile -Force -ErrorAction SilentlyContinue
            $script:FfReportOk = $true
        }
        else {
            Write-Host 'WARNING: ffmpeg report logging is not working, so full ffmpeg output will not be logged. Summary logs are still written.' -ForegroundColor Yellow
        }
    }
}

function Get-GpuNames {
    try {
        return @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop | ForEach-Object { [string]$_.Name })
    }
    catch {
        return @()
    }
}

# A tiny real 10-bit HEVC encode with the given encoder ('nvenc', 'qsv' or 'cpu'). True if it ran.
function Test-EncoderWorks {
    param([string]$Name, [string]$FfmpegPath)
    $ErrorActionPreference = 'Continue'
    if ($Name -eq 'cpu') {
        & $FfmpegPath -hide_banner -loglevel error -f lavfi -i 'nullsrc=s=640x360:d=0.2' -pix_fmt yuv420p10le -c:v libx265 -preset ultrafast -x265-params log-level=error -f null - 2>&1 | Out-Null
        return ($LASTEXITCODE -eq 0)
    }
    $codec = 'hevc_qsv'
    if ($Name -eq 'nvenc') { $codec = 'hevc_nvenc' }
    & $FfmpegPath -hide_banner -loglevel error -f lavfi -i 'nullsrc=s=1280x720:d=0.2' -vf 'format=p010le' -c:v $codec -profile:v main10 -f null - 2>&1 | Out-Null
    return ($LASTEXITCODE -eq 0)
}

# Picks the encoder. -Encoder NVENC / QSV / CPU: that one (an error if it doesn't work). Auto: NVIDIA NVENC when an
# NVIDIA GPU is present and works, else Intel Quick Sync, else the CPU (x265, much slower).
function Resolve-Encoder {
    if (-not (Test-Path -LiteralPath $FFmpeg)) { Stop-WithError "ffmpeg was not found: $FFmpeg" }
    if ($Encoder -ne 'Auto') {
        $want = $Encoder.ToLower()
        $names = @{ nvenc = 'NVIDIA NVENC'; qsv = 'Intel Quick Sync'; cpu = 'the CPU encoder (x265)' }
        Write-Host "Encoder chosen: $($names[$want])"
        if (Test-EncoderWorks $want $FFmpeg) { return $want }
        Stop-WithError "$($names[$want]) could not be started on this PC. Choose Auto or another encoder (check the graphics driver for NVIDIA / Intel)."
    }
    $gpus = @(Get-GpuNames)
    if ($gpus.Count -gt 0) { Write-Host ('Video adapters: ' + ($gpus -join '; ')) }
    else                   { Write-Host 'Video adapters: could not be listed.' }
    $hasNvidia = (@($gpus | Where-Object { $_ -match 'NVIDIA' })).Count -gt 0

    # when the adapters cannot be listed, NVENC is still tried
    if ($hasNvidia -or $gpus.Count -eq 0) {
        if (Test-EncoderWorks 'nvenc' $FFmpeg) { return 'nvenc' }
        if ($hasNvidia) {
            Write-Host 'WARNING: an NVIDIA GPU was found but NVENC did not work (driver?). Falling back to Intel Quick Sync.' -ForegroundColor Yellow
        }
    }
    else {
        Write-Host 'No NVIDIA GPU found, using Intel Quick Sync.'
    }
    if (Test-EncoderWorks 'qsv' $FFmpeg) { return 'qsv' }
    Write-Host 'WARNING: neither NVIDIA NVENC nor Intel Quick Sync could be started, so the CPU (x265) is used. This is much slower.' -ForegroundColor Yellow
    if (Test-EncoderWorks 'cpu' $FFmpeg) { return 'cpu' }
    Stop-WithError 'No encoder could be started (NVIDIA NVENC, Intel Quick Sync or the CPU). Check the graphics drivers.'
}

# Sets $script:EncodeQuality / QualityName from a preset name (Low, Medium, High, VeryHigh / "Very High") or a plain number.
function Use-Quality {
    param([string]$Spec)
    $s = ([string]$Spec).Trim() -replace '\s', ''
    if (-not $s) { $s = $DefaultPreset }
    $n = 0
    $script:TargetKbps = 0
    if ($s -match '^(?i)(\d+)k(bps)?$') {
        # average bitrate in kbps
        $kb = [int]$Matches[1]
        if ($kb -lt 500)   { $kb = 500 }
        if ($kb -gt 80000) { $kb = 80000 }
        $script:TargetKbps = $kb
        $script:EncodeQuality = "$kb kbps"
        $script:QualityName = 'Avg bitrate'
        $script:RateRange = $null
        return
    }
    if ([int]::TryParse($s, [ref]$n) -and $n -ge 1 -and $n -le 51) {
        $script:EncodeQuality = $n
        $script:QualityName = 'Custom'
        $script:RateRange = $null
        return
    }
    foreach ($a in $QualityAliases.Keys) { if ($a -ieq $s) { $s = $QualityAliases[$a] } }
    $key = @($QualityPresets.Keys | Where-Object { $_ -ieq $s })[0]
    if (-not $key) {
        Write-Info "Unknown quality '$Spec', using $DefaultPreset."
        $key = $DefaultPreset
    }
    $p = $QualityPresets[$key]
    $script:EncodeQuality = $p[$script:ActiveEncoder]
    $script:QualityName = $p.Label
    $script:RateRange = @([double]$p.MinMbps, [double]$p.MaxMbps)
}

# The run's default quality: -Quality, or a menu when started by hand without it.
function Get-QualityChoice {
    if ($Quality) { return $Quality }
    if ($GuiMode) { return $DefaultPreset }
    $keys = @($QualityPresets.Keys)
    Write-Host ''
    Write-Host 'Select the quality:'
    for ($i = 0; $i -lt $keys.Count; $i++) {
        $p = $QualityPresets[$keys[$i]]
        Write-Host ("  {0} : {1}  ({2}-{3} Mbps video)" -f ($i + 1), $p.Label, $p.MinMbps, $p.MaxMbps)
    }
    while ($true) {
        $answer = $null
        try   { $answer = [string]$Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown').Character }
        catch { $answer = Read-Host "Enter 1-$($keys.Count)" }
        $n = 0
        if ([int]::TryParse(([string]$answer).Trim(), [ref]$n) -and $n -ge 1 -and $n -le $keys.Count) {
            Write-Host "Quality: $($QualityPresets[$keys[$n - 1]].Label)"
            return $keys[$n - 1]
        }
    }
}

# =====================================================================
#  MAIN
# =====================================================================

# Files passed with -InputFile / -FileList: FileInfo objects in the order given, without duplicates.
function Get-SelectedFiles {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($p in @($InputFile)) { if ($p) { $paths.Add([string]$p) } }
    if ($FileList) {
        if (-not (Test-Path -LiteralPath $FileList -PathType Leaf)) { Stop-WithError "The file list was not found: $FileList" }
        foreach ($line in [System.IO.File]::ReadAllLines($FileList, [System.Text.Encoding]::UTF8)) {
            $parts = $line.Split([char]9)
            $t = $parts[0].Trim().Trim('"')
            if (-not $t) { continue }
            try { $dr = Get-DiscRoot ([System.IO.Path]::GetFullPath($t)); if ($dr) { $t = $dr } } catch { }   # BDMV / VIDEO_TS: the disc folder
            $paths.Add($t)
            if ($parts.Count -gt 1 -and $parts[1].Trim()) {
                try { $script:FileAudio[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[1].Trim() } catch { }
            }
            if ($parts.Count -gt 3 -and $parts[3].Trim()) {
                try { $script:FileConv[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[3].Trim() } catch { }
            }
            if ($parts.Count -gt 2 -and $parts[2].Trim()) {
                try { $script:FileSubs[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[2].Trim() } catch { }
            }
            if ($parts.Count -gt 4 -and $parts[4].Trim()) {
                try { $script:FileQuality[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[4].Trim() } catch { }
            }
            if ($parts.Count -gt 5 -and $parts[5].Trim() -in @('1080p', '720p')) {
                try { $script:FileRes[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[5].Trim() } catch { }
            }
            if ($parts.Count -gt 6 -and $parts[6].Trim() -in @('delete', 'keep')) {
                try { $script:FileDelete[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = ($parts[6].Trim() -eq 'delete') } catch { }
            }
            if ($parts.Count -gt 7 -and $parts[7].Trim() -eq 'replace') {
                try { $script:FileReplace[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $true } catch { }
            }
            if ($parts.Count -gt 8 -and $parts[8].Trim() -match '^\d+$') {
                try { $script:FileTitle[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = [int]$parts[8].Trim() } catch { }
            }
            if ($parts.Count -gt 9 -and $parts[9].Trim()) {
                try { $script:FileExtSubs[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[9].Trim() } catch { }
            }
            if ($parts.Count -gt 10 -and $parts[10].Trim() -in @('keep', 'hdr10', 'sdr')) {
                try { $script:FileHdr[[System.IO.Path]::GetFullPath($t).ToLowerInvariant()] = $parts[10].Trim().ToLowerInvariant() } catch { }
            }
        }
    }
    $seen = @{}
    $found = New-Object System.Collections.Generic.List[System.IO.FileSystemInfo]
    $missing = 0
    foreach ($p in $paths) {
        $full = $null
        try { $full = [System.IO.Path]::GetFullPath($p) } catch { }
        # a file, or a Blu-ray / DVD folder
        if (-not $full -or -not ((Test-Path -LiteralPath $full -PathType Leaf) -or (Get-DiscRoot $full))) {
            Write-Host "Not found, skipped: $p" -ForegroundColor Yellow
            $missing++
            continue
        }
        if (Test-Path -LiteralPath $full -PathType Container) { $full = Get-DiscRoot $full }   # BDMV / VIDEO_TS picked: the disc folder
        $key = $full.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        $found.Add((Get-Item -LiteralPath $full))
    }
    return [pscustomobject]@{ Files = $found.ToArray(); Missing = $missing }
}

function Invoke-Main {
    if ($ListAudio) { Invoke-ListAudio }
    if ($GuiMode) { try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { } }
    Set-Step 'Checking the encoder'
    $picked = Resolve-Encoder
    $script:ActiveEncoder = ([string](@($picked) | Select-Object -Last 1)).ToLower()

    $script:FilesMode = [bool]((@($InputFile) | Where-Object { $_ }) -or $FileList)

    # output folder: -OutputFolder, else the folder last chosen in EncodeMedia.exe. There is no built-in default.
    $chosen = $OutputFolder
    if (-not $chosen -and (Test-Path -LiteralPath $SettingsFile)) {
        foreach ($line in [System.IO.File]::ReadAllLines($SettingsFile)) {
            if ($line -match '^\s*OutputFolder\s*=\s*(.+?)\s*$') { $chosen = $Matches[1] }
        }
    }
    if (-not $chosen) {
        Stop-WithError 'No output folder has been chosen. Pick one in cVa Encoder for Plex, or pass -OutputFolder <folder>.'
    }
    $target = $null
    try { $target = [System.IO.Path]::GetFullPath($chosen.Trim('"')) } catch { Stop-WithError "The output folder path is not valid: $chosen" }
    $script:OutputDir = $target
    $script:WorkDir   = Join-Path $target $TempFolderName
    if ($KeepSource) { $script:DeleteSourceWhenDone = $false }
    $script:RunDelete = $script:DeleteSourceWhenDone   # the run's choice; a FileList line can override it per file
    if ($KeepTags) { $script:StripTags = $false }
    Test-Setup

    # an older summary CSV without the Audio/Subtitles columns cannot be appended to cleanly, so set it aside
    if (Test-Path -LiteralPath $CsvFile) {
        $csvHead = ''
        try { $csvHead = [string](Get-Content -LiteralPath $CsvFile -TotalCount 1) } catch { }
        if ($csvHead -and $csvHead -notmatch '"Subtitles"') {
            $old = Join-Path $LogDir ('encode_summary_old_{0}.csv' -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
            try { Move-Item -LiteralPath $CsvFile -Destination $old -Force; Write-Host "The previous summary CSV has a different layout and was renamed to $old" } catch { }
        }
    }

    if ($script:FilesMode) { Write-Host "Output: $OutputDir   Work: $WorkDir" }
    else                   { Write-Host "Input: $InputDir   Output: $OutputDir   Work: $WorkDir" }
    if ($AudioMode -eq 'Eac3') { Write-Host 'Audio: tracks are converted to E-AC-3 (max 5.1) unless already E-AC-3.' }
    if ($AudioMode -eq 'Aac')  { Write-Host 'Audio: tracks are converted to AAC (max 5.1) unless already AAC.' }
    else                       { Write-Host 'Audio: passthrough (no conversion).' }
    if ($AudioTracks)          { Write-Host "Audio tracks kept: $AudioTracks" }
    if ($DeleteSourceWhenDone -and $RecycleSource) { Write-Host 'Source files will go to the Recycle Bin after each verified encode.' -ForegroundColor Yellow }
    elseif ($DeleteSourceWhenDone) { Write-Host 'Source files will be deleted after each verified encode.' -ForegroundColor Yellow }
    else                       { Write-Host 'Source files will be kept.' }

    if ($script:ActiveEncoder -eq 'nvenc') {
        $script:ActivePreset = $NvencPreset
        Write-Host 'Encoder: NVIDIA NVENC (hevc_nvenc), 10-bit, preset p7 (slowest)' -ForegroundColor Green
    }
    elseif ($script:ActiveEncoder -eq 'cpu') {
        $script:ActivePreset = $X265Preset
        Write-Host "Encoder: CPU (libx265), 10-bit, preset $X265Preset" -ForegroundColor Green
    }
    else {
        $script:ActivePreset = $QsvPreset
        Write-Host 'Encoder: Intel Quick Sync (hevc_qsv), 10-bit, preset slow' -ForegroundColor Green
    }

    $script:DefaultQualitySpec = [string](@(Get-QualityChoice) | Select-Object -Last 1)
    Use-Quality $script:DefaultQualitySpec
    Write-Host "Default quality: $($script:QualityName) ($($script:EncodeQuality)); files can have their own. Size: up to $Resolution."
    Write-Host ''

    $failed = 0
    if ($script:FilesMode) {
        Write-Host 'Using the files you selected.'
        $sel = Get-SelectedFiles
        $files = @($sel.Files)
        $failed += [int]$sel.Missing
    }
    else {
        Write-Host "Scanning `"$InputDir`" for video files..."
        $files = @(Get-ChildItem -LiteralPath $InputDir -File |
                   Where-Object { $VideoExtensions -contains $_.Extension.ToLowerInvariant() } |
                   Sort-Object Name)
    }
    if ($files.Count -eq 0) {
        Stop-WithError 'No video files found.'
    }
    $n = 0
    foreach ($f in $files) { $n++; Write-Host ("  {0}: {1}" -f $n, $f.Name) }
    Write-Host "Found $($files.Count) file(s)."
    Send-Gui "RUN|$($files.Count)"

    $idx = 0
    $done = 0
    $skipped = 0
    foreach ($f in $files) {
        $idx++
        Write-Host ''
        Write-Host ('=' * 60)
        Write-Host "Processing $idx of $($files.Count): $($f.Name)"
        Write-Host ('=' * 60)
        Send-Gui ("FILE|{0}|{1}|{2}|{3}" -f $idx, $files.Count, $f.FullName, (Join-Path $WorkDir (Get-JobBase $f)))
        $res = [string](@(Invoke-FileJob -File $f) | Select-Object -Last 1)
        if ($res -eq 'ok')           { $done++ }
        elseif ($res -eq 'skipped')  { $skipped++; Write-Host "Skipped: $($f.Name)" -ForegroundColor Yellow }
        else                         { $failed++;  Write-Host "Failed: $($f.Name)" -ForegroundColor Red }
    }
    Remove-EmptyTempFolder

    Write-Host ''
    Write-Host ('=' * 60)
    Write-Host "All files processed. Encoded: $done   Skipped: $skipped   Failed: $failed"
    Write-Host "Summary CSV: $CsvFile"
    Write-Host ('=' * 60)
    Send-Gui "DONE|$done|$skipped|$failed"
    if ($failed -gt 0) { Exit-Script 1 }
    Exit-Script 0
}

try {
    Invoke-Main
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Send-Gui "ERROR|$($_.Exception.Message)"
    Remove-EmptyTempFolder
    Exit-Script 1
}
