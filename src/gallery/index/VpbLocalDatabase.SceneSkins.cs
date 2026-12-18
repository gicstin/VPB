using System;
using System.Collections.Generic;

namespace VPB
{
    internal sealed class SceneAtomRow
    {
        public string ScenePath;
        public string AtomId;
        public int Start;
        public int End;
        public string Character;
        public int Gender;
        public Dictionary<string, string> Fps;
        public string SkinPreset;
    }

    internal sealed class PresetFpRow
    {
        public string InternalPath;
        public string Kind;
        public string Fp;
    }

    internal sealed class SceneExtractCardRow
    {
        public string Fp;
        public string PkgUid;
        public string ScenePath;
        public string AtomId;
        public int Gender;
        public int UseCount;
    }

    internal static partial class VpbLocalDatabase
    {
        private static volatile bool s_sceneExtractSchemaReady;

        // Runs once per session: drops the earlier skin-only tables and creates the current ones.
        internal static void EnsureSceneExtractSchema(VpbSqlite3.Connection conn)
        {
            if (conn == null || s_sceneExtractSchemaReady) return;
            conn.ExecUtf8(
                "DROP TABLE IF EXISTS scene_skin;" +
                "DROP TABLE IF EXISTS scene_skin_pkg;" +
                "CREATE TABLE IF NOT EXISTS scene_scan_pkg (" +
                "pkg_uid TEXT PRIMARY KEY," +
                "var_size INTEGER NOT NULL," +
                "var_mtime INTEGER NOT NULL," +
                "version INTEGER NOT NULL);" +
                "CREATE TABLE IF NOT EXISTS scene_atom (" +
                "pkg_uid TEXT NOT NULL," +
                "scene_path TEXT NOT NULL," +
                "atom_id TEXT NOT NULL," +
                "atom_start INTEGER NOT NULL," +
                "atom_end INTEGER NOT NULL," +
                "character TEXT NOT NULL," +
                "gender INTEGER NOT NULL," +
                "PRIMARY KEY(pkg_uid, scene_path, atom_id));" +
                "CREATE TABLE IF NOT EXISTS scene_atom_fp (" +
                "pkg_uid TEXT NOT NULL," +
                "scene_path TEXT NOT NULL," +
                "atom_id TEXT NOT NULL," +
                "kind TEXT NOT NULL," +
                "fp TEXT NOT NULL," +
                "payload TEXT NOT NULL," +
                "PRIMARY KEY(pkg_uid, scene_path, atom_id, kind));" +
                "CREATE INDEX IF NOT EXISTS idx_scene_atom_fp_kind ON scene_atom_fp(kind, fp);" +
                "CREATE TABLE IF NOT EXISTS preset_fp (" +
                "pkg_uid TEXT NOT NULL," +
                "internal_path TEXT NOT NULL," +
                "kind TEXT NOT NULL," +
                "fp TEXT NOT NULL," +
                "PRIMARY KEY(pkg_uid, internal_path));" +
                "CREATE INDEX IF NOT EXISTS idx_preset_fp_kind ON preset_fp(kind, fp);");
            s_sceneExtractSchemaReady = true;
        }

        private static VpbSqlite3.Connection OpenSceneExtractConnection()
        {
            var conn = new VpbSqlite3.Connection(DbPath);
            try
            {
                EnsureSchema(conn);
                EnsureSceneExtractSchema(conn);
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        internal static bool TryLoadSceneScanStamps(Dictionary<string, long[]> into)
        {
            if (into == null || !VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare("SELECT pkg_uid,var_size,var_mtime,version FROM scene_scan_pkg"))
                {
                    while (st.Step() == VpbSqlite3.SqliteRow)
                        into[st.ColumnText(0)] = new[] { st.ColumnInt64(1), st.ColumnInt64(2), st.ColumnInt64(3) };
                }
                return true;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] stamp load failed: " + ex.Message);
                return false;
            }
        }

        // Packages holding scenes or Person presets; everything else has nothing to extract or to exclude against.
        internal static bool TryReadPackagesToScan(HashSet<string> into)
        {
            if (into == null || !VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare(
                    "SELECT DISTINCT pkg_uid FROM cat_mem WHERE category='Scenes' OR internal_path LIKE 'Custom/Atom/Person/%.vap'"))
                {
                    while (st.Step() == VpbSqlite3.SqliteRow) into.Add(st.ColumnText(0));
                }
                return true;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] package list failed: " + ex.Message);
                return false;
            }
        }

        // A package is filled over two passes (small scenes, then large); its stamp is written last, so an interrupted package is redone next run.
        internal static void TryWriteSceneScan(string pkgUid, bool replaceExisting, List<SceneAtomRow> atoms, List<PresetFpRow> presets, long[] stampSizeMtimeVersion)
        {
            if (string.IsNullOrEmpty(pkgUid) || !VpbSqlite3.IsAvailable) return;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                {
                    conn.ExecUtf8("BEGIN IMMEDIATE;");
                    try
                    {
                        if (replaceExisting) DeleteScenePackageRows(conn, pkgUid);
                        if (atoms != null && atoms.Count > 0) InsertSceneAtoms(conn, pkgUid, atoms);
                        if (presets != null && presets.Count > 0) InsertPresetFps(conn, pkgUid, presets);
                        if (stampSizeMtimeVersion != null)
                        {
                            using (var stamp = conn.Prepare(
                                "INSERT OR REPLACE INTO scene_scan_pkg(pkg_uid,var_size,var_mtime,version) VALUES(?,?,?,?)"))
                            {
                                stamp.BindText(1, pkgUid);
                                stamp.BindInt64(2, stampSizeMtimeVersion[0]);
                                stamp.BindInt64(3, stampSizeMtimeVersion[1]);
                                stamp.BindInt64(4, stampSizeMtimeVersion[2]);
                                stamp.Step();
                            }
                        }
                        conn.ExecUtf8("COMMIT;");
                    }
                    catch
                    {
                        try { conn.ExecUtf8("ROLLBACK;"); } catch { }
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] write failed for " + pkgUid + ": " + ex.Message);
            }
        }

        private static void InsertSceneAtoms(VpbSqlite3.Connection conn, string pkgUid, List<SceneAtomRow> atoms)
        {
            using (var ins = conn.Prepare(
                "INSERT OR REPLACE INTO scene_atom(pkg_uid,scene_path,atom_id,atom_start,atom_end,character,gender) VALUES(?,?,?,?,?,?,?)"))
            using (var insFp = conn.Prepare(
                "INSERT OR REPLACE INTO scene_atom_fp(pkg_uid,scene_path,atom_id,kind,fp,payload) VALUES(?,?,?,?,?,?)"))
            {
                for (int i = 0; i < atoms.Count; i++)
                {
                    SceneAtomRow a = atoms[i];
                    ins.BindText(1, pkgUid);
                    ins.BindText(2, a.ScenePath);
                    ins.BindText(3, a.AtomId);
                    ins.BindInt64(4, a.Start);
                    ins.BindInt64(5, a.End);
                    ins.BindText(6, a.Character ?? "");
                    ins.BindInt64(7, a.Gender);
                    ins.Step();
                    ins.Reset();
                    foreach (KeyValuePair<string, string> kv in a.Fps)
                    {
                        insFp.BindText(1, pkgUid);
                        insFp.BindText(2, a.ScenePath);
                        insFp.BindText(3, a.AtomId);
                        insFp.BindText(4, kv.Key);
                        insFp.BindText(5, kv.Value);
                        // Only skins are stored inline; other kinds are re-read from the scene by atom range on click.
                        insFp.BindText(6, kv.Key == VPB.src.util.PresetFingerprint.Skin ? (a.SkinPreset ?? "") : "");
                        insFp.Step();
                        insFp.Reset();
                    }
                }
            }
        }

        private static void InsertPresetFps(VpbSqlite3.Connection conn, string pkgUid, List<PresetFpRow> presets)
        {
            using (var ins = conn.Prepare("INSERT OR REPLACE INTO preset_fp(pkg_uid,internal_path,kind,fp) VALUES(?,?,?,?)"))
            {
                for (int i = 0; i < presets.Count; i++)
                {
                    ins.BindText(1, pkgUid);
                    ins.BindText(2, presets[i].InternalPath);
                    ins.BindText(3, presets[i].Kind);
                    ins.BindText(4, presets[i].Fp);
                    ins.Step();
                    ins.Reset();
                }
            }
        }

        private static void DeleteScenePackageRows(VpbSqlite3.Connection conn, string pkgUid)
        {
            string[] tables = { "scene_atom", "scene_atom_fp", "preset_fp", "scene_scan_pkg" };
            for (int i = 0; i < tables.Length; i++)
            {
                using (var del = conn.Prepare("DELETE FROM " + tables[i] + " WHERE pkg_uid=?"))
                {
                    del.BindText(1, pkgUid);
                    del.Step();
                }
            }
        }

        // Drops rows of packages that left the library: absent from this scan's snapshot and from the package index, so a partial snapshot cannot wipe rows.
        internal static int TryPruneScenePackages(HashSet<string> livePackages)
        {
            if (livePackages == null || !VpbSqlite3.IsAvailable) return 0;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                {
                    var stale = new List<string>();
                    using (var st = conn.Prepare("SELECT s.pkg_uid FROM scene_scan_pkg s WHERE NOT EXISTS (SELECT 1 FROM pkg p WHERE p.uid=s.pkg_uid)"))
                    {
                        while (st.Step() == VpbSqlite3.SqliteRow)
                        {
                            string uid = st.ColumnText(0);
                            if (!livePackages.Contains(uid)) stale.Add(uid);
                        }
                    }
                    if (stale.Count == 0) return 0;
                    conn.ExecUtf8("BEGIN IMMEDIATE;");
                    try
                    {
                        for (int i = 0; i < stale.Count; i++) DeleteScenePackageRows(conn, stale[i]);
                        conn.ExecUtf8("COMMIT;");
                    }
                    catch
                    {
                        try { conn.ExecUtf8("ROLLBACK;"); } catch { }
                        throw;
                    }
                    return stale.Count;
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] prune failed: " + ex.Message);
                return 0;
            }
        }

        // One card per distinct fingerprint that no packaged preset of the same kind already has.
        internal static bool TryReadSceneExtractCards(string kind, List<SceneExtractCardRow> into)
        {
            if (into == null || string.IsNullOrEmpty(kind) || !VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare(
                    "SELECT f.fp,f.pkg_uid,f.scene_path,f.atom_id,a.gender FROM scene_atom_fp f " +
                    "JOIN scene_atom a ON a.pkg_uid=f.pkg_uid AND a.scene_path=f.scene_path AND a.atom_id=f.atom_id " +
                    "WHERE f.kind=? AND NOT EXISTS (SELECT 1 FROM preset_fp p WHERE p.kind=f.kind AND p.fp=f.fp) " +
                    "ORDER BY f.fp,f.pkg_uid,f.scene_path,f.atom_id"))
                {
                    st.BindText(1, kind);
                    SceneExtractCardRow current = null;
                    while (st.Step() == VpbSqlite3.SqliteRow)
                    {
                        string fp = st.ColumnText(0);
                        if (current != null && current.Fp == fp)
                        {
                            current.UseCount++;
                            continue;
                        }
                        current = new SceneExtractCardRow
                        {
                            Fp = fp,
                            PkgUid = st.ColumnText(1),
                            ScenePath = st.ColumnText(2),
                            AtomId = st.ColumnText(3),
                            Gender = (int)st.ColumnInt64(4),
                            UseCount = 1
                        };
                        into.Add(current);
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] card read failed for " + kind + ": " + ex.Message);
                return false;
            }
        }

        // Person atoms of one scene as the scan recorded them; empty when the package has not been scanned yet.
        internal static bool TryReadSceneAtoms(string pkgUid, string scenePath, List<SceneExtractCardRow> into)
        {
            if (into == null || !VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare("SELECT atom_id,character,gender FROM scene_atom WHERE pkg_uid=? AND scene_path=? ORDER BY atom_start"))
                {
                    st.BindText(1, pkgUid);
                    st.BindText(2, scenePath);
                    while (st.Step() == VpbSqlite3.SqliteRow)
                        into.Add(new SceneExtractCardRow { PkgUid = pkgUid, ScenePath = scenePath, AtomId = st.ColumnText(0), Fp = st.ColumnText(1), Gender = (int)st.ColumnInt64(2) });
                }
                return true;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Contents] scene atom list failed for " + pkgUid + ":/" + scenePath + ": " + ex.Message);
                return false;
            }
        }

        // Scene skins (owner package, payload) that belong to this package or name its family in a texture path.
        internal static bool TryReadSkinPayloadsMentioning(string pkgUid, List<KeyValuePair<string, string>> into, int limit)
        {
            if (into == null || string.IsNullOrEmpty(pkgUid) || !VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare("SELECT pkg_uid,payload FROM scene_atom_fp WHERE kind='skin' AND (pkg_uid=? OR payload LIKE ? ESCAPE '\\') LIMIT ?"))
                {
                    st.BindText(1, pkgUid);
                    st.BindText(2, "%" + EscapeLike(VPB.src.util.PresetFingerprint.PackageFamily(pkgUid)) + ".%");
                    st.BindInt64(3, limit);
                    while (st.Step() == VpbSqlite3.SqliteRow) into.Add(new KeyValuePair<string, string>(st.ColumnText(0), st.ColumnText(1)));
                }
                return true;
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.Contents] skin payload lookup failed for " + pkgUid + ": " + ex.Message);
                return false;
            }
        }

        internal static bool TryReadSceneAtomRange(string pkgUid, string scenePath, string atomId, out int start, out int end)
        {
            start = end = -1;
            if (!VpbSqlite3.IsAvailable) return false;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare("SELECT atom_start,atom_end FROM scene_atom WHERE pkg_uid=? AND scene_path=? AND atom_id=?"))
                {
                    st.BindText(1, pkgUid);
                    st.BindText(2, scenePath);
                    st.BindText(3, atomId);
                    if (st.Step() != VpbSqlite3.SqliteRow) return false;
                    start = (int)st.ColumnInt64(0);
                    end = (int)st.ColumnInt64(1);
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] atom range read failed for " + pkgUid + ":/" + scenePath + "#" + atomId + ": " + ex.Message);
                return false;
            }
        }

        internal static string TryReadSceneExtractPayload(string pkgUid, string scenePath, string atomId, string kind)
        {
            if (!VpbSqlite3.IsAvailable) return null;
            try
            {
                using (var conn = OpenSceneExtractConnection())
                using (var st = conn.Prepare(
                    "SELECT payload FROM scene_atom_fp WHERE pkg_uid=? AND scene_path=? AND atom_id=? AND kind=?"))
                {
                    st.BindText(1, pkgUid);
                    st.BindText(2, scenePath);
                    st.BindText(3, atomId);
                    st.BindText(4, kind);
                    if (st.Step() == VpbSqlite3.SqliteRow) return st.ColumnText(0);
                }
            }
            catch (Exception ex)
            {
                LogUtil.LogWarning("[VPB.SceneExtract] payload read failed for " + pkgUid + ":/" + scenePath + "#" + atomId + ": " + ex.Message);
            }
            return null;
        }
    }
}
