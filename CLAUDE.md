# Scanpult

Small WinUI 3 scan app for an eSCL (AirScan) multifunction device on the home network, with local OCR. See README.md
for features, build and layout; `notes/` for measurements and design decisions.

## Ground rules

- **The owner decides.** Nothing is bought, sent, published or deleted without an explicit yes. Prepare it, show it,
  wait.
- **Credentials** (accounts, API keys, cookies, device admin passwords) never enter the conversation or the repo.
- **Privacy.** Scanned documents never leave the PC; screenshots for UI checks are cropped so that no real document
  or file name is visible. Test with the synthetic test pages (`prototype/make_testpages.py`).
- **No personal data in the repo:** no names, addresses, IPs, paths with user names, no vendor or brand names that
  are not needed.
- Answers and docs in German, code and logs in English.

## UI principles

Minimal, self-explanatory, calm and stable layout (fixed slots), only enabled what makes sense, no conflicting
controls, states with strong verbs, actions in imperative; nothing starts scanning without a fresh user action.
Before showing a UI change: compare every `local:MainPage.X` used in XAML with the code-behind (a missing helper makes
the XAML compiler crash with an unreadable message).

## Workflow

- Build/install: `.\publish.ps1 -Install` (asks a running Scanpult to quit via its control endpoint, never kills by
  name); `tools\update-when-idle.ps1` waits until no scan, glass document or OCR is running.
- Release: `.\tools\make-runtime.ps1`, then `.\publish.ps1 -Zip`, then a GitHub release with the ZIP.
- Remote control and event log: `tools\scanpult.ps1` (local only, token protected).
