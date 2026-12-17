# Architecture Overview

This document is a living template that gives agents a rapid and comprehensive
understanding of the codebase architecture, enabling efficient navigation and
effective contribution from day one. **Update this document as the codebase
evolves.**

---

## 0. FROZEN CODE — DO NOT MODIFY WITHOUT EXPLICIT USER REQUEST

> **User directive (2026-12-17): "the patch works now, NEVER touch this part of
> the code again".**

The **SUOTA patch flow** is verified working end-to-end on a real Pokémon GO+
with a Pixel 10 Pro XL (Android 17 beta) and a Redmi Note 7 (Android 12).
Do not modify it. This includes:

- `SuotaGoPlus/Platforms/Android/Services/SuotaManager.cs` — the whole patch
  state machine (`RunSuota`, `StepOne`, `StepTwo`, `BeginPatch`,
  `OnCharacteristicNotify`), including the 8-second Enable-SUOTA write window
  and the keep-bond-after-patch behavior.
- The shared infrastructure the patch depends on:
  - `BleManager.ConnectDevice` / `WriteCharacteristic` / `ResolveCharacteristic`
    / `ReconnectForFreshDiscovery` (connect fallbacks, 4s bootloader settle in
    `StepOne`, disconnect+reconnect on empty discovery).
  - `MiniPrism/PrismShim.cs` DI container — **true singletons are required**
    (a regression here previously created 4+ `BleManager` instances and broke
    the patch).
  - The `ConcurrentDictionary` device/characteristic caches in `BleManager`.

**If a change to any shared file is unavoidable, re-validate a full patch on a
real Pokémon GO+ before considering it done.** Document any exception here.

**Boundary clarification (2026-12-17):** the frozen zone is the patch *logic*
(`SuotaManager`) and the shared BLE/DI infrastructure. The flashing *page UI*
(`Suota/SuotaView.xaml(.cs)`, `Suota/SuotaViewModel.cs`) is **not** frozen —
it was adjusted per user request the same day (auto-close 2.5s after a
successful flash + a manual "Close" button) because the log panel trapped the
user on that page. UI-only changes there do not require patch re-validation.

---

## 1. Project Structure

```
[Repo Root]/
├── SuotaGoPlus/                  # .NET MAUI Android app (net11.0-android, API 37)
│   ├── App.xaml.cs               # DI registrations (MiniContainer) + startup navigation
│   ├── MauiProgram.cs            # MAUI host builder
│   ├── MainPage.xaml(.cs)        # Tab bar (PATCH DEVICE / KEY EXTRACTOR) + view host + log panel
│   ├── Constants.cs              # All UUIDs, SUOTA/SPOTA commands, SPI settings, timings
│   ├── PrismEvents.cs            # Event aggregator event definitions
│   ├── Helper.cs                 # Byte/guid conversion helpers
│   ├── Connect/                  # PATCH DEVICE tab (view + view model)
│   │   ├── ConnectView.xaml(.cs)
│   │   └── ConnectViewModel.cs   # Lists bonded Go+, firmware files, starts the patch
│   ├── DeviceInfo/               # KEY EXTRACTOR tab (view + view model)
│   │   ├── DeviceInfoView.xaml(.cs)
│   │   └── DeviceInfoViewModel.cs# Scan, Get Device Info (keys), Save, Restore PGP
│   ├── Suota/                    # Flashing progress page (shown during a patch)
│   │   ├── SuotaView.xaml(.cs)   # Progress bar + status + live log panel
│   │   └── SuotaViewModel.cs
│   ├── Logs/                     # LogsView: shared live log panel (all pages)
│   ├── MiniPrism/                # Prism-compatible shim (DI, events, navigation)
│   │   └── PrismShim.cs          # MiniContainer (singletons!), EventAggregator, DebugLogger
│   ├── Model/                    # GoPlus, Progress, PatchFile, CharacteristicUpdate, Permissions
│   ├── Enum/                     # AppState, ErrorState
│   ├── Converter/                # MAUI value converters
│   ├── Service/                  # Manager interfaces (IBleManager, ISuotaManager, ...)
│   └── Platforms/Android/        # Android-only services
│       ├── MainActivity.cs, MainApplication.cs
│       ├── ServiceEvents.cs
│       └── Services/
│           ├── BleManager.cs     # BLE connect/scan/read/write/notify + bond handling (FROZEN shared infra)
│           ├── SuotaManager.cs   # SUOTA patch state machine (FROZEN)
│           ├── ExtractorManager.cs# Key extraction + restore orchestration
│           ├── FileManager.cs    # Firmware image loading, block/chunk splitting
│           ├── StateManager.cs   # App-wide state (Idle/Scanning/Suota/...)
│           ├── NotifyManager.cs  # Toasts/dialogs
│           └── BondReceiver.cs   # Broadcast receiver for bond state changes
├── patch.img                     # Key-extractor firmware patch flashed onto the Go+
├── README.md                     # User-facing documentation
└── ARCHITECTURE.md               # This document
```

## 2. High-Level System Diagram

```
[User] <--> [MAUI Android App] <--> [Bluetooth LE (Plugin.BLE 3.1.0)] <--> [Pokémon GO Plus (Dialog DA14580)]
      |                                  |
      |                                  +--> bond keys stored in Android BT stack
      |                                  +--> bond keys stored in Go+ NVRAM
      |
      +--> [Pokémon GO app] (only used once, to create the initial bond)
      |
      +--> [Local files] Android/data/com.coderjesus.suota_pgp/files/SuotaPgp/
             ├── patch.img (firmware to flash)
             └── extracted keys (JSON, secrets - never committed)
```

Three flows share one BLE manager:

1. **PATCH DEVICE** (FROZEN): bonded Go+ in original firmware → SUOTA patch with
   `patch.img` → Go+ reboots into the key-extractor firmware. Bond is kept.
2. **KEY EXTRACTOR**: scan for the patched Go+ ("PGP Key Extractor") → connect →
   read Device Key + Blob characteristics (unencrypted reads) → save JSON locally.
   Optional **Restore PGP** writes the restore characteristic to return the Go+
   to its original firmware.
3. **Logs**: every manager logs through `DebugLogger` → logcat tag `SUOTA_APP`
   + the in-app log panel (shared static collection, visible on all pages
   including the flashing page).

## 3. Core Components

### 3.1. Mobile App (the only application)

- **Name:** Suota-Go-Plus-Modern (MAUI port), package `com.coderjesus.suota_pgp`
- **Description:** Android app that patches a real Pokémon GO+ with a
  key-extractor firmware, dumps its Device Key + Blob, and can restore the
  original firmware. Two tabs (PATCH DEVICE / KEY EXTRACTOR) plus a flashing
  progress page and a global live log panel.
- **Technologies:** .NET MAUI (`net11.0-android`, target API 37, min API 26),
  Plugin.BLE 3.1.0, a minimal Prism-compatible shim (`MiniPrism/PrismShim.cs`)
  replacing the EOL Prism.Forms packages.
- **Deployment:** signed APK (`dotnet publish -c Release -f net11.0-android
  -r android-arm64`), distributed via GitHub Releases, sideloaded with `adb install`.

### 3.2. Managers (Android services, all singletons via MiniContainer)

| Component | Responsibility | Notes |
|---|---|---|
| `BleManager` | Scan, connect (direct → known-device → autoConnect fallbacks), read/write/notify, bond create/remove, GATT discovery recovery | Shared by all flows — **FROZEN shared infra** |
| `SuotaManager` | SUOTA patch state machine (enable SUOTA → rescan → mem type → GPIO → blocks → CRC → image end) | **FROZEN** |
| `ExtractorManager` | Key extraction (read Device Key/Blob) and restore orchestration | Active development area |
| `FileManager` | Loads `patch.img`, splits into 240-byte blocks / 20-byte chunks | Used by the patch flow |
| `StateManager` | App-wide state machine (Idle, Scanning, Suota, ...) | Single shared instance required |
| `NotifyManager` | Toasts and dialogs | |
| `DebugLogger` (in shim) | Every log line → logcat `SUOTA_APP` + `LogReceived` event for the UI panel | Timestamps included |

### 3.3. MiniPrism shim (`MiniPrism/PrismShim.cs`)

A minimal Prism-compatible layer: `MiniContainer` (DI), `EventAggregator`,
`DebugLogger`, navigation helpers. **Critical invariant:** `RegisterSingleton`
must return the *same* instance on every resolve. A past regression (no caching)
created 4+ `BleManager` instances subscribed to the same adapter events and
broke the patch flow — visible as quadrupled log lines.

## 4. Data Stores

No database. Persistent data lives in files and in Bluetooth bond storage:

### 4.1. App-specific external files
- **Type:** Android app-specific external storage
  (`Android/data/com.coderjesus.suota_pgp/files/SuotaPgp/`)
- **Purpose:** firmware images (`patch.img`) and extracted key JSON files.
- **Security:** extracted keys are **secrets** — local only, never committed,
  never included in releases.

### 4.2. Bluetooth bond storage
- **Type:** Android BT stack bond database + Go+ NVRAM
- **Purpose:** LE bond keys let the patched Go+ resolve the phone's resolvable
  private address (RPA) and accept connections — required on newer Android.
- **Invariant:** the patch flow **keeps** the bond after flashing (do not
  re-introduce `RemoveBond` after a patch).

## 5. External Integrations / APIs

| Service | Purpose | Integration Method |
|---|---|---|
| Pokémon GO Plus (Dialog DA14580) | The target device: SUOTA patching, key extraction, restore | Bluetooth LE (GATT) via Plugin.BLE |
| Pokémon GO app | Creates the initial bond with the Go+ (one-time setup) | External app, manual |
| GitHub Releases | APK + `patch.img` distribution | `gh release create` |

## 6. Deployment & Infrastructure

- **Cloud provider:** none — on-device app + local tooling.
- **Build:** `dotnet publish -c Release -f net11.0-android -r android-arm64`
  with a local keystore; SDK/JDK under `/home/omlet/tools`.
- **CI/CD:** none (manual builds + GitHub Releases).
- **Monitoring & logging:** logcat tag `SUOTA_APP` (`adb logcat SUOTA_APP:I *:S`)
  + the in-app live log panel (timestamped, shared across pages).

## 7. Security Considerations

- **Authentication:** LE bond with the Go+ (created via Pokémon GO, or in-app
  `createBond(TRANSPORT_LE)`); extractor characteristics themselves are
  unencrypted reads (`PERM(RD, ENABLE)`).
- **Authorization:** Android runtime permissions (Bluetooth scan/connect, nearby
  devices) declared in the manifest and checked before SUOTA.
- **Data encryption:** extracted Device Key/Blob are device secrets — stored
  only in app-private external files; **never commit them** (the companion
  ESP32 repo keeps its `main/secrets.c` gitignored for the same reason).
- **Key practices:** verify APK signature before install; releases contain only
  the APK + `patch.img`, never key material.

## 8. Development & Testing Environment

- **Local setup:** see README (build commands, keystore path, adb install).
- **Testing frameworks:** none automated — manual testing on real hardware.
- **Test matrix (mandatory for BLE/patch changes):**
  - Pixel 10 Pro XL, Android 17 beta (Broadcom stack — the difficult case)
  - Redmi Note 7, Android 12 (reference case)
  - Real Pokémon GO+ (MAC `98:B6:E9:12:39:D2`)
- **Debugging:** WiFi adb, logcat `SUOTA_APP`, in-app log panel, uiautomator
  dumps for UI coordinates.

## 9. Future Considerations / Roadmap

- Key extraction reliability on Android 17 (RPA/LE-privacy behavior on the
  Pixel/Broadcom stack) — active work area; the kept bond is the current
  hypothesis being validated.
- Keep the frozen patch flow untouched; route any needed change through
  explicit user approval + full re-validation (see section 0).
- Companion project (separate repo): ESP32-S3 Pokémon GO+ emulator firmware
  (`esp32s3-go-plus-emulator`), which consumes the extracted keys.

## 10. Project Identification

- **Project Name:** Suota-Go-Plus-Modern (MAUI port)
- **Repository URL:** https://github.com/omlet05/Suota-Go-Plus-Modern
  (upstream: https://github.com/jackspence7/Suota-Go-Plus-Modern,
  original: https://github.com/Jesus805/Suota-Go-Plus)
- **Primary Contact/Team:** omlet05
- **Date of Last Update:** 2026-12-17

## 11. Glossary / Acronyms

- **SUOTA:** Software Update Over The Air — Dialog's firmware update protocol.
- **SPOTA:** The GATT service (`0000fef5-...`) exposed by the DA14580 SUOTA bootloader.
- **DA14580:** Dialog (Renesas) BLE SoC inside the Pokémon GO+.
- **GO+ / PGP:** Pokémon GO Plus.
- **GATT:** Generic Attribute Profile — BLE service/characteristic model.
- **Bond:** persisted LE pairing; keys stored on both phone and device.
- **RPA:** Resolvable Private Address — LE privacy feature; the phone rotates
  its address, and only a bonded peripheral holding the IRK can resolve it.
- **IRK:** Identity Resolving Key — exchanged at bonding, used to resolve RPAs.
- **Device Key / Blob:** the two secrets extracted from the Go+ OTP memory
  (16-byte device key, 256-byte blob) needed by the emulator.
- **OTP:** One-Time Programmable memory on the DA14580 where the keys live.
- **MAUI:** .NET Multi-platform App UI — the app framework.
- **Plugin.BLE:** the BLE library used for all GATT operations.
- **MiniContainer / MiniPrism:** the in-repo DI/event/navigation shim.
