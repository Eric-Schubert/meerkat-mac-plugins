# Meerkat plugins for Mac developers

Five plugins for [Meerkat](https://github.com/dominique-boerner/meerkat). Three are about things
only a Mac has; **Ports** and **App Store Connect** run on macOS, Linux and Windows. Each is a
plugin of its own: install only the ones you want.

| Plugin | What it watches | What it can change |
|---|---|---|
| **Homebrew services** (`EsSoftware.Homebrew`) | The services `brew services` runs, such as a local database. A failed one is an error with the end of its log. | Starts, stops and restarts your own Homebrew services. |
| **Ports** (`EsSoftware.Ports`) | Which of your programs listen on which port, and in which folder they run. Ports you name in the settings are an error when nothing listens on them. | Stops the program on a port, after you confirmed. |
| **Xcode** (`EsSoftware.Xcode`) | Running simulators, the size of DerivedData, simulator data and runtimes. | Boots, shuts down and erases simulators, deletes unavailable ones, empties DerivedData, each erase or delete after you confirmed. |
| **Signing** (`EsSoftware.Signing`) | When your Apple signing certificates and provisioning profiles expire. | Moves expired provisioning profiles that were replaced to the Trash, after you confirmed. |
| **App Store Connect** (`EsSoftware.AppStoreConnect`) | Review results, TestFlight builds and Xcode Cloud runs of your apps. | Nothing. It only reads. |

## Setting them up

Every plugin has a page in the settings of Meerkat. Each option there says in a line what it does.

### Homebrew services

Nothing to set up: the plugin finds `brew` in `/opt/homebrew` or `/usr/local`. Without Homebrew the
page says so and links to [brew.sh](https://brew.sh).

- **Count packages that can be upgraded** asks `brew outdated` every 6 hours and shows the number.
  It never upgrades anything.
- A service that runs as root is shown, but not started or stopped: use `sudo brew services` for it.

### Ports

Works without setup on macOS, Linux and Windows. It asks `lsof` on macOS, `ss` on Linux (package `iproute2`) and
`netstat` on Windows. On Linux and macOS a program of another user is shown without its name and
cannot be stopped; on Windows the folder a program runs in is not shown, and a program that is part of Windows or runs as a service cannot be stopped. To be told when something you depend on is down, add it under **Ports to
watch** with its port and a name, such as `5432` and `Postgres`. While nothing listens there, the
status bar shows an error.

- **Ports the system hands out** shows those too: 49152 to 65535 on macOS and Windows, on Linux
  what `ip_local_port_range` says (32768 to 60999 by default). They are hidden by default.

### Xcode

Needs Xcode, and `xcode-select` pointing to it. If it points to the Command Line Tools, the page
says so and names the command that fixes it: `sudo xcode-select -s /Applications/Xcode.app`.

- **DerivedData limit in GB** is the size above which the page warns you and offers to empty the
  folder. 30 by default.

### Signing

Nothing to set up. It reads the signing certificates whose private key is in your keychain and the
provisioning profiles Xcode downloaded. macOS may ask once whether Meerkat may read the keychain.

- **Days before expiry** is how early a certificate or profile gets a warning. 30 by default; in the
  last 7 days it shows in the status bar too.

### App Store Connect

Needs an API key of App Store Connect, kept as an account of Meerkat (Settings, *Accounts*, kind
*Key file*). The settings of the widget list the steps and link to the right page:

1. In [App Store Connect](https://appstoreconnect.apple.com/access/integrations/api), open *Users
   and Access*, then *Integrations*, then *Team Keys*. Only the account holder or an admin can make
   team keys.
2. Generate an API key with the access *Developer*. The plugin only reads with it.
3. Download the key. Apple offers the `.p8` file once.
4. In the settings of the widget, choose *New account* at *Account*, then that file, and enter
   the *Issuer ID* from the top of the page in App Store Connect and the *Key ID* of the key.
5. *Test connection* says how many apps the key sees.

An individual key, which a member generates in their own profile in App Store Connect, works as
well. It has no Issuer ID: leave that field empty.

A key that version 1.1 stored is handed over to an account named *App Store Connect* the first
time the plugin starts. Needs Meerkat with the contracts 2.5.

## What leaves your computer

Only App Store Connect talks to the internet: it sends requests signed with your API key to
`api.appstoreconnect.apple.com`. Meerkat keeps the key with the account where the system keeps
secrets (the keychain on macOS), never in its settings file. The other four plugins run `brew`, `lsof`, `kill`, `xcrun simctl`, `security` and read
files below `~/Library/Developer`, and send nothing anywhere.

## Install

In the settings of Meerkat, open *Plugins*, show the list of available plugins and press *Install*
next to the ones you want. They are loaded when Meerkat starts the next time. Needs Meerkat 2.10 or
later.

Homebrew services, Xcode and Signing name macOS only: they are about things only a Mac has (Xcode,
the keychain, signing for Apple platforms) or were only tried there (Homebrew).

## Build from source

Needs the .NET 10 SDK.

```sh
dotnet build -c Release -t:InstallPlugin src/EsSoftware.Homebrew
```

copies a plugin to `~/Library/Application Support/Meerkat/plugins`. Quit Meerkat before you
replace a plugin it has loaded, and start it again afterwards. `dotnet test` runs the tests, and
`build/pack.sh` packs the zip of every plugin as a release offers it.

## License

[MIT](LICENSE)
