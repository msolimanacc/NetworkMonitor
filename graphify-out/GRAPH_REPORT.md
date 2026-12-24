# Graph Report - NetworkMonitor  (2026-12-24)

## Corpus Check
- 302 files · ~395,742 words
- Verdict: corpus is large enough that graph structure adds value.
- Unclassified: 94 file(s) not represented in the graph (top: .csv 38, .xml 12, (none) 10)
- WARNING: 94 of 396 files seen (24%) have no supported extractor and are missing from this graph entirely. It may look complete while representing only part of the codebase.

## Summary
- 3996 nodes · 8775 edges · 184 communities (124 shown, 60 thin omitted)
- Extraction: 95% EXTRACTED · 5% INFERRED · 0% AMBIGUOUS · INFERRED: 433 edges (avg confidence: 0.86)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- Impeccable Live Browser Panel
- ASP.NET Admin Controllers
- Server Startup & Integration Tests
- Flutter API DTO Models
- Impeccable Variant Session Manager
- Design System Generator Core
- UI Search BM25 Engine
- Server Devices & Setup Keys
- UI/UX Skill Quality Tests
- UI Catalog Data Validation
- DNS Packet Codec & Resolver
- Flutter App State Controller
- EF Core DbContext & Logging
- Rust Firewall Drivers (Linux/macOS)
- Design System HTML Preview
- Impeccable Live SSE Controls
- Design System Reasoning Engine
- Impeccable Floating Bar UI
- Modern Screenshot Capture Utility
- UI/UX Domain Search & Taxonomy
- DNS Policy Evaluator & Cache
- Impeccable Page Chat & Voice
- Rust Daemon Local IPC
- Server Container Publish Workflow
- UI Design Skills & Rules Docs
- Impeccable Playbooks & Routing Docs
- Design System Color Mode Tests
- Flutter WebSocket Realtime Service
- Flutter HTTP API Client
- Rust WebSocket Client
- Impeccable Inline Element Editing
- Server DNS Rules & Enums
- Design Token CSS Export Tests
- Server Users & JWT Auth
- Rust Credential & Config Storage
- Rust UI App State & Feed
- Impeccable Pending Edit Toasts
- Rust API Client Endpoints
- UI Stack Freshness Tests
- Rust Shared Wire Models
- Flutter Live Feed & Devices UI
- DNS Gatekeeper Hosted Service
- Rust Desktop App (egui)
- Rust Daemon Service Tests
- UI Domain & Alias Tests
- Server WebSocket Event Hub
- Rust Headless CLI Commands
- Flutter Controller & API Tests
- Flutter Security & Lifecycle Tests
- Docker Compose Environment Config
- Impeccable Global Bar & Polling
- NetBird Peer Sync Service
- Rust System Tray Integration
- Flutter Secure Token Storage
- .NET Solution & Project Files
- Rust Daemon Core Service
- Design System ASCII & Markdown
- Rust HTTP API Helpers
- Rust Windows WFP Firewall Driver
- Rust UI Event & DTO Types
- Flutter Package Manifest
- Flutter Rules & Settings Screens
- GitHub Workflow Job Steps
- Deterministic App Icon Generator
- Impeccable Svelte Component Mount
- Impeccable Live DOM Helpers
- Impeccable Live Session Storage
- Chinese Script Typography Tests
- Flutter iOS Runner & Delegate
- Platform Architecture & ADR 0002
- API Contract & ADR 0003 Docs
- Flutter Login Screen
- Flutter App Entrypoint & Lifecycle
- Flutter Home Shell Navigation
- Impeccable Agent Target Claims
- Impeccable Annotation Overlay
- Flutter iOS AppIcon Assets
- Rust Desktop UI Binary Main
- UI Catalog Refresh Tests
- Docker Compose Caddy & App
- Impeccable Accept Cleanup Flow
- UI Search CLI Option Tests
- Docker Compose NetBird Service
- GitHub Funding Configuration
- GitHub CI Cross-Platform Jobs
- Flutter NOC Theme Palette
- Linux Hicolor Icon & SVG Assets
- Impeccable Visitor Modes & Delight
- Design System Palette Selection
- Docker Compose Server Dependencies
- PostgreSQL Database Schema Docs
- CLI & Server Agent Guides
- GitHub Release Trigger Inputs
- Flutter Linter Analysis Options
- Rust Agent & Desktop Client Docs
- Docs Index & ADR 0001 Overview
- Flutter Stateful Widget Pairs
- Rust Heartbeat & Traffic API
- Impeccable Live Mode Docs
- Client Release & macOS Build
- Rust Enrollment & OS Enums
- Impeccable Init & DESIGN.md Docs
- Docker Compose Volumes
- Impeccable Harden & Onboarding Docs
- GitHub Release Job Permissions
- Unix Client Install Script
- Impeccable Doctor & Hooks Docs
- Impeccable Comp & Region Map Docs
- Impeccable Detect Ignore Rules
- Design Reasoning Threshold Tests
- Docker Compose Healthchecks
- Docker Compose Postgres Service
- Deployment & Caddy TLS Guide
- Build & Packaging Pipeline Docs
- Flutter Android Mipmap Icons
- Impeccable iOS & Layout Docs
- Impeccable Visual Build Docs
- Impeccable Operate Mode Docs
- Catalog Line-Ending Tests
- Design Token CLI Tests
- Razor View: Rules Index
- Razor View: Device Details
- Rust UI Navigation Tabs
- Stack Flag CLI Tests
- RTL Search CLI Tests
- Homebrew CLI Formula
- Linux AppImage Build Script
- Impeccable Overdrive Mode Docs
- UI Fixture Validation Tests
- Razor View: Logs Index
- Razor View: Setup Keys Index
- Flutter iOS LaunchImage Placeholders
- Windows Service Install Script
- Rust Workspace Crates
- Impeccable Distill Guide
- Impeccable Shape Brief Guide
- Flutter Android MainActivity
- Razor View: Approval Requests
- Razor View: Users Index
- Razor View: Devices Index
- Packaging Build-All Orchestrator
- Linux DEB Package Builder
- Linux RPM Package Builder
- Linux Tarball Package Builder
- macOS PF Anchor Setup Script
- Windows Client Build Script
- Impeccable Engine Checksums
- Razor View: Settings Index
- Graphify Project Rules
- APT/RPM Repository Generator
- Linux CLI Post-Install Script
- Linux Desktop Post-Install Script
- Razor View: Dashboard Index

## God Nodes (most connected - your core abstractions)
1. `search()` - 78 edges
2. `AppDbContext` - 63 edges
3. `DesignSystemGenerator` - 60 edges
4. `Guid` - 51 edges
5. `Device` - 40 edges
6. `connectSSE()` - 38 edges
7. `search_stack()` - 36 edges
8. `generate_design_system()` - 35 edges
9. `DnsGatekeeperHostedService` - 35 edges
10. `setLiveState()` - 34 edges

## Surprising Connections (you probably didn't know these)
- `CLI & Daemon Local Security Controls (File ACLs, IPC Auth, HTTPS Enforcement)` --semantically_similar_to--> `Daemon Local IPC (Unix Socket / Windows TCP Fallback Note)`  [AMBIGUOUS] [semantically similar]
  docs/cli-server-guide.md → agent-rust/README.md
- `Adaptive Mobile/Tablet Screens & Old-Device Performance Guidelines` --semantically_similar_to--> `Flutter Control App Modules (ApiClient, RealtimeService, TokenStorage, AppController)`  [AMBIGUOUS] [semantically similar]
  docs/phase3-flutter-mobile-app.md → mobile-flutter/README.md
- `8-Tier Precedence Summary (README variant: DoH Canary Tier 6)` --semantically_similar_to--> `8-Tier Hierarchical Policy Precedence Engine`  [AMBIGUOUS] [semantically similar]
  README.md → docs/adr/0002-policy-precedence-and-dns-gatekeeper.md
- `Home & Server Service Presets (ADR 0002)` --semantically_similar_to--> `Built-in Service Presets`  [INFERRED] [semantically similar]
  docs/adr/0002-policy-precedence-and-dns-gatekeeper.md → README.md
- `Rust 4-Crate Desktop & Server Agent Architecture` --implements--> `Rust Agent & CLI Workspace README`  [INFERRED]
  docs/adr/0001-tech-stack-and-architecture.md → agent-rust/README.md

## Import Cycles
- 2-file cycle: `agent-rust/crates/netmon-core/src/config.rs -> agent-rust/crates/netmon-core/src/lib.rs -> agent-rust/crates/netmon-core/src/config.rs`
- 2-file cycle: `agent-rust/crates/netmon-core/src/lib.rs -> agent-rust/crates/netmon-core/src/ws.rs -> agent-rust/crates/netmon-core/src/lib.rs`
- 2-file cycle: `agent-rust/crates/netmon-core/src/ipc.rs -> agent-rust/crates/netmon-core/src/lib.rs -> agent-rust/crates/netmon-core/src/ipc.rs`
- 2-file cycle: `agent-rust/crates/netmon-daemon/src/lib.rs -> agent-rust/crates/netmon-daemon/src/service.rs -> agent-rust/crates/netmon-daemon/src/lib.rs`

## Hyperedges (group relationships)
- **Three-Phase NetworkMonitor Platform over REST/WebSocket** — readme_phase1_server, readme_phase2_rust_suite, readme_phase3_flutter_app, docs_api_contract_doc [EXTRACTED 1.00]
- **Default-Deny DNS Gatekeeper Evaluation Pipeline** — docs_adr_0002_policy_precedence_and_dns_gatekeeper_8tier_precedence, docs_adr_0002_policy_precedence_and_dns_gatekeeper_doh_canary_blocking, docs_adr_0002_policy_precedence_and_dns_gatekeeper_blocked_response_ttl, docs_adr_0002_policy_precedence_and_dns_gatekeeper_upstream_doh_resolver [EXTRACTED 1.00]
- **Cross-Platform Anti-Bypass Firewall Enforcement (Linux nftables, Windows WFP, macOS pf)** — agent_rust_readme_netmon_daemon, docs_phase2_rust_desktop_agent_antibypass_firewall, docs_cli_server_guide_firewall_rollback, docs_cli_server_guide_macos_pf_anchor, docs_cli_server_guide_windows_service_scripts [EXTRACTED 1.00]
- **Impeccable Native Platform Adaptation & Audit System** — agents_skills_impeccable_skill_doc, agents_skills_impeccable_reference_adapt_native_doc, agents_skills_impeccable_reference_audit_native_doc, agents_skills_impeccable_reference_android_doc [EXTRACTED 1.00]
- **Impeccable Design Critique & Quality Floor** — agents_skills_impeccable_reference_critique_doc, agents_skills_impeccable_reference_critique_rubric_doc, agents_skills_impeccable_reference_craft_floor_doc, agents_skills_impeccable_skill_doc [EXTRACTED 1.00]
- **Impeccable Degraded Inline Fallback Agent Roles** — agents_skills_impeccable_reference_degraded_asset_producer_doc, agents_skills_impeccable_reference_degraded_documenter_doc, agents_skills_impeccable_reference_degraded_finish_reviewer_doc, agents_skills_impeccable_reference_degraded_manual_edit_applier_doc, agents_skills_impeccable_reference_degraded_motion_reviewer_doc [INFERRED 0.95]
- **Impeccable Live Mode Interactive Variant Workflow** — agents_skills_impeccable_reference_live_doc, agents_skills_impeccable_reference_live_setup_doc, agents_skills_impeccable_reference_generate_doc [EXTRACTED 1.00]
- **Impeccable New Visual Work & Visitor Mode Pipeline** — agents_skills_impeccable_reference_new_work_doc, agents_skills_impeccable_reference_new_work_world_doc, agents_skills_impeccable_reference_new_work_comp_doc, agents_skills_impeccable_reference_mode_operate_doc, agents_skills_impeccable_reference_mode_persuade_doc, agents_skills_impeccable_reference_mode_read_doc [EXTRACTED 1.00]
- **Impeccable Project Context, Design System & Maintenance Tools** — agents_skills_impeccable_reference_init_doc, agents_skills_impeccable_reference_document_doc, agents_skills_impeccable_reference_doctor_doc, agents_skills_impeccable_reference_hooks_doc, agents_skills_impeccable_reference_extract_doc [INFERRED 0.85]
- **Impeccable Comp-to-Plate Asset Pipeline** — agents_skills_impeccable_reference_visualize_three_comps, agents_skills_impeccable_reference_visualize_approval_gate, agents_skills_impeccable_reference_region_map_comp_spec, agents_skills_impeccable_reference_visualize_plates_provenance [EXTRACTED 1.00]
- **Impeccable Refinement-to-Polish Handoff Workflow** — agents_skills_impeccable_reference_optimize_doc, agents_skills_impeccable_reference_quieter_doc, agents_skills_impeccable_reference_typeset_doc, agents_skills_impeccable_reference_polish_doc [EXTRACTED 1.00]
- **Cross-Skill Accessibility and Quality Review Standards** — agents_skills_ui_ux_pro_max_references_quick_reference_a11y_touch, agents_skills_ui_ux_pro_max_references_pro_rules_pre_delivery_checklist, agents_skills_web_design_guidelines_references_command_a11y_focus_forms, agents_skills_impeccable_reference_polish_triage_order [INFERRED 0.85]
- **Android Mipmap Launcher Icon Density Bucket Set (Default Flutter Logo)** — mobile_flutter_android_app_src_main_res_mipmap_mdpi_ic_launcher_icon, mobile_flutter_android_app_src_main_res_mipmap_hdpi_ic_launcher_icon, mobile_flutter_android_app_src_main_res_mipmap_xhdpi_ic_launcher_icon, mobile_flutter_android_app_src_main_res_mipmap_xxhdpi_ic_launcher_icon, mobile_flutter_android_app_src_main_res_mipmap_xxxhdpi_ic_launcher_icon [INFERRED 0.95]
- **iOS Notification, Settings, and Spotlight Icon Variants (20pt, 29pt, 40pt)** — mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_3x_icon [INFERRED 0.95]
- **iOS Home Screen Launcher Icon Variants (60pt, 76pt, 83.5pt)** — mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_60x60_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_60x60_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_76x76_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_76x76_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_83_5x83_5_2x_icon [INFERRED 0.95]
- **Complete Default Flutter iOS AppIcon Asset Set** — mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_1024x1024_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_20x20_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_29x29_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_40x40_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_60x60_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_60x60_3x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_76x76_1x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_76x76_2x_icon, mobile_flutter_ios_runner_assets_xcassets_appicon_appiconset_icon_app_83_5x83_5_2x_icon [INFERRED 0.95]
- **iOS LaunchImage Scale Variants (1x/2x/3x Transparent 1x1 Placeholders)** — mobile_flutter_ios_runner_assets_xcassets_launchimage_imageset_launchimage_png, mobile_flutter_ios_runner_assets_xcassets_launchimage_imageset_launchimage_2x_png, mobile_flutter_ios_runner_assets_xcassets_launchimage_imageset_launchimage_3x_png [INFERRED 0.95]
- **NetworkMonitor SVG Visual Composition** — packaging_assets_networkmonitor_svg_icon, packaging_assets_networkmonitor_gradients, packaging_assets_networkmonitor_shield_motif, packaging_assets_networkmonitor_padlock_motif, packaging_assets_networkmonitor_network_pulse_motif [EXTRACTED 1.00]
- **NetworkMonitor Rasterized Hicolor Icon Set (16x16 to 512x512)** — packaging_assets_networkmonitor_svg_icon, packaging_assets_icons_hicolor_16x16_apps_networkmonitor_png, packaging_assets_icons_hicolor_32x32_apps_networkmonitor_png, packaging_assets_icons_hicolor_48x48_apps_networkmonitor_png, packaging_assets_icons_hicolor_64x64_apps_networkmonitor_png, packaging_assets_icons_hicolor_128x128_apps_networkmonitor_png, packaging_assets_icons_hicolor_256x256_apps_networkmonitor_png, packaging_assets_icons_hicolor_512x512_apps_networkmonitor_png [INFERRED 0.95]
- **Linux Desktop Packaging Icon Theme Assets** — packaging_assets_networkmonitor_desktop_packaging, packaging_assets_networkmonitor_svg_icon, packaging_assets_icons_hicolor_16x16_apps_networkmonitor_png, packaging_assets_icons_hicolor_32x32_apps_networkmonitor_png, packaging_assets_icons_hicolor_48x48_apps_networkmonitor_png, packaging_assets_icons_hicolor_64x64_apps_networkmonitor_png, packaging_assets_icons_hicolor_128x128_apps_networkmonitor_png, packaging_assets_icons_hicolor_256x256_apps_networkmonitor_png, packaging_assets_icons_hicolor_512x512_apps_networkmonitor_png [INFERRED 0.85]

## Communities (184 total, 60 thin omitted)

### Community 0 - "Impeccable Live Browser Panel"
Cohesion: 0.03
Nodes (147): absolutizeUrls(), applyGlobalBarLabelState(), applyPlaceholderSizingStyles(), averageRgb01(), bindEditBadgeProxy(), bufferToBase64(), buildCollapsible(), buildColorModels() (+139 more)

### Community 1 - "ASP.NET Admin Controllers"
Cohesion: 0.07
Nodes (17): IRealtimeEventBus, NullRealtimeEventBus, RealtimeEvent, IPolicyCache, AccountController, DashboardController, DevicesController, RequestsController (+9 more)

### Community 2 - "Server Startup & Integration Tests"
Cohesion: 0.06
Nodes (23): NetworkMonitor.Core.Policy, NetworkMonitor.Infrastructure.Data, NetworkMonitor.Web.Realtime, NetworkMonitor.Infrastructure.Auth, NetworkMonitor.Core.Realtime, NetworkMonitor.Web.Controllers.Api, NetworkMonitor.Web.Controllers.Admin, NetworkMonitor.Infrastructure.NetBird (+15 more)

### Community 3 - "Flutter API DTO Models"
Cohesion: 0.02
Nodes (105): accessToken, action, actionTaken, agentVersion, apiValue, ApprovalRequestDto, AuthResponse, canApproveDirectly (+97 more)

### Community 4 - "Impeccable Variant Session Manager"
Cohesion: 0.05
Nodes (89): abortSvelteComponentInjection(), applyParamDefaults(), applyParamValue(), applyPlaceholderDimensions(), applySavedParamValues(), applySavedSessionMeta(), checkpointPayload(), clampVariantIndex() (+81 more)

### Community 5 - "Design System Generator Core"
Cohesion: 0.05
Nodes (12): _collect_dial_conflicts(), DesignSystemGenerator, _palette_is_dark(), resolve_preview_locale(), _style_is_blur_heavy(), TestReasoningMatch, read_rows(), TestReasoningContract (+4 more)

### Community 6 - "UI Search BM25 Engine"
Cohesion: 0.04
Nodes (29): BM25, _contains_phrase(), _domain_keywords(), _exact_match_diagnostic(), _exact_row_identity(), _file_signature(), _get_bm25(), _legacy_successor_guidance() (+21 more)

### Community 7 - "Server Devices & Setup Keys"
Cohesion: 0.03
Nodes (62): Device, AgentVersion, ClientKind, CreatedAtUtc, DeviceTokens, DnsLocked, FirewallActive, Hostname (+54 more)

### Community 8 - "UI/UX Skill Quality Tests"
Cohesion: 0.04
Nodes (14): read_ambient_rows(), TestAmbientMotionPresets, TestFormErrorHandling, ux_rows(), TestMetricMath, read_rows(), RtlDataContractTest, resolve() (+6 more)

### Community 9 - "UI Catalog Data Validation"
Cohesion: 0.06
Nodes (45): read_rows(), TestAccessibilityGuidance, TestChartsTypographyAndIcons, TestCurrentReactGuidance, TestSemanticColors, TestGeneratedCatalogContract, TestLandingAndStackContract, _catalog_date() (+37 more)

### Community 10 - "DNS Packet Codec & Resolver"
Cohesion: 0.07
Nodes (12): DnsPacketCodec, DnsQueryPacket, QTypeName, IJwtTokenService, SetupKeyService, IUpstreamDnsResolver, UpstreamDnsResolver, AdminFrontendRenderTests (+4 more)

### Community 11 - "Flutter App State Controller"
Cohesion: 0.03
Nodes (62): allowDomain, apiClient, bootstrap, canSelfApprove, checkHealth, _clearLocalState, clearStatus, _connectRealtime (+54 more)

### Community 12 - "EF Core DbContext & Logging"
Cohesion: 0.04
Nodes (50): ApprovalRequest, CreatedAtUtc, Device, DeviceId, Domain, Id, RequestedByUser, RequestedByUserId (+42 more)

### Community 13 - "Rust Firewall Drivers (Linux/macOS)"
Cohesion: 0.06
Nodes (21): build_nft_script(), LinuxNftDriver, NFT_TABLE_NAME, resolve_nft_binary(), supports_ipv6_dns_server_and_non_standard_port(), build_pf_anchor(), detects_anchor_registration_in_pf_rules(), MacOsPfDriver (+13 more)

### Community 14 - "Design System HTML Preview"
Cohesion: 0.05
Nodes (26): _button_outline_text_color(), _contrast_ratio(), format_master_md(), safe_slug(), _write_persisted_file(), _attr(), _css_color(), _css_font() (+18 more)

### Community 15 - "Impeccable Live SSE Controls"
Cohesion: 0.09
Nodes (67): applyLiveBarPreference(), beginNewLiveConfiguration(), buildInsertPlaceholderSnapshotFromDom(), cancelEditing(), cancelEditingToPicking(), cancelInsertConfigure(), cleanup(), cleanupAcceptedSession() (+59 more)

### Community 16 - "Design System Reasoning Engine"
Cohesion: 0.04
Nodes (28): _char_display_width(), _detect_page_type(), _flatten_tokens(), format_page_override_md(), format_tokens_dtcg(), _generate_intelligent_overrides(), _is_negated_dark(), _matches_phrase() (+20 more)

### Community 17 - "Impeccable Floating Bar UI"
Cohesion: 0.07
Nodes (63): actionLabel(), applyConfigureBarChrome(), bindConfigureCountPillTooltip(), bindConfigureInlineControlHover(), bindConfigureModifierPillHover(), buildConfigureActionControl(), buildConfigureCountControl(), buildConfigureRow() (+55 more)

### Community 18 - "Modern Screenshot Capture Utility"
Cohesion: 0.09
Nodes (53): ae(), be(), bt(), Ce(), Ct(), de(), dt(), _e() (+45 more)

### Community 19 - "UI/UX Domain Search & Taxonomy"
Cohesion: 0.05
Nodes (11): _normalize_rtl_level(), _rtl_row_filter(), search(), _style_search_destination(), TestTraditionalChineseAliases, TestSearchDomains, TestImeGuidance, TestMapGuidance (+3 more)

### Community 20 - "DNS Policy Evaluator & Cache"
Cohesion: 0.09
Nodes (18): BlockedResponseMode, NxDomain, ZeroIp, MasterMode, Lockdown, MonitorOnly, Strict, PolicyDecision (+10 more)

### Community 21 - "Impeccable Page Chat & Voice"
Cohesion: 0.08
Nodes (54): armPageChatForTyping(), attachSteerFocusDebug(), attachSteerFocusGuard(), buildSteerProcessingDots(), buildSteerQueueHint(), clearSteerAwaitTimer(), clearSteerFocusRecoverTimer(), collapsePageChat() (+46 more)

### Community 22 - "Rust Daemon Local IPC"
Cohesion: 0.08
Nodes (23): default_cli_config_dir(), constant_time_eq(), DaemonStatus, DEFAULT_IPC_PATH, default_ipc_token_path(), generate_ipc_token(), ipc_envelope_roundtrip_and_token_redaction(), IPC_IO_TIMEOUT (+15 more)

### Community 23 - "Server Container Publish Workflow"
Cohesion: 0.04
Nodes (47): name, needs, runs-on, steps, concurrency, cancel-in-progress, group, env (+39 more)

### Community 24 - "UI Design Skills & Rules Docs"
Cohesion: 0.05
Nodes (44): Apache License Version 2.0, AI-Generated Design Default Tells, Frontend Design Skill, Subject-Matter Grounding and Visual Identity, Two-Pass Design Plan and Review Process, Interface Copywriting Principles, Core Web Vitals Targets, Performance Optimization Guide (+36 more)

### Community 25 - "Impeccable Playbooks & Routing Docs"
Cohesion: 0.07
Nodes (43): Custom Controls Touch & Gesture Verification, Web Adaptation Playbook, Native Adaptation Playbook, iOS to Android Idiom Translation Table, Responsive Design & Input Method Detection, Android Emulator & Device Verification (adb), Android Platform Reference, Android Slop Test (+35 more)

### Community 26 - "Design System Color Mode Tests"
Cohesion: 0.07
Nodes (13): _filter_anti_patterns_for_mode(), hex_to_ansi(), _light_mode_search_query(), _query_wants_dark(), _relative_luminance(), _resolve_color_mode(), _style_is_dark_primary(), _style_suits_light_mode() (+5 more)

### Community 27 - "Flutter WebSocket Realtime Service"
Cohesion: 0.05
Nodes (36): _accessToken, _attempt, baseBackoff, buildEventsUri, _channel, _channelFactory, _closeSocket, connect (+28 more)

### Community 28 - "Flutter HTTP API Client"
Cohesion: 0.05
Nodes (39): ApiClient, _authorizedRequest, _baseUrl, _cachedSession, createRule, currentSession, _decodeJsonList, _decodeJsonObject (+31 more)

### Community 29 - "Rust WebSocket Client"
Cohesion: 0.07
Nodes (10): builds_ws_and_wss_urls_and_enforces_tls_by_default(), IDLE_READ_TIMEOUT, MAX_WS_MESSAGE_BYTES, PING_INTERVAL, rejects_invalid_auth_header_values(), WsAuth, Bearer, DeviceToken (+2 more)

### Community 30 - "Impeccable Inline Element Editing"
Cohesion: 0.07
Nodes (42): addManualContextText(), applyEditing(), buildLocatorForLeaf(), canRestoreManualEditElement(), collectEditableTextRows(), visit(), collectManualContextPieces(), walk() (+34 more)

### Community 31 - "Server DNS Rules & Enums"
Cohesion: 0.05
Nodes (38): DnsRule, Action, CreatedAtUtc, CreatedByUser, CreatedByUserId, Device, DeviceId, ExpiresAtUtc (+30 more)

### Community 32 - "Design Token CSS Export Tests"
Cohesion: 0.08
Nodes (13): build_design_tokens(), _css_font_family(), format_tokens_css(), generate_design_system(), _root_block(), _token_color_entries(), TestPersistence, DarkModeTokenTest (+5 more)

### Community 33 - "Server Users & JWT Auth"
Cohesion: 0.07
Nodes (16): AppUser, CanSelfApprove, CreatedAtUtc, Devices, Id, IsActive, PasswordHash, RefreshTokens (+8 more)

### Community 34 - "Rust Credential & Config Storage"
Cohesion: 0.09
Nodes (19): cli_credentials_roundtrip_and_unix_mode_0600(), CliCredentials, CLIENT_CREDENTIALS_FILE_NAME, client_credentials_roundtrip(), ClientCredentials, create_restricted_file(), CREDENTIALS_FILE_NAME, DEFAULT_CLI_CONFIG_DIR (+11 more)

### Community 35 - "Rust UI App State & Feed"
Cohesion: 0.10
Nodes (13): ApprovalMode, RequestOnly, SelfApprove, AppState, feed_buttons_reflect_can_self_approve_vs_request_only(), FeedActionButton, FeedEntry, ingests_ws_dns_query_and_mode_changed_events() (+5 more)

### Community 36 - "Impeccable Pending Edit Toasts"
Cohesion: 0.12
Nodes (38): abandonForeignSession(), abandonSupersededGo(), clearStoredManualApplyState(), discardOrphanedSession(), dismissToast(), fetchPendingCount(), handleManualEditActivity(), hidePendingApplyDock() (+30 more)

### Community 37 - "Rust API Client Endpoints"
Cohesion: 0.09
Nodes (7): ApiClient, ApiError, Http, InvalidUrl, Transport, CliEnrollResponse, RegisterDeviceResponse

### Community 38 - "UI Stack Freshness Tests"
Cohesion: 0.09
Nodes (6): _exact_stack_identifier(), search_stack(), _rows(), TestNativeDesktopStackFreshness, _rows(), TestWebStackFreshness

### Community 39 - "Rust Shared Wire Models"
Cohesion: 0.10
Nodes (23): ApprovalRequestDto, AuthResponse, CliHeartbeatRequest, CliPolicyResponse, CliPolicyRuleDto, CreateRuleRequest, DeviceDto, DnsQueryPayload (+15 more)

### Community 40 - "Flutter Live Feed & Devices UI"
Cohesion: 0.07
Nodes (30): build, color, controller, device, _DeviceCard, DevicesScreen, _HealthPill, label (+22 more)

### Community 41 - "DNS Gatekeeper Hosted Service"
Cohesion: 0.10
Nodes (7): IpValidation, DnsGatekeeperHostedService, BoundTcpPort, BoundUdpPort, IsEnabled, RateBucket, HealthApiController

### Community 42 - "Rust Desktop App (egui)"
Cohesion: 0.12
Nodes (6): default_client_config_dir(), try_default_client_config_dir(), apply_dark_noc_theme(), NetMonApp, Daemon, Health

### Community 43 - "Rust Daemon Service Tests"
Cohesion: 0.09
Nodes (10): api_client_covers_auth_rules_and_cli_endpoints(), api_client_refuses_plaintext_remote_and_does_not_follow_redirects(), AGENT_VERSION, HEARTBEAT_INTERVAL, ipc_status_and_authorization_enforcement(), MAX_IPC_CONNECTIONS, sample_creds(), set_enforcement_preserves_resolved_protected_and_doh_ips() (+2 more)

### Community 44 - "UI Domain & Alias Tests"
Cohesion: 0.09
Nodes (8): detect_domain(), _synonym_rule(), TestDiagnosticsContracts, TestDomainDetection, TestStyleIdentity, _portuguese_keys(), TestPortugueseProductSearchAliases, _top_product()

### Community 45 - "Server WebSocket Event Hub"
Cohesion: 0.10
Nodes (11): WebSocketHub, WsConnection, CliDeviceId, ConnectionId, DisconnectCts, IsAdmin, OwnedDeviceIds, SendChannel (+3 more)

### Community 46 - "Rust Headless CLI Commands"
Cohesion: 0.09
Nodes (22): AGENT_VERSION, Cli, cmd_down(), cmd_policy(), cmd_status(), cmd_up(), Commands, Down (+14 more)

### Community 47 - "Flutter Controller & API Tests"
Cohesion: 0.09
Nodes (18): ApprovalRequested, CreateRuleResult, RuleCreated, RuleForbidden, ApiException, main, api, main (+10 more)

### Community 48 - "Flutter Security & Lifecycle Tests"
Cohesion: 0.06
Nodes (19): add, addError, addStream, close, closeCode, closeReason, done, _FakeWebSocketChannel (+11 more)

### Community 49 - "Docker Compose Environment Config"
Cohesion: 0.07
Nodes (29): Admin__Password, Admin__Username, AllowedHosts, ASPNETCORE_ENVIRONMENT, ASPNETCORE_URLS, Auth__RequireHttpsCookie, DataProtection__KeysPath, Dns__BindAddress (+21 more)

### Community 50 - "Impeccable Global Bar & Polling"
Cohesion: 0.11
Nodes (26): agentHasWorkInFlight(), agentStatusText(), barPaletteForTheme(), brandMarkSvg(), detectPageTheme(), ensureAgentPollTooltip(), ensureSpinKeyframes(), hideAgentPollTooltip() (+18 more)

### Community 51 - "NetBird Peer Sync Service"
Cohesion: 0.08
Nodes (17): ClientKind, DesktopAgent, LanOnly, MobileApp, ServerCli, OsType, Android, iOS (+9 more)

### Community 52 - "Rust System Tray Integration"
Cohesion: 0.14
Nodes (17): TrayBadge, ConnectedLocked, LockdownOrDisconnected, MonitorOrBypass, app_icon_rgba(), APP_ICON_SIZE, badge_style(), build_tray() (+9 more)

### Community 53 - "Flutter Secure Token Storage"
Cohesion: 0.08
Nodes (22): accessToken, clearSession, copyWith, deviceName, InMemoryTokenStorage, _kAccessToken, _kDeviceName, _kRefreshToken (+14 more)

### Community 54 - ".NET Solution & Project Files"
Cohesion: 0.09
Nodes (22): Microsoft.AspNetCore.Authentication.JwtBearer (11.0.*), Microsoft.AspNetCore.Mvc.Testing (11.0.*), Microsoft.Bcl.Cryptography (11.0.*), Microsoft.EntityFrameworkCore.InMemory (11.0.0), Microsoft.Extensions.Caching.Memory (11.0.*), Microsoft.Extensions.Http (11.0.*), Microsoft.Extensions.Identity.Core (11.0.*), Microsoft.NET.Test.Sdk (17.*) (+14 more)

### Community 55 - "Rust Daemon Core Service"
Cohesion: 0.17
Nodes (6): generates_atomic_nftables_script_with_doh_v4_v6_and_exemptions(), generates_macos_pf_anchor_rules(), default_doh_ips(), DaemonService, run_ipc_server(), serve_ipc_stream()

### Community 57 - "Design System ASCII & Markdown"
Cohesion: 0.14
Nodes (9): ansi_ljust(), display_width(), format_ascii_box(), add_wrapped(), wrap_text(), format_markdown(), _mode_support_labels(), section_header() (+1 more)

### Community 58 - "Rust HTTP API Helpers"
Cohesion: 0.14
Nodes (9): Decode, CreateRuleOutcome, Created, PendingApproval, decode_json(), ensure_success(), extract_error(), is_loopback_host() (+1 more)

### Community 59 - "Rust Windows WFP Firewall Driver"
Cohesion: 0.16
Nodes (11): build_windows_firewall_script(), build_windows_rollback_script(), build_windows_rule_specs(), format_ranges(), ip_in_range_list(), ipv4_complement_ranges(), ipv6_complement_ranges(), WFP_RULE_PREFIX (+3 more)

### Community 60 - "Rust UI Event & DTO Types"
Cohesion: 0.12
Nodes (9): UiEvent, Error, LoginOk, SessionExpired, Snapshot, Status, TokenRefreshed, WsConnected (+1 more)

### Community 61 - "Flutter Package Manifest"
Cohesion: 0.09
Nodes (21): dependencies, flutter, flutter_secure_storage, http, material_ui, shared_preferences, web_socket_channel, description (+13 more)

### Community 62 - "Flutter Rules & Settings Screens"
Cohesion: 0.11
Nodes (12): build, controller, createState, _showAddRuleDialog, _targetDeviceId, build, _ChecklistRow, controller (+4 more)

### Community 63 - "GitHub Workflow Job Steps"
Cohesion: 0.18
Nodes (21): steps, steps, steps, VERSION, steps, env, id, name (+13 more)

### Community 64 - "Deterministic App Icon Generator"
Cohesion: 0.23
Nodes (14): blend_over(), clamp(), encode_png(), lerp(), lerp_rgb(), main(), png_chunk(), render_icon_rgba() (+6 more)

### Community 65 - "Impeccable Svelte Component Mount"
Cohesion: 0.14
Nodes (19): applyOriginalAttrsToSvelteAnchor(), commitAcceptedSvelteComponentToDom(), componentModuleCandidates(), cyclingCounterText(), cyclingShownVariant(), describeMountFailure(), detectDevServerBase(), getMountedSvelteComponentAnchor() (+11 more)

### Community 66 - "Impeccable Live DOM Helpers"
Cohesion: 0.16
Nodes (15): createLiveBrowserDomHelpers(), activeElementDeep(), cloneWithoutChrome(), copyTextViaSelection(), cssId(), liveUiRoot(), makeFrozenAnchor(), raiseHitModal() (+7 more)

### Community 67 - "Impeccable Live Session Storage"
Cohesion: 0.19
Nodes (17): createLiveBrowserSessionState(), clearHandled(), clearScrollY(), clearSession(), isHandled(), loadSession(), markHandled(), nextCheckpointRevision() (+9 more)

### Community 68 - "Chinese Script Typography Tests"
Cohesion: 0.15
Nodes (4): _chinese_script(), _infer_chinese_lang(), TestChineseScriptInference, TestChineseTypographySelection

### Community 69 - "Flutter iOS Runner & Delegate"
Cohesion: 0.12
Nodes (6): Flutter, AppDelegate, SceneDelegate, RunnerTests, Testing, UIKit

### Community 70 - "Platform Architecture & ADR 0002"
Cohesion: 0.12
Nodes (15): ADR 0002 — Policy Precedence & Default-Deny DNS Gatekeeper, Built-in DoH Canary Blocking, Domain Normalization, Exact/Wildcard Matching & Timed Rules, Home & Server Service Presets (ADR 0002), Admin-Only Dark-Mode Web Portal, Default-Deny Home Internet Firewall, Docker Compose Stack (postgres, netmon-server, caddy, netbird), 8-Tier Precedence Summary (README variant: DoH Canary Tier 6) (+7 more)

### Community 71 - "API Contract & ADR 0003 Docs"
Cohesion: 0.12
Nodes (18): ADR 0003 — Client-Server Protocol & Authentication Model, Optional NetBird Management API Peer Sync, Hierarchical Self-Service Rule Enforcement (CanSelfApprove), WebSocket Role & Device Isolation, User Auth API (/api/v1/auth/*), Devices API (/api/v1/devices/*), REST & WebSocket API Contract, GET /api/v1/health (+10 more)

### Community 72 - "Flutter Login Screen"
Cohesion: 0.11
Nodes (16): build, controller, createState, _deviceNameController, dispose, _formKey, initState, _obscurePassword (+8 more)

### Community 73 - "Flutter App Entrypoint & Lifecycle"
Cohesion: 0.11
Nodes (11): api, autoBootstrap, build, controller, createState, didChangeAppLifecycleState, dispose, initState (+3 more)

### Community 74 - "Flutter Home Shell Navigation"
Cohesion: 0.11
Nodes (11): build, connected, _ConnectionDot, controller, createState, mode, _ModeBadge, _selectedIndex (+3 more)

### Community 75 - "Impeccable Agent Target Claims"
Cohesion: 0.29
Nodes (17): actOnAgentTarget(), agentTargetBusyReason(), agentTargetOverlayGone(), agentTargetTaken(), claimAgentTarget(), claimAndActOnAgentTarget(), declineAgentTargetBusy(), declineAgentTargetUnresolvable() (+9 more)

### Community 76 - "Impeccable Annotation Overlay"
Cohesion: 0.20
Nodes (17): beginEditPin(), buildAnnotationsForCapture(), buildPinElement(), cancelEditingPin(), clampPlaceholderSize(), finalizeEditingPin(), initAnnotOverlay(), localCoords() (+9 more)

### Community 77 - "Flutter iOS AppIcon Assets"
Cohesion: 0.18
Nodes (17): Sky Blue, Medium Blue, Dark Navy, and Solid White Palette, Default Flutter Logo Motif (Folded Blue Ribbon Placeholder), iOS AppIcon 1024x1024@1x (App Store Marketing Icon, Default Flutter Logo), iOS AppIcon 20x20@1x (20x20px iPad Notification, Default Flutter Logo), iOS AppIcon 20x20@2x (40x40px Notification, Default Flutter Logo), iOS AppIcon 20x20@3x (60x60px iPhone Notification, Default Flutter Logo), iOS AppIcon 29x29@1x (29x29px iPad Settings, Default Flutter Logo), iOS AppIcon 29x29@2x (58x58px Settings, Default Flutter Logo) (+9 more)

### Community 78 - "Rust Desktop UI Binary Main"
Cohesion: 0.20
Nodes (10): cli_action_parses_version_and_help_flags(), CliAction, PrintHelp, PrintVersion, Run, help_text(), main(), parse_cli_action() (+2 more)

### Community 80 - "Docker Compose Caddy & App"
Cohesion: 0.13
Nodes (15): cap_add, cap_drop, container_name, depends_on, environment, image, network_mode, restart (+7 more)

### Community 81 - "Impeccable Accept Cleanup Flow"
Cohesion: 0.23
Nodes (14): acceptedDomAlreadyClean(), clearHandledWrapperReloadStamp(), commitAcceptedVariantToDom(), deferredRecoverySuperseded(), ensureAcceptedDomClean(), findAcceptedRuntimeWrappers(), handledWrapperReloadKey(), reloadAfterMissingAcceptedDom() (+6 more)

### Community 83 - "Docker Compose NetBird Service"
Cohesion: 0.14
Nodes (14): NB_MANAGEMENT_URL, NB_SETUP_KEY, cap_add, cap_drop, container_name, devices, environment, hostname (+6 more)

### Community 84 - "GitHub Funding Configuration"
Cohesion: 0.14
Nodes (13): buy_me_a_coffee, community_bridge, custom, github, issuehunt, ko_fi, lfx_crowdfunding, liberapay (+5 more)

### Community 85 - "GitHub CI Cross-Platform Jobs"
Cohesion: 0.15
Nodes (13): name, runs-on, name, runs-on, name, runs-on, jobs, build-linux (+5 more)

### Community 86 - "Flutter NOC Theme Palette"
Cohesion: 0.15
Nodes (11): accent, allow, background, border, dark, deny, NocTheme, surface (+3 more)

### Community 87 - "Linux Hicolor Icon & SVG Assets"
Cohesion: 0.28
Nodes (13): NetworkMonitor Hicolor Icon 128x128 PNG (App Drawer/HiDPI Size; Crisp Shield, Inner Keyline, Padlock, Pulse & Endpoint Nodes), NetworkMonitor Hicolor Icon 16x16 PNG (Tray/Menu Size; Dark Shield, Cyan-Green Rim, Blue Shackle, Green Lock & Pulse), NetworkMonitor Hicolor Icon 256x256 PNG (Large Preview/HiDPI Size; Full Detail Shield Glow, Keyline, Padlock & Pulse Waveform), NetworkMonitor Hicolor Icon 32x32 PNG (Taskbar/Small Launcher Size; Dark Shield, Cyan-Green Rim, Padlock & Pulse), NetworkMonitor Hicolor Icon 48x48 PNG (Standard Desktop Launcher Size; Dark Shield, Cyan-Green Rim, Padlock & Pulse with Endpoint Dots), NetworkMonitor Hicolor Icon 512x512 PNG (Native 1:1 Master Raster for HiDPI/AppStream; Exact Visual Match to SVG), NetworkMonitor Hicolor Icon 64x64 PNG (Medium App Grid Size; Dark Shield, Cyan-Green Rim, Padlock, Pulse & Endpoint Highlights), Linux Freedesktop Hicolor Icon Theme Packaging Assets (+5 more)

### Community 88 - "Impeccable Visitor Modes & Delight"
Cohesion: 0.18
Nodes (12): Delight Design Reference, Emotional Moment Patterns, Delight Thesis, Operate Visitor Mode Rules, Operate World Limit (Type, Palette, Density, Signature Move), World as Carrier, Not Painted Poster, Persuade and Experience Visitor Mode Rules, Read Visitor Mode Rules (+4 more)

### Community 89 - "Design System Palette Selection"
Cohesion: 0.23
Nodes (4): _derive_dark_palette(), _derive_light_palette(), _select_palette_for_mode(), TestPaletteSelection

### Community 90 - "Docker Compose Server Dependencies"
Cohesion: 0.17
Nodes (12): postgres, cap_add, cap_drop, container_name, depends_on, image, network_mode, restart (+4 more)

### Community 91 - "PostgreSQL Database Schema Docs"
Cohesion: 0.35
Nodes (12): Three Isolated Authentication Schemes (AdminCookie, JWT+Refresh, SetupKey->DeviceToken), Table: approval_requests, BatchedQueryLogWriter Retention Pruning, Table: device_tokens, Table: devices, Table: dns_query_logs, Table: dns_rules, PostgreSQL 17 Database Schema (+4 more)

### Community 92 - "CLI & Server Agent Guides"
Cohesion: 0.17
Nodes (12): Headless CLI API (/api/v1/cli/enroll, heartbeat, policy), netmon-cli Commands (up, status, policy, down, firewall-preview), CLI & Headless Server Guide, OS Firewall Rollback & Recovery (nftables, pf, Windows Firewall), macOS pf Anchor Setup (setup-pf-anchor.sh / com.networkmonitor), CLI & Daemon Local Security Controls (File ACLs, IPC Auth, HTTPS Enforcement), Hardened systemd Service (netmon-daemon.service), Windows Service Scripts (install-service.ps1 / uninstall-service.ps1) (+4 more)

### Community 93 - "GitHub Release Trigger Inputs"
Cohesion: 0.17
Nodes (12): default, description, required, type, create_release, on, pull_request, push (+4 more)

### Community 94 - "Flutter Linter Analysis Options"
Cohesion: 0.17
Nodes (11): analyzer, exclude, include, linter, rules, cancel_subscriptions, close_sinks, prefer_const_constructors (+3 more)

### Community 95 - "Rust Agent & Desktop Client Docs"
Cohesion: 0.27
Nodes (11): Rust Agent & CLI Workspace README, netmon-rust-builder Docker Image, Daemon Local IPC (Unix Socket / Windows TCP Fallback Note), netmon-cli Binary, netmon-core Crate, netmon-daemon Crate & Binary, netmon-ui Desktop App, Desktop Session Config (client.json) (+3 more)

### Community 96 - "Docs Index & ADR 0001 Overview"
Cohesion: 0.22
Nodes (6): ADR 0001 — Tech Stack & Overall Architecture, Phase 3 Blueprint — Flutter Mobile & Tablet Control App, Adaptive Mobile/Tablet Screens & Old-Device Performance Guidelines, .NET 11 Solution (NetworkMonitor.slnx), NetworkMonitor Documentation Index, NetworkMonitor Monorepo Layout

### Community 97 - "Flutter Stateful Widget Pairs"
Cohesion: 0.24
Nodes (8): NetworkMonitorApp, _NetworkMonitorAppState, HomeShell, _HomeShellState, LoginScreen, _LoginScreenState, RulesScreen, _RulesScreenState

### Community 99 - "Impeccable Live Mode Docs"
Cohesion: 0.24
Nodes (10): impeccable live-generate CLI, Generate Live-Mode Fast Lane, Accept Carbonize Cleanup Protocol, Live Interactive Variant Mode Reference, Variant Identity Lock & Default vs Departure Modes, Live Mode Poll Loop Contract, .impeccable/live/config.json Schema, Dev-Only CSP Detection & Patching (+2 more)

### Community 100 - "Client Release & macOS Build"
Cohesion: 0.22
Nodes (8): concurrency, cancel-in-progress, group, env, CARGO_TERM_COLOR, name, detect_version(), build-macos.sh script

### Community 101 - "Rust Enrollment & OS Enums"
Cohesion: 0.22
Nodes (4): CliEnrollRequest, LoginRequest, OsType, RegisterDeviceRequest

### Community 102 - "Impeccable Init & DESIGN.md Docs"
Cohesion: 0.25
Nodes (8): Official DESIGN.md Format Spec, DESIGN.md Documentation Reference, DESIGN.md Seed Mode, .impeccable/design.json Sidecar Schema v2, Extract Flow Reference, buildPath Workflow Default (comp vs code), Init Flow (PRODUCT.md) Reference, PRODUCT.md Schema v1

### Community 103 - "Docker Compose Volumes"
Cohesion: 0.22
Nodes (8): services, volumes, caddy_config, caddy_data, netbird_config, netbird_data, netmon_dpkeys, pg_data

### Community 104 - "Impeccable Harden & Onboarding Docs"
Cohesion: 0.25
Nodes (8): Accessibility & Performance Resilience, Harden Production Resilience Reference, Error Handling, Validation & Interrupted Gestures, Internationalization & Arabic-Script Hardening, Onboarding & Empty States Reference, Five-Part Empty State Design, Onboarding Libraries (Floating UI, Tippy.js, Driver.js, React Joyride), Time-to-Value Onboarding Principles

### Community 105 - "GitHub Release Job Permissions"
Cohesion: 0.25
Nodes (8): release, permissions, contents, if, name, needs, permissions, runs-on

### Community 106 - "Unix Client Install Script"
Cohesion: 0.54
Nodes (7): fetch_artifact(), install_deb(), install_generic(), install_rpm(), is_match(), install.sh script, usage()

### Community 107 - "Impeccable Doctor & Hooks Docs"
Cohesion: 0.29
Nodes (7): impeccable doctor & design-compact CLI, /impeccable doctor Command Reference, Artifact Drift Taxonomy, .impeccable/config.json & config.local.json, Design Detector Hook, /impeccable hooks Reference, Finding Triage & Narrowest-Scope Ignore Ladder

### Community 108 - "Impeccable Comp & Region Map Docs"
Cohesion: 0.33
Nodes (7): Region Independence and Painted Material Classification, comp-spec Region Mapping Workflow, Comp Region Map Guide, Comp Approval Point, Visualize Comps and Asset Production Guide, Raster Plates and Provenance Tracking, Three Compositional Options Round

### Community 109 - "Impeccable Detect Ignore Rules"
Cohesion: 0.52
Nodes (6): globToRegex(), matchesScope(), normalizeIgnoreRule(), normalizeIgnoreValue(), pageCandidates(), resolveDetectIgnores()

### Community 111 - "Docker Compose Healthchecks"
Cohesion: 0.43
Nodes (7): interval, retries, start_period, test, timeout, healthcheck, healthcheck

### Community 112 - "Docker Compose Postgres Service"
Cohesion: 0.29
Nodes (7): container_name, image, ports, restart, security_opt, volumes, postgres

### Community 113 - "Deployment & Caddy TLS Guide"
Cohesion: 0.29
Nodes (7): Caddy 2 Reverse Proxy, Caddy Internal CA & Let's Encrypt HTTPS Configuration, Deployment Guide (Docker Compose, Router DHCP, NetBird & Reverse Proxy), External Reverse Proxy TLS Termination Setup, systemd-resolved Stub Listener Disable (Free Port 53), Router DHCP Primary DNS Configuration, Trusting Caddy Local Root CA Across OSes

### Community 114 - "Build & Packaging Pipeline Docs"
Cohesion: 0.38
Nodes (7): Self-Hosted APT & RPM Package Repositories, Docker Packager Pipeline (packaging/build-all.sh), Building, Packaging & Releasing Clients Guide, Deterministic Icon Generator (packaging/scripts/generate-icons.py), Homebrew Cask & CLI Formula, Native macOS Universal Build (packaging/macos/build-macos.sh), GitHub Actions Release Workflow (.github/workflows/release-clients.yml)

### Community 115 - "Flutter Android Mipmap Icons"
Cohesion: 0.67
Nodes (7): Android Launcher Icon (mipmap-hdpi): Default Flutter Logo (sky-blue/medium-blue/navy-blue folded ribbon chevron with fold crease shadow, transparent background), Android Launcher Icon (mipmap-mdpi): Default Flutter Logo (baseline-density sky-blue/medium-blue/navy-blue folded ribbon chevron with fold crease shadow, transparent background), Android Launcher Icon (mipmap-xhdpi): Default Flutter Logo (extra-high-density sky-blue/medium-blue/navy-blue folded ribbon chevron with fold crease shadow, transparent background), Android Launcher Icon (mipmap-xxhdpi): Default Flutter Logo (extra-extra-high-density sky-blue/medium-blue/navy-blue folded ribbon chevron with fold crease shadow, transparent background), Android Mipmap Launcher Icon Density Set (mdpi, hdpi, xhdpi, xxhdpi, xxxhdpi for mobile-flutter app), Default Flutter Brand Logo Motif (uncustomized scaffolded template launcher icon: two angled light sky-blue diagonal ribbons, medium cyan-blue center overlap, deep navy-blue lower folded tail with dark crease shadow; no custom NetworkMonitor branding yet), Android Launcher Icon (mipmap-xxxhdpi): Default Flutter Logo (extra-extra-extra-high-density sky-blue/medium-blue/navy-blue folded ribbon chevron with fold crease shadow, transparent background)

### Community 116 - "Impeccable iOS & Layout Docs"
Cohesion: 0.33
Nodes (6): iOS Platform Design Reference, iOS HIG Conformance, Dynamic Type & SF Symbols, xcrun simctl Simulator Verification, Live-Mode Density Parameter, Layout Structure Reference, Spatial Thesis & Two Isolated Assessments

### Community 117 - "Impeccable Visual Build Docs"
Cohesion: 0.33
Nodes (6): Color Strategy & Anti-Default Typography Calibration, Comp-Led Build State Machine Reference, Build-Phase Gates (comps, spec, plates, hero, sections, motion, responsive), Direction Contract (6 Blocks), New Visual Work Orchestration Reference, Finish Review & Documenter Handoff

### Community 118 - "Impeccable Operate Mode Docs"
Cohesion: 0.33
Nodes (6): Restrained Semantic Color Palette, Product Component States and Overlays, Operate Mode Depth Guide, Operate Motion Constraints, Product Slop Test, Operate Typography Rules

### Community 121 - "Razor View: Rules Index"
Cohesion: 0.33
Nodes (5): List<DnsRule>, AppUser, Device, DnsRule, ServicePresetDefinition

### Community 122 - "Razor View: Device Details"
Cohesion: 0.33
Nodes (5): AppUser, Device, DeviceOverrideMode, DnsQueryLog, DnsRule

### Community 123 - "Rust UI Navigation Tabs"
Cohesion: 0.40
Nodes (5): AppTab, Devices, LiveFeed, Rules, Settings

### Community 127 - "Linux AppImage Build Script"
Cohesion: 0.70
Nodes (4): copy_deps_for(), read_cargo_version(), build-appimage.sh script, should_exclude_lib()

### Community 128 - "Impeccable Overdrive Mode Docs"
Cohesion: 0.50
Nodes (4): Overdrive Mode Guide, Progressive Enhancement and Overdrive Verification, Propose Before Building Workflow, Overdrive Browser Capabilities Toolkit

### Community 130 - "Razor View: Logs Index"
Cohesion: 0.50
Nodes (3): List<DnsQueryLog>, Device, DnsQueryLog

### Community 131 - "Razor View: Setup Keys Index"
Cohesion: 0.50
Nodes (3): List<SetupKey>, ServicePresetDefinition, SetupKey

### Community 132 - "Flutter iOS LaunchImage Placeholders"
Cohesion: 1.00
Nodes (4): iOS LaunchImage Imageset (Default Flutter Blank Splash Placeholder), LaunchImage@2x.png (2x Blank 1x1 Transparent Placeholder), LaunchImage@3x.png (3x Blank 1x1 Transparent Placeholder), LaunchImage.png (1x Blank 1x1 Transparent Placeholder)

### Community 134 - "Rust Workspace Crates"
Cohesion: 0.67
Nodes (4): netmon-cli, netmon-core, netmon-daemon, netmon-ui

### Community 136 - "Impeccable Shape Brief Guide"
Cohesion: 0.67
Nodes (3): Seven-Part Confirmed Design Brief, Two-Round Discovery Interview, Shape Design Brief Guide

## Ambiguous Edges - Review These
- `8-Tier Precedence Summary (README variant: DoH Canary Tier 6)` → `8-Tier Hierarchical Policy Precedence Engine`  [AMBIGUOUS]
  README.md · relation: semantically_similar_to
- `Daemon Local IPC (Unix Socket / Windows TCP Fallback Note)` → `CLI & Daemon Local Security Controls (File ACLs, IPC Auth, HTTPS Enforcement)`  [AMBIGUOUS]
  docs/cli-server-guide.md · relation: semantically_similar_to
- `Desktop Session Config (client.json)` → `Desktop UI Blueprint (eframe/egui + tray-icon + keyring)`  [AMBIGUOUS]
  docs/phase2-rust-desktop-agent.md · relation: semantically_similar_to
- `Adaptive Mobile/Tablet Screens & Old-Device Performance Guidelines` → `Flutter Control App Modules (ApiClient, RealtimeService, TokenStorage, AppController)`  [AMBIGUOUS]
  docs/phase3-flutter-mobile-app.md · relation: semantically_similar_to

## Knowledge Gaps
- **708 isolated node(s):** `Linux`, `Windows`, `Macos`, `Up`, `Status` (+703 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 1395 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **60 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `DnsGatekeeperHostedService` connect `DNS Gatekeeper Hosted Service` to `ASP.NET Admin Controllers`, `Server Startup & Integration Tests`, `DNS Packet Codec & Resolver`, `EF Core DbContext & Logging`, `DNS Policy Evaluator & Cache`, `Server Users & JWT Auth`, `NetBird Peer Sync Service`?**
  _High betweenness centrality (0.030) - this node is a cross-community bridge._
- **Are the 8 inferred relationships involving `DesignSystemGenerator` (e.g. with `TestChineseTypographySelection` and `TestReasoningMatch`) actually correct?**
  _`DesignSystemGenerator` has 8 INFERRED edges - model-reasoned connections that need verification._
- **What connects `Linux`, `Windows`, `Macos` to the rest of the system?**
  _708 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Impeccable Live Browser Panel` be split into smaller, more focused modules?**
  _Cohesion score 0.027519779841761266 - nodes in this community are weakly interconnected._
- **Why does `AppController` connect `Flutter Rules & Settings Screens` to `Flutter App State Controller`, `Flutter Live Feed & Devices UI`, `Flutter Login Screen`, `Flutter App Entrypoint & Lifecycle`, `Flutter Home Shell Navigation`?**
  _High betweenness centrality (0.023) - this node is a cross-community bridge._

### Low-confidence Hints
_AMBIGUOUS edges — the extractor was unsure. Verify before acting on these._

- **What is the exact relationship between `8-Tier Precedence Summary (README variant: DoH Canary Tier 6)` and `8-Tier Hierarchical Policy Precedence Engine`?**
  _Edge tagged AMBIGUOUS (relation: semantically_similar_to) - confidence is low._
- **What is the exact relationship between `Daemon Local IPC (Unix Socket / Windows TCP Fallback Note)` and `CLI & Daemon Local Security Controls (File ACLs, IPC Auth, HTTPS Enforcement)`?**
  _Edge tagged AMBIGUOUS (relation: semantically_similar_to) - confidence is low._