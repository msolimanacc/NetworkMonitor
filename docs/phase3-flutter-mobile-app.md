# Phase 3 Blueprint — Flutter Mobile & Tablet Control App

Location (planned): `mobile-flutter/`

An ultra-lightweight **Flutter** app targeting **Android 7+ (API 24+)**, **iOS 13+**, and **iPadOS 13+**, specifically tuned for older/low-RAM phones and tablets.

## Why Pair With Official NetBird Client

- Android and iOS allow only **one active VPN tunnel** at a time.
- iOS imposes a strict **15–50 MB RAM limit** on `NEPacketTunnelProvider` extensions, causing frequent crashes on older iPhones/iPads.
- Running the official **NetBird** app as the Always-on VPN tunnel handles WireGuard encryption over 4G/5G and routes DNS straight to the Proxmox LXC (`100.x.y.z`), while our Flutter app remains tiny (~15–25 MB APK/IPA, instant cold start, minimal battery usage).

## Screens & Adaptive Layout

- **Phone layout:** Bottom navigation bar (`Live`, `Devices`, `Rules`, `Settings`).
- **Tablet / iPad layout (`width >= 720dp`):** Persistent `NavigationRail` + split-pane live feed & quick-action drawer.

### Screens
1. **Login Screen:** Server URL (LAN or NetBird IP/domain), username, password → stores JWT + refresh token in `flutter_secure_storage` (Android Keystore / iOS Keychain).
2. **Live Feed Screen:** Connects to `/ws/events?access_token=...`, shows only the logged-in user's devices, color-coded Blocked/Allowed rows with 1-tap **Allow (15m / 1h / Forever)** or **Request Approval** (if `canSelfApprove = false`).
3. **Devices Screen:** Displays device list, online status, active override mode, and a **VPN/DNS Protection Health Card** verifying connectivity to `/api/v1/health` over NetBird.
4. **Rules & Presets Screen:** Toggle Home Service Presets (`youtube`, `whatsapp`, `netflix`, etc.), add wildcard/exact rules, and delete own rules.
5. **Settings Screen:** Account info (`canSelfApprove` indicator), NetBird setup shortcut, sign out (calls `POST /api/v1/auth/logout`).

## Performance Guidelines for Old Devices
- Use `ListView.builder` with capped in-memory feed (`max 200` items) instead of unbounded lists.
- Avoid heavy blur/backdrop filters and unnecessary animations.
- Pause WebSocket reconnect polling when app moves to background (`WidgetsBindingObserver`).
- Zero Firebase/FCM dependency required.

## Build Note for iOS / iPadOS
Building and signing iOS/iPadOS releases requires macOS + Xcode (local Mac or CI runner like GitHub Actions/Codemagic).
