# Publish / Snooze / Mark-read / Transfer / Purple — Implementation Plan

> Executed inline (superpowers:executing-plans).

**Spec:** `docs/superpowers/specs/2026-12-10-publish-snooze-export-purple-design.md`
**Tech:** .NET 10 WPF, WPF-UI 4.3.0, xUnit. Portable SDK in `../dotnet-sdk`. No new packages.

## Global constraints
- Colour `#4C1D95`; English UI; feature folders `Features/<Name>/` with `*Feature.cs` registration.
- Tests must never touch `%APPDATA%\NtfyDesktop` — they point `App.DataPath` at a temp folder.

## Review focus
1. Import with wrong password / damaged / foreign file → clear error, nothing changed.
2. Imported rule-pack file name with path parts → rejected.
3. Editing a snoozed topic keeps the snooze; snooze expired while app closed → lifted.
4. Publish to an `http://` server with credentials → no Authorization header.
5. App exit after GUI import must not overwrite imported settings.

## Tasks (each: failing test → implement → `dotnet test` → commit)
- [ ] **0 Baseline:** build and test untouched code.
- [ ] **1 Snooze:** `SnoozedUntil` on `AppSettings`/`TopicSettings`; `NotificationGate(AppSettings, TimeProvider?)` with `SnoozeAll(DateTimeOffset)`, `SnoozeTopic(Guid, DateTimeOffset)`, `ExpireSnoozes()`; `SnoozeOptions.Resolve(SnoozeDuration, DateTimeOffset now)`; `SnoozeExpiryService` (15 s poll). UI: title-bar menu, banner text, topic menu, tray.
- [ ] **2 Publish:** `Features/Publish/` — `PublishRequest`, `PublishService.PublishAsync(ServerConfig, PublishRequest) → PublishResult`, JSON POST to server root, no redirects; `PublishDialog` + view model. Tests against a local `HttpListener`.
- [ ] **3 Transfer:** `Features/Settings/Transfer/` — `SettingsTransfer.Export(dataPath, password) → string`, `Import(dataPath, file, password)`; `TransferCli.Run(args) → int?` called from `Program.Main`; Export/Import buttons with password dialog; `App.Restart()`.
- [ ] **4 Mark read:** header button on All-topics feed; tray entry.
- [ ] **5 Purple:** `make-icon.ps1` colours + regenerate; pips; badge; fixed accent (`updateAccents:false`).
- [ ] **6 Docs + review + build** of a runnable folder.
