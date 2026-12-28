<p align="center">
  <a href="README.md">简体中文</a> · <strong>English</strong>
</p>

# Backdrop for Codex

[![Latest release](https://img.shields.io/github/v/release/TogawaSakiko-desuwa/backdrop-for-codex?display_name=tag)](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest)
[![CI](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/actions/workflows/ci.yml/badge.svg)](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

Give Codex for Windows a background of your own. Trim a video into a quiet loop, pick different scenes for Home and Chat, or let the wallpaper follow your schedule and theme.

[**Download for Windows 11 x64**](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest) · [Quick start](#quick-start) · [Wallpaper studio](#wallpaper-studio) · [Auto switch](#auto-switch) · [Upgrades](#upgrades-and-rollback) · [简体中文](README.md)

![Trimming a video and setting three focus keyframes in Wallpaper studio](docs/images/v1.7-studio-en-US.png)

**Upgrading from v1.6.1 requires one manual install.** Starting with v1.7.0, you can check for stable releases manually or opt into daily reminders or automatic downloads in Settings. [Changelog](CHANGELOG.md)

## Quick start

1. Install the official Microsoft Store or MSIX x64 version of Codex on Windows 11 x64.
2. Download the `-win-x64.zip` from [Releases](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest). Extract the entire ZIP to an empty local folder you can write to. Run `BackdropForCodex.exe` as a standard user. The package includes the .NET runtime.
3. Drop a photo or video into the workbench, or create a wallpaper from a pattern in **Wallpaper studio**. Adjust the preview and select **Apply & launch Codex**.
4. Read the local debugging notice before confirming. Backdrop then starts or connects to Codex. If Codex is already running without debugging enabled, save your work, quit Codex completely and try again.
5. After the first successful activation, Backdrop tries to create `Codex（动态背景）.lnk` on the desktop. Use that shortcut to start with your saved wallpaper. Double-click the tray icon to reopen the workbench.

**Save** keeps your profile for later. **Apply** changes the running wallpaper. Choose **Restore official background** in the workbench or tray to remove the wallpaper and keep your profiles.

> [!CAUTION]
> Backdrop is an independent community project with no affiliation to OpenAI or Microsoft. Enhanced launch opens a local Chrome DevTools Protocol (CDP) port that other processes on this PC may be able to access. Never forward this port or run Backdrop as administrator. Fully exit Codex to close the port. [Security policy](SECURITY.md)

<details>
<summary>Verify the ZIP and its build provenance</summary>

The portable executable has no Windows Authenticode signature. Place one ZIP and its matching `-SHA256SUMS.txt` in an empty directory. Open PowerShell there and compare the computed SHA-256 with the ZIP entry in the checksum file. The last command uses the [GitHub CLI](https://cli.github.com/) to verify the build attestation. The `.spdx.json` file lists software components. The built-in updater uses the signed `-update.json` manifest on supported stable releases.

```powershell
$zip = Get-Item .\BackdropForCodex-v*-win-x64.zip
Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256
Get-Content .\BackdropForCodex-v*-SHA256SUMS.txt
gh attestation verify $zip.FullName --repo TogawaSakiko-desuwa/backdrop-for-codex
```

</details>

<details>
<summary>See the result in a real Codex window</summary>

![Local wallpaper in a Codex conversation](docs/images/codex-backdrop-conversation.png)

| Warm tones | Bright colors | Full window |
| --- | --- | --- |
| ![A warm background](docs/images/codex-backdrop-warm.png) | ![A vivid image with an overlay](docs/images/codex-backdrop-vivid.png) | ![Camping wallpaper](docs/images/codex-backdrop-camp.png) |

The media in these Codex screenshots is for illustration only and is excluded from the downloads.

</details>

## Wallpaper studio

Select **Edit** on a profile or gallery item, or press `Ctrl+O` inside the studio to open a file. You can also start with eight patterns and twelve palettes. A still pattern exports as a PNG up to 4K. Reopen that PNG to adjust its original parameters.

| Task | Controls |
| --- | --- |
| Reframe a shot | Crop, rotate and mirror under **Frame**. Adjust exposure, saturation and blur under **Color**. Photos also support filters |
| Animate a photo | Use **Motion** to zoom, pan or breathe. Switch to **Codex** to see how the image sits behind the interface. Hold to compare, press `F11` for full screen and `Esc` to return |
| Make a quiet loop | Drag the trim handles, set the speed between 0.25× and 3×, then choose Repeat, Blend or Bounce |
| Follow a subject | Select **Create path** on the timeline, then drag the start and end points on the canvas. Move the playhead and choose **Add keyframe**. Set easing and hold time across up to 32 keys |

Scroll to zoom the timeline. Shift-scroll or drag with the middle mouse button to pan. Drag the blue handles to trim the video and the diamonds below them to retime keyframes. Within the same editing session, **Restore path** brings back the keys after you try another focus mode.

Pause for a sharper view of a cut or focus point. Fast 4K playback may reduce preview resolution or drop frames. Export renders each frame at your chosen resolution and speed.

**Use in profile** creates a copy in **Studio creations**, selects it in the profile draft and saves an editable project locally. **Export…** writes a separate PNG or silent H.264 MP4. Movies run at 24 fps and can last from one frame to 20 minutes. Video editing depends on the codecs available in Windows.

The studio saves a local recovery draft. Resume it on your next visit or choose **Keep and start new**. Keep the original files. If a source moves, select **Find original…** and locate the same file. If it no longer matches, you can still edit the rendered copy of a saved creation.

## Local gallery and profiles

![Local gallery with favorites, groups, folder sync and slideshow controls](docs/images/v1.7-gallery-en-US.png)

Select **Local gallery** on the left or drop a folder or several files on the workbench. Preview, edit, favorite or group wallpapers and create profiles in batches. **Sync folder** follows the top level of a local folder. If files move, use **Missing** to relink them or remove their references.

Profiles hold your media, framing and appearance settings. Duplicate, rename or delete a profile, or edit several in the profile library. Leave a profile empty to use the official background.

## Auto switch

Open **Auto switch** in the title bar. Pick profiles or choose **Add files**. If you see **Set global & save**, the first slide or the wallpaper matching the current time or theme becomes the global wallpaper. If the workbench says “Pending” after you save, select **Apply**.

![A daily wallpaper schedule with four local start times](docs/images/v1.7-schedule-en-US.png)

| Mode | Behavior |
| --- | --- |
| Slideshow | Pick at least two wallpapers. Reorder or shuffle them, with an interval of 1 to 1,440 minutes. Missing items are skipped when another is available |
| Schedule | Choose up to 24 distinct local start times. The last wallpaper carries over until the first slot of the next day |
| Theme | Choose light and dark profiles. Backdrop follows Codex first and falls back to the Windows app theme |

- Start a slideshow from favorites, a group or a synced folder. To include new files, choose **Update slideshow**, save and apply again.
- In the tray, **Switch global wallpaper** lets you pick a profile, skip to the next item or pause switching. A manual choice stays in effect until the next interval, schedule slot or theme change. Your draft stays intact.
- Auto switch is off by default. It uses only images and silent videos in the current applied set. Apply again after adding, changing or relinking media. Rules never launch Codex or restart playback after a pause or restore.
- **Settings → Wallpaper transitions** offers fades and crossfades from 0.15 to 1.5 seconds. Transitions are off by default and also work across pages.

## Pages and readability

![Previewing the Codex layout and adjusting the sidebar independently](docs/images/v1.7-workbench-en-US.png)

Turn on **Switch by page** to pick an image, a silent video or the official background for Home and Chat. Page assignments take priority over the global slideshow. Other pages keep the global profile. Page switching is off by default.

Try different themes and aspect ratios under the preview. Fit, crop or stretch the wallpaper. Drag the crop focus and use the arrow keys for fine adjustments.

Start with one of six readability presets. The sidebar, chat and input can inherit global settings or use their own opacity and blur. Pick different overlay colors for light and dark themes. **Auto adjust** uses each image or the first video frame to adapt the overlay and glass across profiles. Turning it off restores the manual values.

## Upgrades and rollback

**Coming from v1.6.1?** Exit the old Backdrop from the tray, extract the new release into a separate folder and apply once to refresh the shortcut. A Codex instance already running with debugging enabled can stay open. Revisit the introduction under **Settings → What’s new**.

**Built-in updates** follow stable GitHub releases from this repository. Keep the original `BackdropForCodex.exe` name in a writable local directory and run as a standard user. Open **Software updates** in Settings or the tray.

| Choice | Behavior |
| --- | --- |
| Manual (default) | Contact GitHub only when you check. You choose whether to download |
| Notify | Check automatically at most once every 24 hours while running and show an alert |
| Automatic | Check on the same schedule and download in the background. Confirm major upgrades, canceled versions and versions that previously failed to start manually |

Once the update is ready, exit from the tray and launch as usual. You can cancel before exiting. Changing the check mode keeps a ready download. On the next launch, Backdrop verifies the signature and hashes and starts a trial. If the trial exits early or fails to report readiness within 45 seconds, Backdrop attempts to continue with the old executable. This recovery covers startup only. The updater replaces only the Backdrop executable. Download the full ZIP for current documentation and licenses. [Update signing](docs/UPDATE_SIGNING.md)

**Local previews and release candidates** use `%LOCALAPPDATA%\CodexWallpaper\Preview` and a separate preview shortcut. Built-in stable updates are disabled. Choose **Settings → Local profile backup → From stable** to import existing profiles as a draft.

**Returning to v1.6.1?** Follow the [rollback steps](docs/SETTINGS_ROLLBACK.md). Before changing compatible v3 settings for the first time, Backdrop preserves a read-only `settings.v1.6.1.backup.json`. Older builds reject settings with `appearance` or `automaticReadability`. A `.backdrop` backup contains profiles and media references for a compatible version under the same Windows account. Back up original media and studio projects separately.

## Compatibility and limits

| Source | Support |
| --- | --- |
| Local files | PNG, JPEG, WebP and muted MP4/WebM loops on ordinary local disks. Images up to 512 MiB, 32,768 pixels on either side and about 33.5 MP. Videos up to 8 GiB |
| Wallpaper Engine Image / Video | Plays files directly from installed Workshop, `projects/myprojects` and `projects/backup` projects in a verified Steam installation |
| Wallpaper Engine Scene / Web | Experimental and manually activated. Supports 32-bit and 64-bit engines. Choose Auto, 1440p at 60 fps, 1080p at 60 fps or 720p at 30 fps. Actual frame rate depends on content, hardware and system load |
| Unsupported | Windows 10, Arm, macOS, Linux, Codex web, CLI or portable Win32 editions, per-window or per-conversation wallpapers |

If several Wallpaper Engine installations are found, choose one for this session. Backdrop never browses online Workshop listings, subscribes to or downloads projects, or runs Application or unknown projects. Scene and Web capture uses the verified project window only. Project scripts, input and audio stay out of Codex. Third-party Web projects may go online and Wallpaper Engine may play sound. Backdrop closes only its own project window on exit.

## Troubleshooting

**Why is it still running?** Closing the window or pressing `Alt+F4` hides the workbench in the tray. Use **Exit** in the tray to stop playback and quit.

**Did the wallpaper disappear after a Codex update?** If it was playing, leave the new window open for up to 20 seconds while Backdrop checks for a verified replacement process and workspace. If it does not resume, retry the enhanced shortcut after the workspace loads. Only quit Codex first if it is running without debugging enabled. Layout changes may temporarily affect some glass effects. You can export a diagnostic report from Settings.

**How do I reset or remove Backdrop?** Back up settings you want to keep first. **Settings → Reset app** clears this channel’s settings, switching rules, gallery records, studio drafts, update preferences, migration and rollback backups, and the owned shortcut. Original files, saved projects and rendered creations remain. Exit Backdrop from the tray, fully exit Codex and delete the extracted folder. Stable data lives under `%LOCALAPPDATA%\CodexWallpaper`. The `Preview` subfolder belongs to the separate preview channel.

## Security and privacy

Backdrop verifies the official package, process, session, IPv4 loopback endpoint and target workspace before applying anything. It leaves the Codex package and content security policy intact. It reads no chats, collects no telemetry and runs no media HTTP server. Verified local media loads through a file input and `blob:` URLs. Replacement, restore and exit clean up only Backdrop’s own page resources.

[Privacy](PRIVACY.md) · [Threat model](THREAT_MODEL.md) · [Report a security issue privately](SECURITY.md) · [Bugs and suggestions](https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/issues/new/choose)

## Build from source

Use Windows 11 x64 and .NET SDK 10.0.301 or a newer patch in the same feature band, as specified in [global.json](global.json). CI and release builds use 10.0.303.

```powershell
dotnet restore .\BackdropForCodex.slnx --locked-mode
dotnet build .\BackdropForCodex.slnx --configuration Release --no-restore
dotnet test .\BackdropForCodex.slnx --configuration Release --no-build --filter "Category!=Integration&Category!=BrowserContract"
dotnet run --project .\src\BackdropForCodex.App\BackdropForCodex.App.csproj
```

Read the [contributing guide](CONTRIBUTING.md) and sign off each commit under the [DCO](DCO.md). Released under the [Apache License 2.0](LICENSE). [Acknowledgements](ACKNOWLEDGEMENTS.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)

Product names and trademarks belong to their respective owners and identify compatible products.
