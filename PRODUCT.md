# Product

## Platform

Windows 11 x64 desktop

## Users

- Windows 11 users of the official Microsoft Store / MSIX Codex desktop app who want to personalize their workspace with local media or installed Wallpaper Engine projects.
- Individuals configuring their own workstation rather than administrators managing shared or remote devices.

## Product Purpose

Backdrop for Codex is an independent Windows companion that lets a user preview, tune, save, and safely apply a visual background to Codex without modifying the Codex package or uploading local media to a project-owned service. Success means the user can confidently move from a chosen source to a readable Codex workspace, recover the official background, and understand any action that could not be completed safely.

## Positioning

The product combines a local-first wallpaper workbench with guarded Codex activation. It verifies Codex and the selected media before applying a backdrop, and it cleans up only the resources it creates.

## Operating Context

- Windows 11 x64 and the official x64 Microsoft Store / MSIX Codex app are the supported environment.
- Users create and switch named background profiles, choose media, adjust crop and readability effects in a live preview, and then apply the selected profile while launching Codex.
- The application can remain in the notification area after its workbench window closes and provides explicit restore and exit actions.
- The current stable release supports local PNG, JPEG, WebP, MP4, and WebM files and installed Wallpaper Engine Image and Video projects from Workshop and Local Projects. Scene and Web support remains experimental.
- Local video is muted and loops. Wallpaper Engine projects may play audio through Wallpaper Engine; Backdrop does not mute or forward audio into Codex.

## Capabilities and Constraints

- Local media remains on the device; Backdrop does not run a media HTTP service.
- Activation stops when the Codex identity or the unique target page cannot be verified. Only validated media can reach that page.
- Image and Video are the stable Wallpaper Engine content types. Scene and Web are experimental. Application and unknown project types are never launched.
- Image and Video use validated local media. Experimental Scene and Web support sends only captured pixels into Codex; project HTML, JavaScript, executables, input, and audio are not forwarded.
- Applying a Scene or Web project reuses a running instance of Wallpaper Engine or starts the verified installation on demand. Project audio can be audible through Wallpaper Engine. Backdrop transports pixels only.
- Users can restore the official background at any time. Settings upgrades preserve older settings before migration.

## Workbench

The workbench keeps the editor, library rail and inspector in place. Opening the studio, gallery, or profile library gives the task the whole window.

- Create a wallpaper from a pattern and palette, save it as a PNG and reopen that original to continue editing.
- Drop files or a folder, preview an image or muted video, and turn a selection into profiles. Organize profiles in a grid, apply a shared look or reconnect missing media after a move.
- Check readability in a light or dark preview, change the aspect ratio and drag the comparison handle. Preview controls do not change Codex settings.
- Undo and redo draft edits, including a batch as one operation. Save commits the draft without starting Codex or replacing a running wallpaper. Apply saves and activates the current selection.
- Back up the draft for the current Windows user. Restoring a backup replaces the draft after confirmation. Keep the original media files available.

The local preview package has its own preferences, settings and enhanced shortcut. A user can import profiles from the stable format 3 settings into an editable draft. Both builds share the single-instance lock.

## Page switching

Page switching is off by default. The selected profile is the global fallback. Home and Conversation can each follow it or select a profile with an image, a muted video or the official background. Unknown or conflicting page signals use the global profile. A deliberately empty profile keeps the official background while observation continues. A media failure allows one attempt with a different global source. A target validation failure ends the session.

An enhanced shortcut uses saved settings. Restore Official ends the running session and keeps the profiles. An active page cannot start a Scene or Web project automatically. See the [roadmap](docs/ROADMAP.md) for the test plan and downgrade procedure.

## Brand Commitments

- The product name is **Backdrop for Codex**. It must remain clear that the project is independent and is not affiliated with, endorsed by, or supported by OpenAI or Microsoft.

## Product Principles

1. Keep the wallpaper visually expressive while keeping Codex content legible and primary.
2. Make source selection, preview, adjustment, and application one understandable workflow.
3. Fail closed at trust boundaries and explain the recovery path in plain language.
4. Preserve local privacy and provide a reliable route back to the official background.

## Accessibility & Inclusion

- The workbench must remain usable with keyboard navigation, visible focus, Windows high-contrast settings, and 200% display scaling.
- Interactive targets should be at least 32 device-independent pixels, with the primary action at least 36.
- Status changes and failures need a single, non-duplicated accessible announcement and localized action labels.
