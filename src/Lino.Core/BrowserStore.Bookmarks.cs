using Microsoft.Data.Sqlite;

namespace Lino.Core;

public sealed partial class BrowserStore
{
    private const int MaxFaviconBytes = 64 * 1024;
    private bool bookmarkNodesReady;

    private void EnsureBookmarkNodes(SqliteTransaction? tx = null)
    {
        if (bookmarkNodesReady) return;
        Exec("""
            CREATE TABLE IF NOT EXISTS bookmark_nodes (
                id TEXT PRIMARY KEY,
                space TEXT NOT NULL REFERENCES spaces(key) ON DELETE CASCADE,
                parent_id TEXT REFERENCES bookmark_nodes(id) ON DELETE CASCADE,
                kind INTEGER NOT NULL CHECK (kind IN (0, 1)),
                title TEXT NOT NULL,
                url TEXT,
                position INTEGER NOT NULL,
                expanded INTEGER NOT NULL DEFAULT 1,
                updated INTEGER NOT NULL,
                favicon BLOB
            );
            CREATE INDEX IF NOT EXISTS bookmark_nodes_parent ON bookmark_nodes(space, parent_id, position, id);
            CREATE INDEX IF NOT EXISTS bookmark_nodes_url ON bookmark_nodes(space, url);
            """, tx);
        bookmarkNodesReady = true;
    }

    public List<BookmarkNode> GetBookmarkTree(Guid spaceId)
    {
        lock (gate)
        {
            EnsureBookmarkNodes();
            return Rows("""
                SELECT id,parent_id,kind,title,url,position,expanded,updated,favicon
                FROM bookmark_nodes
                WHERE space=$space
                ORDER BY position ASC,updated ASC,id ASC
                """,
                r => new BookmarkNode(
                    Guid.Parse(r.GetString(0)),
                    spaceId,
                    r.IsDBNull(1) ? null : Guid.Parse(r.GetString(1)),
                    (BookmarkNodeKind)r.GetInt32(2),
                    r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetInt32(5),
                    r.GetInt32(6) != 0,
                    Date(r.GetInt64(7)),
                    r.IsDBNull(8) ? null : (byte[])r.GetValue(8)),
                null, ("$space", Key(spaceId)));
        }
    }

    public bool HasBookmark(Guid spaceId, string url)
    {
        if (AddressBar.WebUrl(url) is not { } web) return false;
        lock (gate)
        {
            EnsureBookmarkNodes();
            return Scalar("SELECT 1 FROM bookmark_nodes WHERE space=$space AND kind=0 AND url=$url LIMIT 1",
                null, ("$space", Key(spaceId)), ("$url", web.AbsoluteUri)) is not null;
        }
    }

    public BookmarkNode AddBookmarkNode(Guid spaceId, string url, string title, Guid? parentId = null, byte[]? faviconPng = null, int? insertIndex = null)
    {
        var web = AddressBar.WebUrl(url) ?? throw new ArgumentException("Bookmark must have an HTTP(S) URL.", nameof(url));
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? web.Host : title.Trim();
        var icon = NormalizeFavicon(faviconPng);
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            ValidateFolderParent(spaceId, parentId, tx);
            var siblings = SiblingIds(spaceId, parentId, tx);
            var pos = insertIndex is { } idx ? Math.Clamp(idx, 0, siblings.Count) : siblings.Count;
            var id = Guid.NewGuid();
            var now = Now();
            Exec("""
                INSERT INTO bookmark_nodes(id,space,parent_id,kind,title,url,position,expanded,updated,favicon)
                VALUES($id,$space,$parent,0,$title,$url,$pos,0,$now,$favicon)
                """, tx,
                ("$id", Key(id)),
                ("$space", Key(spaceId)),
                ("$parent", parentId is { } pid ? Key(pid) : null),
                ("$title", cleanTitle),
                ("$url", web.AbsoluteUri),
                ("$pos", pos),
                ("$now", now),
                ("$favicon", icon));
            if (pos < siblings.Count)
            {
                siblings.Insert(pos, id);
                ReindexSiblings(spaceId, siblings, tx);
            }
            tx.Commit();
            return new BookmarkNode(id, spaceId, parentId, BookmarkNodeKind.Url, cleanTitle, web.AbsoluteUri, pos, false, Date(now), icon);
        }
    }

    public BookmarkNode CreateBookmarkFolder(Guid spaceId, string title, Guid? parentId = null, int? insertIndex = null)
    {
        var cleanTitle = title?.Trim() ?? "";
        if (cleanTitle.Length == 0) throw new ArgumentException("Folder name cannot be empty.", nameof(title));
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            ValidateFolderParent(spaceId, parentId, tx);
            var siblings = SiblingIds(spaceId, parentId, tx);
            var pos = insertIndex is { } idx ? Math.Clamp(idx, 0, siblings.Count) : siblings.Count;
            var id = Guid.NewGuid();
            var now = Now();
            Exec("""
                INSERT INTO bookmark_nodes(id,space,parent_id,kind,title,url,position,expanded,updated,favicon)
                VALUES($id,$space,$parent,1,$title,NULL,$pos,1,$now,NULL)
                """, tx,
                ("$id", Key(id)),
                ("$space", Key(spaceId)),
                ("$parent", parentId is { } pid ? Key(pid) : null),
                ("$title", cleanTitle),
                ("$pos", pos),
                ("$now", now));
            if (pos < siblings.Count)
            {
                siblings.Insert(pos, id);
                ReindexSiblings(spaceId, siblings, tx);
            }
            tx.Commit();
            return new BookmarkNode(id, spaceId, parentId, BookmarkNodeKind.Folder, cleanTitle, null, pos, true, Date(now));
        }
    }

    public bool RenameBookmarkNode(Guid spaceId, Guid nodeId, string newTitle, string? newUrl = null)
    {
        var cleanTitle = newTitle?.Trim() ?? "";
        if (cleanTitle.Length == 0) throw new ArgumentException("Name cannot be empty.", nameof(newTitle));
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            var kindObj = Scalar("SELECT kind FROM bookmark_nodes WHERE space=$space AND id=$id",
                tx, ("$space", Key(spaceId)), ("$id", Key(nodeId)));
            if (kindObj is null) return false;
            var kind = (BookmarkNodeKind)Convert.ToInt32(kindObj);
            if (kind == BookmarkNodeKind.Url && newUrl is not null)
            {
                var web = AddressBar.WebUrl(newUrl) ?? throw new ArgumentException("Bookmark must have an HTTP(S) URL.", nameof(newUrl));
                Exec("UPDATE bookmark_nodes SET title=$title,favicon=CASE WHEN url=$url THEN favicon END,url=$url,updated=$now WHERE space=$space AND id=$id",
                    tx, ("$title", cleanTitle), ("$url", web.AbsoluteUri), ("$now", Now()), ("$space", Key(spaceId)), ("$id", Key(nodeId)));
            }
            else
            {
                Exec("UPDATE bookmark_nodes SET title=$title,updated=$now WHERE space=$space AND id=$id",
                    tx, ("$title", cleanTitle), ("$now", Now()), ("$space", Key(spaceId)), ("$id", Key(nodeId)));
            }
            tx.Commit();
            return true;
        }
    }

    public bool RemoveBookmarkNode(Guid spaceId, Guid nodeId)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            var parentRow = Rows("SELECT parent_id FROM bookmark_nodes WHERE space=$space AND id=$id",
                r => r.IsDBNull(0) ? (Guid?)null : Guid.Parse(r.GetString(0)),
                tx, ("$space", Key(spaceId)), ("$id", Key(nodeId)));
            if (parentRow.Count == 0) return false;
            var parentId = parentRow[0];
            Exec("DELETE FROM bookmark_nodes WHERE space=$space AND id=$id",
                tx, ("$space", Key(spaceId)), ("$id", Key(nodeId)));
            var remaining = SiblingIds(spaceId, parentId, tx);
            ReindexSiblings(spaceId, remaining, tx);
            tx.Commit();
            return true;
        }
    }

    public void SetBookmarkFolderExpanded(Guid spaceId, Guid folderId, bool expanded)
    {
        lock (gate)
        {
            EnsureBookmarkNodes();
            Exec("UPDATE bookmark_nodes SET expanded=$expanded WHERE space=$space AND id=$id AND kind=1",
                null, ("$expanded", expanded ? 1 : 0), ("$space", Key(spaceId)), ("$id", Key(folderId)));
        }
    }

    public bool MoveBookmarkNode(Guid spaceId, Guid nodeId, Guid? targetParentId, int targetIndex)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            if (!TryPrepareMove(spaceId, nodeId, targetParentId, tx, out var oldParentId, out var targetSiblings))
                return false;
            var pos = Math.Clamp(targetIndex, 0, targetSiblings.Count);
            FinishMove(spaceId, nodeId, oldParentId, targetParentId, targetSiblings, pos, tx);
            tx.Commit();
            return true;
        }
    }

    public bool MoveBookmarkNodeRelative(Guid spaceId, Guid nodeId, Guid? targetParentId, Guid targetSiblingId, bool insertAfter)
    {
        if (nodeId == targetSiblingId) return false;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            if (!TryPrepareMove(spaceId, nodeId, targetParentId, tx, out var oldParentId, out var targetSiblings))
                return false;
            var anchorIndex = targetSiblings.IndexOf(targetSiblingId);
            if (anchorIndex < 0) return false;
            var pos = insertAfter ? anchorIndex + 1 : anchorIndex;
            FinishMove(spaceId, nodeId, oldParentId, targetParentId, targetSiblings, pos, tx);
            tx.Commit();
            return true;
        }
    }

    public bool UpdateBookmarkFavicon(Guid spaceId, string url, byte[] png)
    {
        if (AddressBar.WebUrl(url) is not { } web) return false;
        var icon = NormalizeFavicon(png);
        if (icon is null) return false;
        lock (gate)
        {
            EnsureBookmarkNodes();
            using var cmd = Command("UPDATE bookmark_nodes SET favicon=$favicon WHERE favicon IS NOT $favicon AND space=$space AND kind=0 AND url=$url",
                null, [("$favicon", icon), ("$space", Key(spaceId)), ("$url", web.AbsoluteUri)]);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Import an explicitly selected Netscape export, Chromium Bookmarks file, or Firefox places.sqlite copy.
    /// Does not visit pages or read any Firefox history entries. Existing bookmarks are preserved on duplicates.</summary>
    public int ImportBookmarks(Guid spaceId, string selectedFile) => ImportBookmarks(spaceId, BookmarkFile.Read(selectedFile));

    public int ImportBookmarks(Guid spaceId, Stream html) => ImportBookmarks(spaceId, BookmarkFile.Read(html));

    private int ImportBookmarks(Guid spaceId, List<ImportedBookmark> entries)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            var spaceKey = Key(spaceId);
            var seen = new HashSet<string>(
                Rows("SELECT url FROM bookmark_nodes WHERE space=$space AND kind=0 AND url IS NOT NULL",
                    r => r.GetString(0), tx, ("$space", spaceKey)),
                StringComparer.Ordinal);
            var folderCache = new Dictionary<(Guid? Parent, string Name), Guid>();
            foreach (var existingFolder in Rows("SELECT id,parent_id,title FROM bookmark_nodes WHERE space=$space AND kind=1",
                r => (Id: Guid.Parse(r.GetString(0)), Parent: r.IsDBNull(1) ? (Guid?)null : Guid.Parse(r.GetString(1)), Title: r.GetString(2)),
                tx, ("$space", spaceKey)))
                folderCache.TryAdd((existingFolder.Parent, existingFolder.Title), existingFolder.Id);

            var nextPos = new Dictionary<string, int>(StringComparer.Ordinal);
            int NextPosition(Guid? parentId)
            {
                var key = parentId is { } pid ? Key(pid) : "";
                if (!nextPos.TryGetValue(key, out var pos))
                {
                    var maxObj = parentId is { } p
                        ? Scalar("SELECT coalesce(max(position),-1) FROM bookmark_nodes WHERE space=$space AND parent_id=$parent", tx, ("$space", spaceKey), ("$parent", Key(p)))
                        : Scalar("SELECT coalesce(max(position),-1) FROM bookmark_nodes WHERE space=$space AND parent_id IS NULL", tx, ("$space", spaceKey));
                    pos = Convert.ToInt32(maxObj) + 1;
                }
                nextPos[key] = pos + 1;
                return pos;
            }

            Guid? EnsureFolderPath(string[]? path, long now)
            {
                if (path is null || path.Length == 0) return null;
                Guid? current = null;
                foreach (var segment in path)
                {
                    var clean = segment.Trim();
                    if (clean.Length == 0) continue;
                    var cacheKey = (current, clean);
                    if (!folderCache.TryGetValue(cacheKey, out var folderId))
                    {
                        folderId = Guid.NewGuid();
                        var pos = NextPosition(current);
                        Exec("""
                            INSERT INTO bookmark_nodes(id,space,parent_id,kind,title,url,position,expanded,updated,favicon)
                            VALUES($id,$space,$parent,1,$title,NULL,$pos,1,$now,NULL)
                            """, tx,
                            ("$id", Key(folderId)),
                            ("$space", spaceKey),
                            ("$parent", current is { } pid ? Key(pid) : null),
                            ("$title", clean),
                            ("$pos", pos),
                            ("$now", now));
                        folderCache[cacheKey] = folderId;
                    }
                    current = folderId;
                }
                return current;
            }

            using var cmd = Command("""
                INSERT INTO bookmark_nodes(id,space,parent_id,kind,title,url,position,expanded,updated,favicon)
                VALUES($id,$space,$parent,0,$title,$url,$pos,0,$now,NULL)
                """, tx,
                [("$id", ""), ("$space", spaceKey), ("$parent", null), ("$title", ""), ("$url", ""), ("$pos", 0), ("$now", Now())]);
            cmd.Prepare();
            int added = 0;
            long stamp = Now();
            foreach (var entry in entries)
            {
                if (!seen.Add(entry.Url)) continue;
                var parentId = EnsureFolderPath(entry.FolderPath, stamp);
                cmd.Parameters["$id"].Value = Key(Guid.NewGuid());
                cmd.Parameters["$parent"].Value = parentId is { } pid ? (object)Key(pid) : DBNull.Value;
                cmd.Parameters["$title"].Value = string.IsNullOrWhiteSpace(entry.Title) ? new Uri(entry.Url).Host : entry.Title;
                cmd.Parameters["$url"].Value = entry.Url;
                cmd.Parameters["$pos"].Value = NextPosition(parentId);
                cmd.Parameters["$now"].Value = stamp;
                added += cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return added;
        }
    }

    public void AddBookmark(Guid spaceId, string url, string title)
    {
        var web = AddressBar.WebUrl(url) ?? throw new ArgumentException("Bookmark must have an HTTP(S) URL.", nameof(url));
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? web.Host : title.Trim();
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            var spaceKey = Key(spaceId);
            var existing = (string?)Scalar("SELECT id FROM bookmark_nodes WHERE space=$space AND kind=0 AND url=$url ORDER BY position ASC,id ASC LIMIT 1",
                tx, ("$space", spaceKey), ("$url", web.AbsoluteUri));
            if (existing is not null)
            {
                Exec("UPDATE bookmark_nodes SET title=$title,updated=$now WHERE id=$id",
                    tx, ("$title", cleanTitle), ("$now", Now()), ("$id", existing));
            }
            else
            {
                var pos = Convert.ToInt32(Scalar("SELECT coalesce(max(position),-1) FROM bookmark_nodes WHERE space=$space AND parent_id IS NULL",
                    tx, ("$space", spaceKey))) + 1;
                Exec("""
                    INSERT INTO bookmark_nodes(id,space,parent_id,kind,title,url,position,expanded,updated,favicon)
                    VALUES($id,$space,NULL,0,$title,$url,$pos,0,$now,NULL)
                    """, tx,
                    ("$id", Key(Guid.NewGuid())),
                    ("$space", spaceKey),
                    ("$title", cleanTitle),
                    ("$url", web.AbsoluteUri),
                    ("$pos", pos),
                    ("$now", Now()));
            }
            tx.Commit();
        }
    }

    public void RemoveBookmark(Guid spaceId, string url)
    {
        if (AddressBar.WebUrl(url) is not { } web) return;
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            EnsureBookmarkNodes(tx);
            var affectedParents = Rows("SELECT DISTINCT parent_id FROM bookmark_nodes WHERE space=$space AND kind=0 AND url=$url",
                r => r.IsDBNull(0) ? (Guid?)null : Guid.Parse(r.GetString(0)),
                tx, ("$space", Key(spaceId)), ("$url", web.AbsoluteUri));
            if (affectedParents.Count == 0) return;
            Exec("DELETE FROM bookmark_nodes WHERE space=$space AND kind=0 AND url=$url",
                tx, ("$space", Key(spaceId)), ("$url", web.AbsoluteUri));
            foreach (var parentId in affectedParents)
                ReindexSiblings(spaceId, SiblingIds(spaceId, parentId, tx), tx);
            tx.Commit();
        }
    }

    public List<BookmarkEntry> GetBookmarks(Guid spaceId, string query = "", int limit = 100, int offset = 0)
    {
        lock (gate)
        {
            EnsureBookmarkNodes();
            return Rows("""
                SELECT url,title,updated,id FROM bookmark_nodes
                WHERE space=$space AND kind=0 AND url IS NOT NULL
                  AND ($query='' OR instr(lower(title),lower($query))>0 OR instr(lower(url),lower($query))>0)
                ORDER BY updated DESC,url,id LIMIT $limit OFFSET $offset
                """,
                r => new BookmarkEntry(r.GetString(0), r.GetString(1), Date(r.GetInt64(2)), Guid.Parse(r.GetString(3))),
                null, QueryArgs(spaceId, query, limit, offset));
        }
    }

    private static byte[]? NormalizeFavicon(byte[]? png) =>
        png is { Length: > 0 and <= MaxFaviconBytes } ? png : null;

    private void ValidateFolderParent(Guid spaceId, Guid? parentId, SqliteTransaction tx)
    {
        if (parentId is not { } pid) return;
        var kind = Scalar("SELECT kind FROM bookmark_nodes WHERE space=$space AND id=$id",
            tx, ("$space", Key(spaceId)), ("$id", Key(pid)));
        if (kind is null || Convert.ToInt32(kind) != (int)BookmarkNodeKind.Folder)
            throw new ArgumentException("The target bookmark folder does not exist.", nameof(parentId));
    }

    private bool TryPrepareMove(Guid spaceId, Guid nodeId, Guid? targetParentId, SqliteTransaction tx, out Guid? oldParentId, out List<Guid> targetSiblings)
    {
        oldParentId = null;
        targetSiblings = [];
        var spaceKey = Key(spaceId);
        var rows = Rows("SELECT parent_id FROM bookmark_nodes WHERE space=$space AND id=$id",
            r => r.IsDBNull(0) ? (Guid?)null : Guid.Parse(r.GetString(0)),
            tx, ("$space", spaceKey), ("$id", Key(nodeId)));
        if (rows.Count == 0) return false;
        oldParentId = rows[0];

        if (targetParentId is { } destParent)
        {
            if (destParent == nodeId) return false;
            var kind = Scalar("SELECT kind FROM bookmark_nodes WHERE space=$space AND id=$id",
                tx, ("$space", spaceKey), ("$id", Key(destParent)));
            if (kind is null || Convert.ToInt32(kind) != (int)BookmarkNodeKind.Folder) return false;

            // Reject moving a folder into any of its own descendants.
            Guid? walk = destParent;
            while (walk is { } cur)
            {
                if (cur == nodeId) return false;
                walk = Scalar("SELECT parent_id FROM bookmark_nodes WHERE space=$space AND id=$id",
                    tx, ("$space", spaceKey), ("$id", Key(cur))) is string parentStr
                    ? Guid.Parse(parentStr)
                    : null;
            }
        }

        targetSiblings = SiblingIds(spaceId, targetParentId, tx);
        targetSiblings.Remove(nodeId);
        return true;
    }

    private void FinishMove(Guid spaceId, Guid nodeId, Guid? oldParentId, Guid? targetParentId, List<Guid> targetSiblings, int pos, SqliteTransaction tx)
    {
        targetSiblings.Insert(pos, nodeId);
        Exec("UPDATE bookmark_nodes SET parent_id=$parent,updated=$now WHERE space=$space AND id=$id",
            tx,
            ("$parent", targetParentId is { } pid ? Key(pid) : null),
            ("$now", Now()),
            ("$space", Key(spaceId)),
            ("$id", Key(nodeId)));
        ReindexSiblings(spaceId, targetSiblings, tx);
        if (oldParentId != targetParentId)
            ReindexSiblings(spaceId, SiblingIds(spaceId, oldParentId, tx), tx);
    }

    private List<Guid> SiblingIds(Guid spaceId, Guid? parentId, SqliteTransaction tx)
    {
        var spaceKey = Key(spaceId);
        return parentId is { } pid
            ? Rows("SELECT id FROM bookmark_nodes WHERE space=$space AND parent_id=$parent ORDER BY position ASC,updated ASC,id ASC",
                r => Guid.Parse(r.GetString(0)), tx, ("$space", spaceKey), ("$parent", Key(pid)))
            : Rows("SELECT id FROM bookmark_nodes WHERE space=$space AND parent_id IS NULL ORDER BY position ASC,updated ASC,id ASC",
                r => Guid.Parse(r.GetString(0)), tx, ("$space", spaceKey));
    }

    private void ReindexSiblings(Guid spaceId, List<Guid> orderedIds, SqliteTransaction tx)
    {
        if (orderedIds.Count == 0) return;
        using var cmd = Command("UPDATE bookmark_nodes SET position=$pos WHERE space=$space AND id=$id AND position!=$pos",
            tx, [("$pos", 0), ("$space", Key(spaceId)), ("$id", "")]);
        cmd.Prepare();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            cmd.Parameters["$pos"].Value = i;
            cmd.Parameters["$id"].Value = Key(orderedIds[i]);
            cmd.ExecuteNonQuery();
        }
    }
}
