# Night Drive Radio installer

Build a **per-user x64 Windows MSI** with .NET 10 SDK and the exact WiX CLI 4.0.6. No global installation of the toolchain is required. The MSI is self-contained; the target PC does not need a separately installed .NET runtime.

```powershell
dotnet tool install wix --version 4.0.6 --tool-path D:/tools/wix-4.0.6
pwsh -NoProfile -File installer/Build-Installer.ps1 -WixPath D:/tools/wix-4.0.6/wix.exe
# Optionally use an existing NuGet cache:
# ... -PackagesPath D:/tools/package-cache
```

The version comes from `src/NightDriveRadio/NightDriveRadio.csproj`. Each build creates a fresh run directory under `Work/ReleasePackaging/<version>/run-*`, containing the isolated source copy, effective Windows RID lock, self-contained publication, generated WiX authoring, MSI and SHA-256 manifest. The script prints the MSI path. Only the MSI and its checksum are release artifacts, not the work directory. There is no signing credential in the repository; the generated installer is unsigned.

The repository lock is not changed. Runtime-specific restore is scoped to the isolated project, and the script rejects changes to any original NuGet dependency identity, version or content hash before publication. The runtime packages come from NuGet's official feed. The payload includes the project's original cockpit images and procedural rain/traffic loops; no user music, presets, saved settings, PDBs or credentials. Actual .NET and System.Numerics.Tensors notices and the NAudio MIT notice are included.

Install manually by opening the MSI. The product installs under `%LOCALAPPDATA%\Programs\Night Drive Radio`, creates a Start menu shortcut, appears in Windows installed apps, and supports major upgrades/uninstall. A product-specific stable upgrade code and stable per-path component IDs identify successive versions. The installer uses only its own HKCU component registration data; app settings in `%LOCALAPPDATA%\NightDriveRadio` are never removed. No autostart, autoplay, desktop modifications, changes to other software or custom installer actions. Uninstall through Windows installed apps. Close the app before upgrading. An unsigned MSI may trigger a Windows publisher warning.

The build script does not invoke msiexec or launch/install the product. Validate installation, upgrade and removal in a test VM before distribution; build success alone is not an installation test.
