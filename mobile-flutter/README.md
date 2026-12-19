# NetworkMonitor Mobile & Tablet App (`mobile-flutter/`)

Ultra-lightweight **Flutter** control app targeting **Android 7.0+ (API 24+)**, **iOS 13+**, and **iPadOS 13+**, tuned for low-RAM and older phones/tablets.

- **Zero Firebase / FCM dependency**
- **Adaptive Layout**: `BottomNavigationBar` on phones (`<720dp`), persistent `NavigationRail` + split-pane live feed & quick-action drawer on tablets/iPads (`>=720dp`)
- **Memory Cap**: `ListView.builder` over a hard **200-item** in-memory live feed
- **Battery Friendly**: `WidgetsBindingObserver` pauses WebSocket reconnect polling when backgrounded

---

## Pairing With the Official NetBird App (Always-on VPN)

Android and iOS allow only **one active VPN tunnel** at a time, and iOS caps `NEPacketTunnelProvider` extensions at **15–50 MB RAM**. Running the official **NetBird** client as the WireGuard VPN tunnel routes DNS cleanly to your NetworkMonitor server while keeping this Flutter app tiny and fast:

1. Install the official **NetBird** app from Google Play or the Apple App Store.
2. Sign in to your NetBird management URL and confirm the device receives a `100.x.y.z` IP.
3. Configure your NetBird DNS nameserver to point at the NetworkMonitor server IP on UDP port `53`.
4. **Android 7+:** Open `Settings -> Network & internet -> VPN -> NetBird` and enable **Always-on VPN** (and **Block connections without VPN** if desired).
5. **iOS / iPadOS 13+:** Open `Settings -> VPN -> NetBird` and enable **Connect On Demand** (or deploy an MDM Always-on VPN profile).
6. Open **NetworkMonitor**, enter your server URL (LAN or NetBird IP/domain), sign in, and verify the **VPN / DNS Protection Health** card on the **Devices** tab turns green.

---

## Project Structure

- `lib/models/api_models.dart` — Typed camelCase DTOs matching `docs/api-contract.md`
- `lib/services/token_storage.dart` — `TokenStorage` interface, `SecureTokenStorage` (Android Keystore / iOS Keychain + `SharedPreferences`), and `InMemoryTokenStorage`
- `lib/services/api_client.dart` — Full `/api/v1/*` REST client with single-flight JWT refresh retry on `401` and explicit `201` / `202` / `403` handling for `POST /api/v1/rules`
- `lib/services/realtime_service.dart` — `/ws/events` WebSocket client with `Authorization: Bearer` header auth, exponential backoff + jitter, and `pause()` / `resume()` hooks
- `lib/state/app_controller.dart` — `ChangeNotifier` managing auth, capped 200-item feed, devices, rules, presets, and `/api/v1/health`
- `lib/screens/` — `LoginScreen`, `HomeShell`, `LiveFeedScreen`, `DevicesScreen`, `RulesScreen`, `SettingsScreen`
- `lib/theme/noc_theme.dart` — Lightweight Material 3 dark NOC theme (no blur/backdrop filters)

---

## Building for Android (APK / AAB)

### Prerequisites
- Flutter stable SDK (`ghcr.io/cirruslabs/flutter:stable` works with zero host setup)
- Android `minSdk = 24` (Android 7.0+) configured in `android/app/build.gradle(.kts)`
- Release builds enforce HTTPS/WSS via `android/app/src/main/res/xml/network_security_config.xml` (`cleartextTrafficPermitted="false"`); debug builds override this in `android/app/src/debug/res/xml/network_security_config.xml`
- Release signing reads `android/key.properties` or `NETMON_KEYSTORE_*` environment variables (never falls back to the debug keystore)

### Commands (local Flutter or Docker)

```bash
flutter pub get
flutter analyze
flutter test --reporter expanded

# Release APK (sideload / direct install)
flutter build apk --release

# Split-per-ABI APKs for smallest download size on older phones
flutter build apk --release --split-per-abi

# Release App Bundle (Google Play)
flutter build appbundle --release
```

Using Docker:

```bash
docker run --rm \
  -v "$(pwd)":/work \
  -v netmon_pub_cache:/root/.pub-cache \
  -w /work \
  ghcr.io/cirruslabs/flutter:stable \
  bash -c "flutter pub get && flutter analyze && flutter test --reporter expanded && flutter build apk --release"
```

Artifacts are written to:
- `build/app/outputs/flutter-apk/app-release.apk`
- `build/app/outputs/bundle/release/app-release.aab`

---

## Building for iOS / iPadOS (macOS + Xcode or CI)

iOS and iPadOS builds and code signing require **macOS + Xcode** (either a local Mac or a CI runner such as GitHub Actions `macos-latest` or Codemagic).

Platform settings already configured:
- Deployment target: **iOS 13.0** (`ios/Runner.xcodeproj/project.pbxproj` / `ios/Podfile`)
- Local LAN networking: `NSAppTransportSecurity -> NSAllowsLocalNetworking = true` in `ios/Runner/Info.plist` (note: Apple excludes CGNAT `100.64.0.0/10` from `NSAllowsLocalNetworking`, so NetBird remote deployments should use HTTPS/WSS with a trusted certificate)
- Full iPad orientations in `UISupportedInterfaceOrientations~ipad`

### On macOS

```bash
flutter pub get
flutter test
flutter build ipa --release
```

Then open `ios/Runner.xcworkspace` in Xcode to assign your Apple Developer Team & Provisioning Profile, or configure automatic signing in CI (e.g., Codemagic / GitHub Actions with App Store Connect API key).

### Unsigned Simulator / CI Smoke Check (macOS)

```bash
flutter build ios --release --no-codesign
```
