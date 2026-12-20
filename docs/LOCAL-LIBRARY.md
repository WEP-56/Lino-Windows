# Local browser data

A normal Windows install stores metadata in `%LocalAppData%\LinoBrowser\browser.db`. WebView2 profiles are separate. The self-contained program is portable; moving its executable does not move or disclose the user's data.

- Session changes, including ordered Spaces, ordered normal/pinned/favorite tabs, their home addresses and selections, commit in one SQLite transaction.
- Right-click a normal Space and choose **Duplicate Space** to switch to a new, empty Space with the same icon and settings. Saved proxy selection is shared only as a configuration reference. Tabs, bookmarks, history, downloads and WebView2 profile contents (cookies and sign-ins) stay in the original Space.
- History, bookmarks and download metadata belong to their Space. Search matches history/bookmark titles and URLs locally. Removing a Space cascades to its library metadata, **not** to files already downloaded to a user-chosen folder. Deleting individual history/bookmark entries also leaves files untouched.
- The **Home shortcuts** collection is global, manually curated, ordered, and initially empty. A scoped bookmark does not automatically appear on other Spaces' Home pages.
- Downloads open in the existing sidebar with the bottom Downloads button or Ctrl+J. Search file names and URLs in the current Space, including older pages. Row actions appear on hover, focus or right-click. While a transfer is live, pause/resume/cancel and the estimated time (if WebView2 supplies one) are available. Completed entries show a Windows file type icon, size and recency; use Show in File Explorer to select the actual file, or Copy file path. Remove from Lino and Clear history ask first and remove only finished records, leaving files and active downloads intact. The separate Library window contains History and Bookmarks only.
- A download interrupted by closing or crashing the browser is shown as interrupted after reopening. A saved path is metadata, not permission to launch an executable. Windows does not silently run or trash a downloaded file. Restarted and terminal downloads are not blindly retried via possibly expired or private URLs; resume is shown only for a live operation.
- The default search provider is Google. Users can select another built-in engine or add an HTTP(S) URL template with exactly one `{query}` placeholder, then optionally override the choice per Space. Raw keystrokes are not sent to autocomplete services; resolving an address does not make a network request.

## Importing

**Bookmarks**: explicitly select a browser's exported Netscape bookmarks HTML, a Chromium-family `Bookmarks` JSON file, or a local copy of Firefox `places.sqlite`. Close Firefox before making the copy so its latest bookmarks are checkpointed. Lino opens that copy with [SQLite's read-only immutable mode](https://www.sqlite.org/uri.html) and imports only linked bookmark rows from the [Firefox Places tables](https://searchfox.org/firefox-main/source/toolkit/components/places/nsPlacesTables.h), not visited URLs, folders themselves, or separators. Folder contents are flattened into the current Space's list. Only HTTP(S) bookmarks are eligible. Duplicate URLs do not overwrite user-chosen bookmark names. Embedded icon URLs are never fetched. Choose **Import into sidebar** instead to place entries directly in the chosen Space. Like Lino on macOS, the mixed mode turns up to eight eligible Chromium bookmarks-bar links (including folders), direct Firefox toolbar links, or the first eight eligible HTML links into Favorites. Other links are pinned. You can also choose to pin all. Existing tabs and their saved pin URLs are skipped; imports neither navigate to the entries nor change the active tab. Your existing bookmark library is not migrated or modified by this option.

**History**: explicitly select a **copy** of a Chromium-family `History` database or Firefox `places.sqlite`. Close the source browser before making a copy so uncheckpointed WAL data is included. Lino opens the selected file in read-only mode and reads only visited HTTP(S) URLs, titles, visit counts and visit times. Duplicate imports do not add counts twice: the newer timestamp and larger visit count are retained. No source browser credentials, cookies, form data or OS profiles are read by either import path.

For consistent manual backup of the metadata database, close Lino first. Copying just a running SQLite database file can omit recent transactions in its WAL. WebView2 browsing state is not contained in `browser.db`.

## Offline verification

```powershell
dotnet run -c Release --project tests/Lino.Core.Smoke
dotnet run -c Release --project tests/Lino.BookmarkImport.Checks
dotnet run -c Release --project tests/Lino.SpaceDuplication.Checks
```

Tests use temporary SQLite files, including sample Chromium and Firefox schemas, a failed mid-transaction save, reopening after an interrupted download, legacy preferences and independent spaces. They do not inspect a real user's browser profile or render a WPF screen.

### Multiple windows and upgrades

Normal windows share one live profile and tab catalog; they do not write independent snapshots of the database. Each window keeps its own current selection. The last active normal window supplies the startup selection. Private windows use a separate in-memory store.

The profile metadata schema upgrades from version 1 to version 2 in place without rewriting any existing Space, tab, library or settings records. Session and settings writes now also check their revision in the same transaction, so a stale profile instance cannot erase intervening changes. Close Lino before backing up or replacing it. If rolling back to a preview that predates schema 2, restore a matching backup rather than opening the newer database with the older executable.
