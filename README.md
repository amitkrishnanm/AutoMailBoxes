# Auto Mail Boxes

[![Paradox Mods](https://img.shields.io/badge/Paradox%20Mods-170450-blue.svg)](https://mods.paradoxplaza.com/mods/170450/Windows)
[![Cities: Skylines II](https://img.shields.io/badge/Cities:%20Skylines%20II-Mod-orange.svg)](https://www.paradoxinteractive.com/games/cities-skylines-ii)
[![Version](https://img.shields.io/badge/Version-1.0.1-green.svg)](https://mods.paradoxplaza.com/mods/170450/Windows)
[![License: All Rights Reserved](https://img.shields.io/badge/License-All%20Rights%20Reserved-red.svg)](LICENSE.md)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-kl09joker-yellow.svg)](https://buymeacoffee.com/kl09joker)

**Auto Mail Boxes** automatically scans your city's Post Service road coverage and places roadside mailboxes wherever mail coverage is missing — keeping your neighborhoods covered automatically as your city expands, or on demand via an interactive toolbar panel.

**[Available on Paradox Mods](https://mods.paradoxplaza.com/mods/170450/Windows)** · **[Paradox Forum Discussion](https://forum.paradoxplaza.com/forum/threads/auto-mail-boxes.1952863/)** · **[Buy Me a Coffee](https://buymeacoffee.com/kl09joker)**

---

## How to Use

1. Open the **Auto Mail Boxes** floating window from the top toolbar mailbox button (or configure automation in **Options → Mod Settings → Auto Mail Boxes**).
2. Inspect live coverage statistics (**Coverage %**, **Uncovered** street segments, **Mailboxes**, and **Planned Spots**) with optional **3D Preview Markers**.
3. Choose **All City** or a specific **District**, select a **Mailbox Model** (`Auto (Default)` or a specific vanilla/custom prefab), and click **Place Now** — or enable **Auto-Place Mode** to place mailboxes automatically on schedule.

---

## Features

- **Automatic Scheduled Placement**: Periodically checks uncovered roads while actively playing (configurable `5 – 120` min interval, default `30 min`) and automatically places mailboxes in newly developed areas.
- **Smart Curb & Sidewalk Snapping**: Uses CS2's road composition geometry and area search tree to snap mailboxes cleanly onto buildable sidewalks away from intersections, driveways, and existing roadside objects.
- **Minimal Set-Cover Planning**: Covers uncovered street graphs efficiently without spamming redundant mailboxes.
- **District Scoping & Cleanup**: Scan, place, **Prune Close** redundant mailboxes, or **Clear Scope** citywide or within a selected district.
- **3D Preview Markers**: Toggle projected curb markers and coverage hint rings while the panel is open.
- **Customizable Coverage Tuning**:
  - **Uncovered Threshold**: `0% – 100%` (default `50%`)
  - **Coverage Radius**: `100 m – 900 m` (default `500 m`)
  - **Min Spacing**: `100 m – 500 m` (default `300 m`)
  - **Only Roads With Buildings**: optional filter (off by default)
- **Mailbox Model Selector**: Automatically matches NA/EU road themes or lets you choose any discovered standalone mailbox prefab.

---

## Development

### UI Development
```bash
cd ui
npm install
npm run build   # compile once
npm run dev     # watch mode
```

### C# Build
```bash
dotnet build -c Release   # compiles + deploys to your local CS2 Mods folder
```

---

## Localization

All UI, Mod Settings, and status text is loaded from embedded JSON files under `locales/<locale>.json` (`locales/en-US.json` is the English source).

- Supported Cities: Skylines II locales: `en-US`, `de-DE`, `es-ES`, `fr-FR`, `it-IT`, `ja-JP`, `ko-KR`, `pl-PL`, `pt-BR`, `ru-RU`, `zh-HANS`, `zh-HANT`.
- Keep `{0}`, `{1}`… formatting placeholders intact when editing or adding translations.

---

## License

This project is **All Rights Reserved** (free for players & monetized gameplay videos/livestreams and GitHub contributions; no reselling, paywalling, redistribution, or patent grant). See [LICENSE.md](LICENSE.md) for details.
