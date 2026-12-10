# Publish, snooze, mark-all-read, settings transfer, purple theme

Approved in chat on 2026-12-10. UI text stays English.

## Intent
Make the app a two-way ntfy client with temporary muting, portable configuration and a dark purple look.

## Goals
- **Publish:** compose window (topic, title, body, priority, tags, click URL, up to 3 action buttons: view / http / copy). Opened from the feed header and the topic context menu. Server errors shown in the window.
- **Snooze:** 1h / 8h / until tomorrow 08:00, per topic or global; from title bar, topic menu and tray. Expires on its own, survives restart. Manual pause stays.
- **Mark all read:** already exists in context menus; add a button in the All-topics feed header and a tray entry.
- **Settings import/export:** GUI (Settings page) and command line. Includes servers, topics, preferences, rule packs **and tokens, passwords, AI key**, so the whole file is encrypted with a password (AES-256-GCM, PBKDF2-SHA256).
- **Colour:** dark purple `#4C1D95` for app icon, connected tray bell, connection pips, accent. Amber and red stay as warnings.

## Non-goals / anti-goals
- No password-protected ZIP (would need a new dependency).
- No history export. The history database key never leaves the machine.
- Never write secrets in plaintext to disk; never send credentials over plain http.

## Approaches
- Export protection: (a) strip secrets, (b) encrypted JSON, (c) password ZIP. User chose to include secrets; (b) because .NET has AES-GCM built in and cannot write encrypted ZIPs.

## Builder's calls
- Import replaces servers/topics/preferences; rule packs with the same file name are overwritten, others kept; a `.before-import` backup is written.
- After a GUI import the app restarts. CLI import refuses while the app is running.
- CLI password comes from `--password-file` or `NTFY_DESKTOP_PASSWORD`, never from an argument.
- "Until tomorrow" before 05:00 means 08:00 the same day.
- "Start with Windows" (registry) and window placement are not transferred.
