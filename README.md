# Night Drive Radio

An atmospheric, lightweight Windows music player from a late-night car interior. Add music from your own local collection or a direct radio stream you choose, and relax in three original night scenes with separate rain and traffic ambience.

![Neon avenue](docs/screenshots/night-avenue.png)

![Winter street](docs/screenshots/winter.png)

## Build and run (v0.1.2)

Requires the .NET 10 SDK with Windows desktop support. No additional packages.

```powershell
dotnet build src/NightDriveRadio/NightDriveRadio.csproj -c Release -o releases/0.1.2
.\PLAY_NIGHT_DRIVE_RADIO_0.1.2.cmd
```

The application starts silent. Add audio files or a direct authorized HTTP(S) radio station, then press Play. Scene presets: rainy city center, dry neon avenue and snowy neighborhood. Weather and ambience are controlled independently. The scenes are original static artwork with lightweight animated 2D layers, not a 3D driving game. Local settings stay on the PC. No external commercial music is included.

Original generated images and procedural, non-musical environmental WAV loops are bundled. `docs/GenerateAmbience.py` can regenerate those WAV assets (Python + NumPy). The built-in `--probe` uses only the project's own rainfall fixture at zero volume. Live radio compatibility depends on Windows Media Foundation and the user-provided stream.

## Playlist tools

Import selected files or a user-selected local folder (top level only). The playlist supports title search, favorites filtering, editing selection independent of playback, moving entries up/down and removing entries without deleting the actual media. Mixed file/radio queue order is saved; missing local files remain listed so they can be managed. The screenshot below uses only the project's own environmental WAVs as demo entries.

![Playlist](docs/screenshots/playlist.png)
