using System;
using System.Collections.Generic;

namespace VPB
{
    internal static partial class VpbLocalDatabase
    {
        internal const int GalleryUserTagCategoryNameMaxLength = 64;
        internal const int GalleryUserTagCategoryMaxCount = 512;

        internal struct GalleryUserTagCategoryInfo
        {
            public long Id;
            public string Name;
            public string Color;
            public int Position;
        }

        internal static string NormalizeGalleryUserTagCategoryName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > GalleryUserTagCategoryNameMaxLength) return "";
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\0' || c == '\n' || c == '\r') return "";
                if (c != '\t' && char.IsControl(c)) return "";
            }
            return s;
        }

        internal static string NormalizeGalleryUserTagCategoryColor(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > 16) return "";
            return s;
        }

        internal static bool TryListGalleryUserTagCategories(List<GalleryUserTagCategoryInfo> rowsOut)
        {
            rowsOut?.Clear();
            if (!VpbSqlite3.IsAvailable || rowsOut == null) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var stmt = conn.Prepare("SELECT c.id, c.name, c.color, COALESCE(o.position, 2147483647) FROM gallery_user_tag_category c LEFT JOIN gallery_user_tag_category_order o ON o.category_id=c.id ORDER BY 4, c.name COLLATE NOCASE, c.id"))
                    {
                        while (stmt.Step() == VpbSqlite3.SqliteRow)
                        {
                            rowsOut.Add(new GalleryUserTagCategoryInfo
                            {
                                Id = stmt.ColumnInt64(0),
                                Name = stmt.ColumnText(1) ?? "",
                                Color = stmt.ColumnText(2) ?? "",
                                Position = (int)stmt.ColumnInt64(3)
                            });
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryCreateGalleryUserTagCategory(string name, string colorHex, out long categoryId)
        {
            categoryId = -1;
            string n = NormalizeGalleryUserTagCategoryName(name);
            string c = NormalizeGalleryUserTagCategoryColor(colorHex);
            if (!VpbSqlite3.IsAvailable || string.IsNullOrEmpty(n) || string.IsNullOrEmpty(c)) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var cnt = conn.Prepare("SELECT COUNT(*) FROM gallery_user_tag_category"))
                    {
                        if (cnt.Step() == VpbSqlite3.SqliteRow && cnt.ColumnInt64(0) >= GalleryUserTagCategoryMaxCount)
                            return false;
                    }
                    using (var ins = conn.Prepare("INSERT OR IGNORE INTO gallery_user_tag_category(name, color) VALUES(?, ?)"))
                    {
                        ins.BindText(1, n);
                        ins.BindText(2, c);
                        ins.Step();
                    }
                    using (var sel = conn.Prepare("SELECT id FROM gallery_user_tag_category WHERE name=?"))
                    {
                        sel.BindText(1, n);
                        if (sel.Step() == VpbSqlite3.SqliteRow) categoryId = sel.ColumnInt64(0);
                    }
                }
                return categoryId >= 0;
            }
            catch { return false; }
        }

        internal static bool TryRenameGalleryUserTagCategory(long categoryId, string newName)
        {
            string n = NormalizeGalleryUserTagCategoryName(newName);
            if (!VpbSqlite3.IsAvailable || categoryId < 0 || string.IsNullOrEmpty(n)) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var upd = conn.Prepare("UPDATE gallery_user_tag_category SET name=? WHERE id=?"))
                    {
                        upd.BindText(1, n);
                        upd.BindInt64(2, categoryId);
                        upd.Step();
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TrySetGalleryUserTagCategoryColor(long categoryId, string colorHex)
        {
            string c = NormalizeGalleryUserTagCategoryColor(colorHex);
            if (!VpbSqlite3.IsAvailable || categoryId < 0 || string.IsNullOrEmpty(c)) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var upd = conn.Prepare("UPDATE gallery_user_tag_category SET color=? WHERE id=?"))
                    {
                        upd.BindText(1, c);
                        upd.BindInt64(2, categoryId);
                        upd.Step();
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryDeleteGalleryUserTagCategory(long categoryId)
        {
            if (!VpbSqlite3.IsAvailable || categoryId < 0) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var clr = conn.Prepare("UPDATE gallery_user_tag SET category_id=NULL WHERE category_id=?"))
                    {
                        clr.BindInt64(1, categoryId);
                        clr.Step();
                    }
                    using (var del = conn.Prepare("DELETE FROM gallery_user_tag_category WHERE id=?"))
                    {
                        del.BindInt64(1, categoryId);
                        del.Step();
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryAssignGalleryUserTagCategory(string tagName, long categoryId)
        {
            string n = NormalizeGalleryUserTagName(tagName);
            if (!VpbSqlite3.IsAvailable || string.IsNullOrEmpty(n)) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    long tagId = TryGetOrCreateGalleryUserTagId(conn, n);
                    if (tagId < 0) return false;
                    if (categoryId < 0)
                    {
                        using (var clr = conn.Prepare("UPDATE gallery_user_tag SET category_id=NULL WHERE tag_id=?"))
                        {
                            clr.BindInt64(1, tagId);
                            clr.Step();
                        }
                    }
                    else
                    {
                        using (var upd = conn.Prepare("UPDATE gallery_user_tag SET category_id=? WHERE tag_id=?"))
                        {
                            upd.BindInt64(1, categoryId);
                            upd.BindInt64(2, tagId);
                            upd.Step();
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryAssignGalleryUserTagCategoryBatch(IEnumerable<string> tagNames, long categoryId)
        {
            if (!VpbSqlite3.IsAvailable || tagNames == null) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    conn.ExecUtf8("BEGIN;");
                    try
                    {
                        foreach (string raw in tagNames)
                        {
                            string n = NormalizeGalleryUserTagName(raw);
                            if (string.IsNullOrEmpty(n)) continue;
                            long tagId = TryGetOrCreateGalleryUserTagId(conn, n);
                            if (tagId < 0) continue;
                            if (categoryId < 0)
                            {
                                using (var clr = conn.Prepare("UPDATE gallery_user_tag SET category_id=NULL WHERE tag_id=?"))
                                {
                                    clr.BindInt64(1, tagId);
                                    clr.Step();
                                }
                            }
                            else
                            {
                                using (var upd = conn.Prepare("UPDATE gallery_user_tag SET category_id=? WHERE tag_id=?"))
                                {
                                    upd.BindInt64(1, categoryId);
                                    upd.BindInt64(2, tagId);
                                    upd.Step();
                                }
                            }
                        }
                        conn.ExecUtf8("COMMIT;");
                    }
                    catch
                    {
                        try { conn.ExecUtf8("ROLLBACK;"); } catch { }
                        return false;
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal sealed class UserTagDisplayOrder
        {
            internal string Category;
            internal int CategoryPosition;
            internal int TagPosition;
        }

        internal static bool TryReadUserTagDisplayOrder(Dictionary<string, UserTagDisplayOrder> rows)
        {
            rows.Clear();
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var stmt = conn.Prepare(
                        "SELECT t.name, c.name, COALESCE(co.position,2147483647), COALESCE(o.position,2147483647) FROM gallery_user_tag t " +
                        "LEFT JOIN gallery_user_tag_category c ON c.id=t.category_id LEFT JOIN gallery_user_tag_category_order co ON co.category_id=c.id " +
                        "LEFT JOIN gallery_user_tag_order o ON o.tag_id=t.tag_id WHERE c.id IS NOT NULL OR o.tag_id IS NOT NULL"))
                    {
                        int rc;
                        while ((rc = stmt.Step()) == VpbSqlite3.SqliteRow)
                            rows[stmt.ColumnText(0)] = new UserTagDisplayOrder { Category = stmt.ColumnText(1), CategoryPosition = (int)stmt.ColumnInt64(2), TagPosition = (int)stmt.ColumnInt64(3) };
                        return rc == VpbSqlite3.SqliteDone;
                    }
                }
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB] Could not read tag display order: " + ex.Message); return false; }
        }

        internal static bool TrySetUserTagDisplayOrder(bool category, string name, int position)
        {
            if (string.IsNullOrEmpty(name) || position < 0) return false;
            string table = category ? "gallery_user_tag_category_order" : "gallery_user_tag_order";
            string idColumn = category ? "category_id" : "tag_id";
            string source = category ? "SELECT id FROM gallery_user_tag_category WHERE name=?" : "SELECT tag_id AS id FROM gallery_user_tag WHERE name=?";
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var stmt = conn.Prepare(position == int.MaxValue
                        ? "DELETE FROM " + table + " WHERE " + idColumn + "=(" + source + ")"
                        : "INSERT OR REPLACE INTO " + table + "(" + idColumn + ",position) SELECT id, ? FROM (" + source + ")"))
                    {
                        if (position == int.MaxValue) stmt.BindText(1, name);
                        else
                        {
                            stmt.BindInt64(1, position);
                            stmt.BindText(2, name);
                        }
                        return stmt.Step() == VpbSqlite3.SqliteDone;
                    }
                }
            }
            catch (Exception ex) { LogUtil.LogWarning("[VPB] Could not save tag display order for " + name + ": " + ex.Message); return false; }
        }

        internal static bool TryReadGalleryUserTagColorMap(Dictionary<string, string> mapOut)
        {
            mapOut?.Clear();
            if (!VpbSqlite3.IsAvailable || mapOut == null) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var stmt = conn.Prepare(
                        "SELECT gt.name, c.color FROM gallery_user_tag gt " +
                        "INNER JOIN gallery_user_tag_category c ON c.id=gt.category_id"))
                    {
                        while (stmt.Step() == VpbSqlite3.SqliteRow)
                        {
                            string name = stmt.ColumnText(0) ?? "";
                            string color = stmt.ColumnText(1) ?? "";
                            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(color)) continue;
                            mapOut[name] = color;
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }

        internal static bool TryReadGalleryUserTagCategoryAssignments(Dictionary<string, long> mapOut)
        {
            mapOut?.Clear();
            if (!VpbSqlite3.IsAvailable || mapOut == null) return false;
            try
            {
                using (var conn = new VpbSqlite3.Connection(DbPath))
                {
                    EnsureSchema(conn);
                    using (var stmt = conn.Prepare("SELECT name, category_id FROM gallery_user_tag WHERE category_id IS NOT NULL"))
                    {
                        while (stmt.Step() == VpbSqlite3.SqliteRow)
                        {
                            string name = stmt.ColumnText(0) ?? "";
                            if (string.IsNullOrEmpty(name)) continue;
                            mapOut[name] = stmt.ColumnInt64(1);
                        }
                    }
                }
                return true;
            }
            catch { return false; }
        }
    }
}
