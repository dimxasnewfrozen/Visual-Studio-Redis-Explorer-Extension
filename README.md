# Redis Explorer

A Visual Studio 2022 extension that adds a **Redis Explorer** tool window for browsing and editing the contents of a Redis server without leaving the IDE. It talks to Redis via [StackExchange.Redis](https://github.com/StackExchange/StackExchange.Redis) and its UI is themed with Visual Studio's own color resources, so it matches whichever VS theme (Dark, Light, Blue) you're using.

## Requirements

- Visual Studio 2022 (17.14+), Visual Studio extension development workload
- Targets `.NET Framework 4.7.2`
- A reachable Redis server (local or remote)

## Opening the tool window

Build and run the extension (F5 launches an experimental VS instance), then open it from **Tools → Redis Explorer** in the menu bar.

## Features

### Connecting
- Connect to any Redis server by **host** and **port**
- Optional **password** authentication
- **Database selector** — pick any of the 16 logical databases (0–15) Redis supports by default; applied on connect
- **TLS/SSL** checkbox to connect over an encrypted connection (e.g. Azure Cache for Redis, AWS ElastiCache, or any TLS-enabled Redis endpoint)
- Live **status indicator** (colored dot: gray = disconnected, green = connected, red = failed) plus a status line showing ping time, server version, selected DB, and TLS state
- **Connect / Reconnect** and **Disconnect** buttons

### Connection profiles
- **Save** the current host/port/database/password/TLS setting as a named profile for reuse across sessions
- Pick a saved profile from the **Profile** dropdown to instantly fill in its connection details
- **Delete** a saved profile you no longer need
- Profiles are stored per-user in `%APPDATA%\RedisExplorer\profiles.json`; passwords are never written in plain text — they're encrypted with Windows DPAPI (scoped to the current Windows user account) before being saved

### Browsing keys
- **Key tree** view of all keys in the selected database, automatically grouped into a hierarchy by `:`-delimited segments (e.g. `user:123:profile` nests under `user` → `123` → `profile`), with per-branch key counts
- **Refresh** button to reload the key list
- Loads up to 5,000 keys at a time (capped, with an on-screen indicator if the database has more)

### Viewing & editing values
Selecting a key loads its value into a type-appropriate editor:

| Type | Editor |
|---|---|
| **String** | Free-text box; JSON values are automatically pretty-printed for editing and minified back on save |
| **Hash** | Editable grid of Field / Value rows — add, edit, or delete rows; duplicate-field validation on save |
| **List** | Editable grid of Index / Value rows (JSON values pretty-printed); rewritten atomically on save |
| **Set** | Editable grid of Member values; duplicates are collapsed on save |
| **Sorted Set** | Editable grid of Score / Member rows; scores are validated as numbers on save |
| Other types (Stream, HyperLogLog, Geo, …) | Shown as read-only "not supported yet" |

Collections larger than 1,000 elements are loaded read-only (to avoid accidentally editing a huge key) and show a warning banner.

- **Save** — writes your edits back to Redis (existing TTL is preserved)
- **Revert** — reloads the key from Redis, discarding unsaved local edits
- **Delete** — removes the key from Redis, with a confirmation prompt

### Creating new keys
- **New Key** button opens a dialog to name a key and pick its type (String, Hash, List, Set, Sorted Set)
- Opens a blank editor for that type; nothing is written to Redis until you click **Save**
- If the name you enter already exists, it opens that key for editing instead of overwriting it

### TTL management
- Current expiry is shown as "Expires in hh:mm:ss" or "No expiry"
- **Set TTL** — enter a number of seconds and apply a new expiry
- **Persist** — removes the expiry, making the key permanent
- TTL changes apply immediately and independently of the Save button

## Known limitations

- Key listing uses a single `KEYS`-style scan capped at 5,000 keys, with no search/filter box yet
- No support for Stream, HyperLogLog, or Geo key types
- No raw command console — all operations go through the structured editors above

## Releasing

Pushing a version tag triggers [.github/workflows/build-vsix.yml](.github/workflows/build-vsix.yml), which builds, packages, and versions the VSIX, then attaches it to a GitHub Release:

```
git tag v1.0.0
git push origin v1.0.0
```
