# Bandcamp-First + Experimental Multi-Source — Architecture Plan

## 1. Scope

- **Bandcamp stays the default and primary source.** The current 128 kbps MP3 flow is unchanged.
- **FLAC is a Bandcamp-only feature.** User selects FLAC → app requires their login cookies + owning the album.
- **Multi-source is a separate, opt-in feature** hidden behind an Experimental settings toggle. It does two things:
  1. **Search** — tell the user where a song/album is available (source, format, quality).
  2. **Preview** — show the candidates in the downloader so the user confirms the right version before downloading.

## 2. Hard facts

- Bandcamp free streaming = **128 kbps MP3 only** (page data exposes only `mp3-128`).
- Bandcamp **FLAC lives on the purchase download page**: needs `identity` + `session` cookies and album ownership; usually delivered as a ZIP of per-track FLAC.
- Spotify = DRM-locked, no lossless. YouTube Music = no DRM but lossy (Opus/AAC). Tidal/Deezer/Qobuz = real FLAC behind paid tokens.

## 3. Reference tools

| Tool | Service | Notes |
|------|---------|-------|
| `OrpheusDL` | many | multi-provider plugin model |
| `yt-dlp` | YouTube Music | workhorse; subprocess + JSON |
| `spotdl` / `zotify` | Spotify | metadata→YT audio / direct stream |
| `tidal-dl` / `deemix` / `qobuz-dl` | Tidal / Deezer / Qobuz | real FLAC with token |

## 4. Architecture

```mermaid
flowchart LR
    UI[WPF UI] --> BC[Bandcamp Provider - primary]
    UI --> SEARCH[MultiSourceSearchService - experimental]
    SEARCH --> P1[YT Music Provider]
    SEARCH --> P2[Spotify Provider]
    SEARCH --> P3[Tidal Deezer Qobuz]
    SEARCH --> PREVIEW[Preview Dialog]
    PREVIEW --> PIPE[Generic Download Pipeline]
    BC --> PIPE
    PIPE --> TAG[TagService]
    PIPE --> PL[PlaylistCreator]
```

- `IMusicProvider` has two surfaces: **resolve** (existing Bandcamp path) and **search** (`SearchAsync(query)` → `CatalogMatch[]`).
- `CatalogMatch` carries: provider, title, artist, album, available qualities, artwork, and an optional preview URL.
- `MultiSourceSearchService` fans a query out to enabled experimental providers and aggregates results.
- A **Preview dialog** lists matches; the user picks one, then the generic pipeline downloads it. Bandcamp never passes through search — it stays the direct default path.
- `IQualityResolver` stays: FLAC when requested/available → best lossy → 128 MP3 → "unavailable" message.

## 5. Bandcamp FLAC flow

```mermaid
sequenceDiagram
    participant U as User
    participant BP as Bandcamp Provider
    participant CS as Credentials Store
    U->>BP: album URL + FLAC
    BP->>CS: load cookies
    BP->>BP: fetch purchase page
    alt owned and logged in
        BP->>BP: pick FLAC signed URL
        BP->>BP: download ZIP
        BP->>BP: extract + tag
    else not owned
        BP-->>U: error - must own album
    end
```

## 6. Phases

1. Provider abstraction + Bandcamp refactor — no behavior change.
2. Bandcamp FLAC — cookies, ZIP extraction, FLAC tagging.
3. Experimental settings toggle + credentials store.
4. Multi-source search service + preview dialog (metadata list first).
5. YouTube Music provider via `yt-dlp` — first experimental source.
6. Spotify, then optional Tidal/Deezer/Qobuz.
7. Optional playable audio preview where a preview URL exists.

## 7. Open decisions

- Preview = metadata list only, or playable 30-second clip?
- Where the Experimental toggle lives (likely the existing Advanced settings panel).
- Spotify audio source: YouTube Music fallback vs. `zotify` direct stream.
