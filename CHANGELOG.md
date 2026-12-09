# Changelog

## 1.0.7 - 2026-12-09

### Added

- Application shortcuts: add executable files with their icons detected automatically.
- Sidebar auto-hide: reveal the sidebar by moving the cursor to the screen edge.
- General settings: option to keep desktop icons visible while the sidebar is running.
- Italian UI localization.
- Settings: added a button to quit the application.

### Fixed

- Weather panel bindings now use the correct view models, including wind arrow rotation.

## 1.0.6 - 2026-12-08

### Fixed

- Resize grip: no more flicker while dragging. In push mode, maximized windows now adjust once on release, instead of being re-laid out on every mouse move.

## 1.0.5 - 2026-09-22

### Added

- Weather: choose Celsius (°C) or Fahrenheit (°F) in settings (Open-Meteo).
- Settings: choose which monitor the sidebar docks to (persisted; falls back to primary if disconnected).

### Fixed

- Tabs: User-Agent now matches the WebView2 Chromium major version (desktop keeps the default UA; mobile spoofs Android with the same Chrome version).
- AppBar: desktop work area at non-100% DPI — maximized windows stay flush with the tab edge (push and overlay).

## 1.0.4 - 2026-09-15

### Fixed

- Overlay mode: clicking outside now closes the tab when "Close when collapsing" is enabled.
- Clear build warnings (Hue brightness MVVM access, unreachable Shutter trace code).

### Changed

- Hide "Rename" and "Delete" in the context menu for built-in panels (settings features).
