# Service Bus Viewer Desktop

Electron packages the existing React app with a self-contained .NET backend. Bundles need a graphical desktop and native OS libraries, but no checkout, Node.js or installed .NET runtime.

## Instance mode

Desktop runs in multiple-instance mode by default. Each launch starts its own backend on an available loopback port and gets a separate browser session. Browser preferences such as theme last for that instance. Window size is saved across launches.

To use single-instance mode, close all running Desktop instances and create or edit `desktop-settings.json` next to the Desktop executable. On Windows, use the folder containing `ServiceBusViewer.exe`. On Linux, use the folder containing `ServiceBusViewer`. For a `.deb` installation, this is `/opt/servicebusviewer`, which typically requires administrator access to edit. Development launches read the file from `src/ServiceBusViewer.Desktop`.

```json
{
  "instanceMode": "single"
}
```

Desktop reads the file at startup. In single-instance mode, a second launch brings the existing window forward, the backend uses port 5277, and browser preferences persist. Set `"instanceMode": "multiple"` to switch back. Missing, unreadable, or invalid settings use multiple-instance mode.

## Build a bundle

Current supported bundle targets are Windows, Linux and macOS. Build natively with matching x64 or arm64 Node.js. Windows can also cross-build Linux.

**Requirements:** Node.js/npm compatible with the locked dependencies, the .NET SDK targeted by the backend, and network access for uncached dependencies or runtime downloads. From the repository root:

```sh
npm run web:install
cd src/ServiceBusViewer.Desktop
npm ci
npm exec -- install-electron
npm run bundle
```

Dependency versions are managed in `package.json` and `package-lock.json`. Versioned bundles go to `out/`:

| Target | Bundle directory | Launch file |
| --- | --- | --- |
| Windows | `ServiceBusViewer-<version>-win-<arch>` | `ServiceBusViewer.exe` |
| Linux | `ServiceBusViewer-<version>-linux-<arch>` | `ServiceBusViewer` |
| macOS | `ServiceBusViewer-<version>-darwin-arm64` | `ServiceBusViewer.app` |

The Windows backend is one self-contained `ServiceBusViewer.exe`. .NET extracts native runtime libraries under `%TEMP%\.net` at launch; the compiled UI remains in `resources/backend/wwwroot`.

Copy the whole bundle to a matching machine, preserving Linux executable modes and symlinks. Unsupported targets or versions fail. A build replaces only its target directory and removes it on failure; verify success before distribution.

### Create a Windows ZIP

From `src/ServiceBusViewer.Desktop`, build and archive the Windows bundle:

```powershell
npm run bundle
$version = (Get-Content package.json -Raw | ConvertFrom-Json).version
$arch = "x64" # Set to "arm64" for an arm64 build.
$bundle = "out/ServiceBusViewer-$version-win-$arch"
Compress-Archive -LiteralPath $bundle -DestinationPath "$bundle.zip" -Force
```

The archive is written to `out/ServiceBusViewer-<version>-win-<arch>.zip`.

### Build Linux on Windows

From `src/ServiceBusViewer.Desktop`, build and archive Linux x64:

```powershell
npm run bundle -- --platform=linux --arch=x64
$version = (Get-Content package.json -Raw | ConvertFrom-Json).version
$bundle = "out/ServiceBusViewer-$version-linux-x64"
Compress-Archive -LiteralPath $bundle -DestinationPath "$bundle.zip" -Force
```

Use `--arch=arm64` for arm64. Windows-to-Linux is the only supported cross-build; it needs no WSL or extra tools. Validate the bundle on Linux before distribution.

After extracting a Windows-created ZIP on Linux, restore permissions and launch as a regular user:

```sh
chmod u+x ./ServiceBusViewer ./resources/backend/ServiceBusViewer ./chrome-sandbox ./chrome_crashpad_handler
./ServiceBusViewer
```

Keep Electron's sandbox enabled; do not run the app as root.

## Ubuntu DEB installer

The only installer target is Ubuntu 24.04 amd64 (x64). Run `npm run package:deb` on Ubuntu with `dpkg-deb` and Bash, or on Windows with the existing `Ubuntu-24.04` WSL distribution. It writes `out/ServiceBusViewer-<version>-linux-x64.deb` and checks package metadata and permissions; it installs no tools and changes no system configuration.

Open the DEB in Ubuntu's installer or install it from a terminal (replace `VERSION` with the filename's version):

```sh
sudo apt install ./ServiceBusViewer-VERSION-linux-x64.deb
```

Launch **Service Bus Viewer** from the application menu or run `servicebusviewer`. It installs under `/opt/servicebusviewer`. The installer applies Electron's required sandbox permission without changing global settings. The app needs broker access and Ubuntu's Electron/.NET libraries. Other Ubuntu releases, Debian derivatives and arm64 are unvalidated installer targets.

## Update the app

There is no in-app updater; update manually:

- **Windows/Linux bundles:** download the matching OS/architecture bundle, close the app, extract and launch the complete new bundle. Remove the old folder after confirming the new one works. Preferences remain in the user profile.
- **Ubuntu DEB:** close the app and install the newer DEB with the command above; apt upgrades the app and retains preferences. Remove it with `sudo apt remove servicebusviewer`.

For a source release, update the desktop version in `package.json` and its lockfile, then rerun the matching build command. Output names derive from package metadata.

## Development

From `src/ServiceBusViewer.Desktop`:

```sh
npm ci
npm exec -- install-electron
npm run stage
npm start
npm test
```

`npm start` stages the app before launch. For diagnostics with staged output, run `npm exec -- electron .`.

The app waits for its backend before showing the UI. API requests stay same-origin, renderer isolation and sandboxing remain enabled, and preferences/window size persist. A second launch focuses the existing window; quitting stops the owned backend.

## Native requirements and troubleshooting

Use an OS supported by both Electron and .NET. See [Electron support](https://github.com/electron/electron#platform-support) and [.NET Linux support](https://learn.microsoft.com/en-us/dotnet/core/install/linux). Linux needs a graphical session plus GTK, NSS, X11/GBM, audio, .NET, timezone, certificate and crypto libraries; see the [.NET Ubuntu dependencies](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install#dependencies). `ldd` can help locate missing libraries but cannot verify GUI startup.

Bundles are unsigned; OS security policy or missing libraries may block launch. Keep system protections enabled. For startup problems, check permissions and, in single-instance mode, port 5277. Restore the whole bundle or rebuild on a supported host if needed.

## Versioned GitHub Releases

Pushing a tag such as `v1.2.0` starts the coordinated release workflow. The tag version must match the existing Service Bus Viewer project version. The workflow builds from the commit named by the tag and publishes these downloads after both native builds and the matching container image succeed:

| Platform | Download |
| --- | --- |
| Windows x64 | `ServiceBusViewer-<version>-win-x64.zip` |
| Linux x64 | `ServiceBusViewer-<version>-linux-x64.tar.gz` |
| Ubuntu 24.04 amd64 installer | `ServiceBusViewer-<version>-linux-x64.deb` |

Each release identifies the exact source commit and the versioned GHCR image digest. Pull the image using the immutable command shown in the release notes, for example `docker pull ghcr.io/veselovandrey/servicebusviewer@sha256:<digest>`; `latest` is not the release identity.

Release publication uses a draft until all three downloads and their source/image identity checks succeed. Linux runs `npm run package:deb` once, then archives the same generated bundle. The publisher checks Debian package name/version/architecture, ownership, permissions and required files using `dpkg-deb`. Installer releases currently require stable versions (`X.Y.Z`); prerelease/build identifiers are rejected by the existing Debian packager.

Release notes start with GitHub-generated changes and a comparison link, followed by source identity, downloads, VirusTotal reports and container identity.

**VirusTotal:** Set the Actions secret `VIRUSTOTAL_API_KEY` to publicly scan release packages. Scans run sequentially: up to 15 minutes per file, then a 15-second pause. API calls are at least 61 seconds apart (adjust with `VIRUSTOTAL_REQUEST_INTERVAL_MS`). HTTP 429 stops submissions; other failures continue to the next file. Scanning never blocks publication. Release notes contain SHA-256 report links; Actions logs contain status and errors. Archive scans may not cover every embedded executable.

A rerun may complete a partial draft only when its tag, commit, image identity and existing asset bytes match. Published releases and tags are immutable; mismatched or unverifiable existing assets stop recovery and require maintainer investigation rather than replacement. Native launch validation still requires matching operating systems and their documented libraries.
