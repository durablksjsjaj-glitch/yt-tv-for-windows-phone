# Distributing YouTube TV (YouTubeTVWP)

This is a **Windows Phone 8.1 WinRT** app. It builds to an **`.appx`** package —
not `.xap`. (`.xap` is only for the older Silverlight phone template; this
project uses the WinRT/Store template, which is why you got `YouTubeTVWP.exe`,
`App.xbf`, `AppxManifest.xml`, etc. Those loose files *are* the contents of the
`.appx` — they only get zipped into the final `.appx` when you do a **Release**
build or run the packaging wizard.)

The Windows Phone Store was retired in 2017, so the only way to distribute today
is **sideloading**: you build a signed `.appx`, and each person who wants it
**developer-unlocks** their own Lumia 8.1 phone and installs the `.appx` with the
free **Windows Phone Application Deployment** tool. This is normal for WP8.1
hobby apps — there is no public store route anymore.

---

## 1. Build the `.appx` (on your PC, in Visual Studio 2015)

### Option A — Visual Studio (easiest)

1. Open `YouTubeTVWP.sln`.
2. On the toolbar, set **Configuration = Release** and **Platform = ARM**
   (ARM is for real phones; x86 is for the emulator).
3. **Build → Build Solution** (Ctrl+Shift+B).
4. The package is written under:
   ```
   bin\ARM\Release\AppPackages\YouTubeTVWP_1.0.0.0_ARM_Test\
   ```
   Inside that `_Test` folder you'll find:
   - `YouTubeTVWP_1.0.0.0_ARM.appx` ← **this is the file you distribute**
   - `YouTubeTVWP_1.0.0.0_ARM.cer`  (test certificate)
   - (a `.pfx` and `Add-AppDevPackage.ps1` — those are for Windows 8.1 *PC*
     sideloading; you do **not** need them for a phone.)

> If the toolbar shows **Any CPU** instead of ARM, use the dropdown to add ARM
> (Configuration Manager → Active solution platform → New → ARM). WinRT phone
> apps must build as ARM for a real device.

### Option B — Command line (if VS's "Store" menu is missing)

Open **Developer Command Prompt for VS 2015**
(Start → Visual Studio 2015 → Windows Phone → Developer Command Prompt), then:

```
cd C:\Users\john\Documents\YouTubeTVWP
msbuild YouTubeTVWP.csproj /p:Configuration=Release /p:Platform=ARM /t:Rebuild /p:GenerateAppxPackage=true
```

The `.appx` lands in the same `bin\ARM\Release\AppPackages\..._Test\` folder as
above. (If `GenerateAppxPackage` isn't recognized by your SDK version, just drop
that flag — a Release build packages by default.)

### Option C — VS "Store → Create App Packages" wizard

Right-click the project → **Store → Create App Packages…** → answer **No** (not
uploading to the Store) → choose a folder → **Create**. This emits the same
`.appx` plus the cert/scripts into an `AppPackages` folder you pick.

If the **Store** submenu is missing: sign in to VS with a Microsoft account
(top-right "Sign in" pill — any Outlook/Hotmail/Xbox account works). The Store
submenu is gated on that sign-in for WP8.1 projects.

---

## 2. What you send to other people

Send them **just the `.appx`** file:
```
YouTubeTVWP_1.0.0.0_ARM.appx
```
(Optionally also the `.cer`, but AppDeploy doesn't need it for a dev-unlocked
phone.)

---

## 3. What each recipient does to install it (on their Lumia 8.1)

Each person installing needs to do this once on a Windows PC with the WP8.1
developer tools. It's free.

### Step 1 — Developer-unlock the phone (one time)
1. Install the **Windows Phone 8.1 SDK / developer tools** (or just the
   standalone "Windows Phone Developer Registration" tool). Free from Microsoft.
2. Connect the Lumia 930 (or any WP8.1 phone) by USB. Make sure the screen is
   unlocked and the phone trusts the PC.
3. Run **Windows Phone Developer Registration** (Start menu). Sign in with a
   Microsoft account. Click **Register**. The phone is now developer-unlocked.

   - A free (consumer) Microsoft account allows **2** sideloaded apps at once.
   - A paid Dev Center account raises the limit to **10**.

### Step 2 — Install the `.appx` with AppDeploy
1. Run **Windows Phone Application Deployment 8.1** (`AppDeploy.exe`, Start menu
   → "Windows Phone Application Deployment"). It ships with the SDK.
2. **Target:** *Device* (phone plugged in).
3. Browse to the `YouTubeTVWP_1.0.0.0_ARM.appx` you sent them.
4. Click **Deploy**. Done — the "YouTube TV" app (with the FreeTube-style icon)
   appears in the phone's app list.

### Command-line alternative
From the Developer Command Prompt:
```
WinAppDeployCmd install -f "YouTubeTVWP_1.0.0.0_ARM.appx" -d Device
```

---

## 4. Troubleshooting — "No valid build configurations were found"

The **Store → Create App Packages** wizard can throw this even when the
`.sln`/`.csproj` correctly define `Release | ARM`. It's a known false-negative of
the wizard on some VS 2015 installs — the project files are fine. Work around it
in this order:

### A. Bypass the wizard — package from the command line (most reliable)
From the **Developer Command Prompt for VS 2015**:
```
cd C:\path\to\YouTubeTVWP
msbuild YouTubeTVWP.csproj /p:Configuration=Release /p:Platform=ARM /t:Rebuild /p:GenerateAppxPackage=true
```
Output:
```
bin\ARM\Release\AppPackages\YouTubeTVWP_1.0.0.0_ARM_Test\YouTubeTVWP_1.0.0.0_ARM.appx
```
That `.appx` is the distributable file. No wizard needed.

### B. Make the wizard work
1. **Extract the zip fully** to a real folder before opening. Opening the `.sln`
   while still inside the zip loads it read-only and triggers this error.
2. On the VS toolbar set the active config to **Release | ARM** *before*
   launching the wizard (Debug active sometimes breaks enumeration).
3. **Sign in to VS** with a Microsoft account (top-right pill). On WP8.1 projects
   the Store menu / packaging wizard are gated behind that sign-in.
4. Then: right-click project → **Store → Create App Packages** → **No** → Create.

### C. If msbuild produces no `AppPackages\` folder either
The **Windows Phone 8.1 packaging tooling** isn't installed (the project compiles
to `.exe` on the partial toolset, but the AppX targets are missing). Fix:
- VS 2015 installer → **Modify** → check **"Windows Phone 8.1 SDK"** /
  **"Tools for Windows Phone 8.1"** (under *Universal Windows Platform
  development* or *Windows and Web development*).
- Or install the standalone **Windows Phone SDK 8.1**.

---

## 5. Caveats (read these)

- **No Store, no `.xap`.** The WP8.1 Store is gone, and this WinRT project can
  only produce `.appx`. Sideloading via dev-unlock is the only distribution path.
- **Every recipient must dev-unlock their own phone.** A dev-unlocked phone
  accepts the VS test-signed `.appx`; a stock-locked phone will reject it. There
  is no way around this on WP8.1 today.
- **Re-signing / long-term:** VS's test cert expires after a year. If installs
  start failing after that, rebuild the `.appx` (VS regenerates a fresh cert).
- **ARM only for phones.** Build `Release | ARM`. `x86` is only for the
  emulator; an x86 `.appx` will not install on a Lumia.
- **The app itself needs internet** and relies on YouTube serving the leanback
  TV UI to the spoofed Samsung-TV User-Agent. If YouTube changes that gate, the
  in-app page may stop loading — that's a server-side risk, not a packaging one.

---

## Quick reference

```
You (build):     VS Release|ARM  →  bin\ARM\Release\AppPackages\..._Test\YouTubeTVWP_1.0.0.0_ARM.appx
You (send):      YouTubeTVWP_1.0.0.0_ARM.appx
Recipient:       dev-unlock Lumia  →  AppDeploy → Deploy .appx → app appears in list
```
