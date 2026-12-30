# Night Drive Radio

An atmospheric, lightweight Windows music player from a late-night car interior. Add music from your own local collection or a direct radio stream you choose, and relax in three original night scenes with separate rain and traffic ambience.

![Neon avenue](docs/screenshots/headunit.png)

![Winter street](docs/screenshots/winter.png)

## Download for Windows x64

[Download the latest release](https://github.com/SmadXM/NightDriveRadio/releases/latest): choose the self-contained MSI installer or the portable ZIP. The installer uses the current user's local Programs folder and creates a Start menu shortcut; uninstall via Windows Settings → Apps. No administrator account or separate .NET runtime should be required, and no startup or audio output is enabled automatically. Builds are unsigned; check SHA256SUMS.txt before installing. The local user settings and music files are separate from installation.

## Build and run (v0.1.6)

Requires the .NET 10 SDK with Windows desktop support. The NuGet dependency NAudio 3.4.0 is pinned (see the package lock and MIT license).

```powershell
dotnet build src/NightDriveRadio/NightDriveRadio.csproj -c Release -o releases/0.1.6
.\PLAY_NIGHT_DRIVE_RADIO_0.1.6.cmd
```

The application starts silent. Add audio files or a direct authorized HTTP(S) radio station, then press Play. Scene presets: rainy city center, dry neon avenue and snowy neighborhood. Weather and ambience are controlled independently. The three original scenes now play silent H.264 MP4 loops with layered 2.5D perspective motion and a stable cockpit. These are source-art animations, not recorded road footage or a 3D driving game. Choose your own local MP4 from the scene menu for a genuine driving video if desired. The video decoder is released in compact/minimized mode and never changes Windows volume. Local settings stay on the PC. No external commercial music is included.

Original generated images and procedural, non-musical environmental WAV loops are bundled. `docs/GenerateAmbience.py` can regenerate those WAV assets (Python + NumPy). The built-in `--probe` uses only the project's own rainfall fixture at zero volume. Live radio compatibility depends on Windows Media Foundation and the user-provided stream.

## Playlist tools

Import selected files or a user-selected local folder (top level only). The playlist supports title search, favorites filtering, editing selection independent of playback, moving entries up/down and removing entries without deleting the actual media. Mixed file/radio queue order is saved; missing local files remain listed so they can be managed. The screenshot below uses only the project's own environmental WAVs as demo entries.

![Playlist](docs/screenshots/library-r4.png)

The v0.1.3 design is an original automotive-inspired amber display and a real interactive rotary volume control (drag, wheel, keyboard) synchronized to the accessible volume slider. Compact mode remains functional.

![Compact](docs/screenshots/compact-r4.png)


## Local-file equalizer

Ten real EQ bands (31 Hz to 16 kHz, ±6 dB), presets, saved gains, independent per-channel filters and automatic headroom. The spectrum and peak are measured from decoded PCM after EQ and before app volume; idle and live streams show no signal. Local playback uses NAudio shared-mode WASAPI; live radio and ambience remain on their existing Windows playback paths. Direct streams do not support this EQ. No capture, loopback or system volume changes. [NAudio 3.4.0 (MIT)](https://github.com/naudio/NAudio/blob/v3.4.0/LICENSE).

![Local-file equalizer](docs/screenshots/equalizer-r5.png)

## Listening controls

Shuffle, repeat off/all/one, and a session-only 15/30/60/90 minute sleep timer. The timer pauses the player and turns off its ambience, not the computer. Internet stations are opened only by explicit selection; random/local playback never contacts them automatically. [Installer build instructions](installer/README.md).

![Sleep timer](docs/screenshots/sleep-r5.png)

## Moving scenes and branding

Original seven-size Windows icon, matching in-app icon and MSI shortcut / Installed Apps branding. The bundled 14-second rain, dry city and snow loops use independently moving scene layers, perspective projection, and a quiet editorial dissolve; no commercial footage or sound tracks. **Своё видео…** in the scene menu lets you explicitly select a local MP4 for this session; it is always muted and the path is not saved. **Вернуть маршрут** restores the built-in loop. The video toggle keeps the static artwork available for reduced motion. [Motion reproduction and provenance](docs/MOTION_R6.md).
