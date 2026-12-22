# Suota Go Plus — Modern (.NET MAUI, Android 17 / API 37)

Updated fork of the original [Suota-Go-Plus](https://github.com/Jesus805/Suota-Go-Plus) by **Jesus805**,
itself based on the reverse engineering of the Pokémon GO Plus by [tinyhack](https://tinyhack.com/2018/11/21/reverse-engineering-pokemon-go-plus/).

This fork is a **full migration to .NET MAUI (`net11.0-android`)** so it builds and runs on
modern Android, including **Android 17 (API level 37)**: `targetSdkVersion=37`, `compileSdk=37`.

## What this app does
Android app that performs SUOTA (Software Update Over The Air) on Pokémon GO Plus devices
(Dialog Semiconductor DA14580):
1. Patch the Pokémon GO Plus firmware
2. Extract device keys (Device Key and Blob)
3. Restore the original firmware

These extracted keys are what you put in `main/secrets.c` of the
[ESP32-S3 Pokémon GO Plus emulator](https://github.com/omlet05/esp32s3-go-plus-emulator).

## What changed vs the Xamarin original
- Xamarin.Forms + Prism.Forms (EOL) → **.NET MAUI single project** with a tiny built-in
  `Prism.*` compatibility shim (`SuotaGoPlus/MiniPrism/PrismShim.cs`), so the original
  view models / services compile unchanged.
- `Plugin.BLE` 3.1 (MAUI-compatible), `Plugin.Permissions` → `Microsoft.Maui.Essentials` Permissions.
- **Android 12+ (API 31+) BLE**: `BLUETOOTH_SCAN` with `neverForLocation` + `BLUETOOTH_CONNECT`;
  legacy `BLUETOOTH`/`BLUETOOTH_ADMIN`/location permissions kept with `maxSdkVersion` caps.
- **Storage**: files moved from the legacy external-storage root to the app-specific
  external dir (no storage permission needed on API 33+):
  `Android/data/com.coderjesus.suota_pgp/files/SuotaPgp/`
  — put your `.img` firmware files there (e.g. via USB) and the extracted keys JSON is saved there too.
- `POST_NOTIFICATIONS` declared; target/min SDK: min API 26, **target API 37 (Android 17)**.

## Build
```bash
# requires .NET 11 SDK + maui-android workload + JDK 21
dotnet workload install maui-android
dotnet publish SuotaGoPlus -c Release -f net11.0-android \
  -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=<keystore> \
  -p:AndroidSigningStorePass=<pass> -p:AndroidSigningKeyAlias=<alias> -p:AndroidSigningKeyPass=<pass>
# APK: SuotaGoPlus/bin/Release/net11.0-android/publish/com.coderjesus.suota_pgp-Signed.apk
```
Signed release APKs are attached to the [GitHub releases](https://github.com/omlet05/Suota-Go-Plus-Modern/releases).

### Install on Android 17 (API 37)
- Use **adb over WiFi** (much more reliable than USB): on the phone enable *Wireless debugging*, then `adb pair <ip:port> <code>` and `adb connect <ip:port>`.
- Install from `/data/local/tmp` (on API 37 `pm install` from `/sdcard` is blocked by FUSE):
  `adb push com.coderjesus.suota_pgp-Signed.apk /data/local/tmp/ && adb shell pm install -r /data/local/tmp/com.coderjesus.suota_pgp-Signed.apk`
- If the security scan disables the app right after install (sideloaded BLE apps can be flagged HARMFUL): `adb shell pm enable com.coderjesus.suota_pgp`
- Put `patch.img` in `Android/data/com.coderjesus.suota_pgp/files/SuotaPgp/` on the phone (no storage permission needed on API 33+).

## Usage notes
- **Patch (SUOTA)**: pair the Go+ in Pokemon GO first, then PATCH DEVICE tab -> select the bonded Go+ -> Start Patch (uses `patch.img` from `Android/data/com.coderjesus.suota_pgp/files/SuotaPgp/`). The app unpairs the Go+ when the patch completes.
- **Key extraction**: the patched Go+ advertises as "PGP Key Extractor". KEY EXTRACTOR tab -> Scan -> select it -> Get Device Info -> Save. The extractor characteristics are **unencrypted** (`PERM(RD, ENABLE)`), so **no pairing/bond is needed** - the app reads the keys directly over an unbonded connection.
- **Android 17 beta (Pixel 10 Pro XL / Broadcom controller)**: the patched Go+ does not accept LE connections from this phone (the stack initiates with a random RPA address and the controller firmware watchdog-crashes ~10s after each connect attempt). On such devices, do the **key extraction on an older Android phone** (verified working on a Redmi Note 7 / Android 12). The SUOTA patch itself works on both.
- If the Bluetooth stack restarts while pairing/connecting (you'll see "bluetooth turned off/on"), just retry - the app re-issues the operation automatically.

## Credits & thanks
- **[Jesus805](https://github.com/Jesus805)** — original Suota-Go-Plus app (SUOTA patch, key extraction, restore) and the DA14580 extractor firmware in `Firmware/`.
- **[jackspence7](https://github.com/jackspence7)** — Suota-Go-Plus-Modern (timing fixes for newer Android).
- **[tinyhack](https://tinyhack.com/2018/11/21/reverse-engineering-pokemon-go-plus/)** — original Pokémon GO Plus reverse engineering.
- **[omlet05](https://github.com/omlet05)** — this fork: .NET MAUI migration, Android 17 (API 37) support, in-app log panel, robustness fixes.

## AI assistance & testing
This fork was developed **with AI assistance (Mistral Vibe)**. It was tested end-to-end on **two phones** — a **Google Pixel 10 Pro XL (Android 17 beta)** and a **Redmi Note 7 (Android 12)** — and with a **real Pokémon GO Plus** device: SUOTA patch (patch.img), Device Key + Blob extraction, and firmware restore were all verified working on real hardware.

## Support

If you'd like to support this project:

[![ko-fi](https://www.ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/omlet05)
