using System;
using System.Collections.Generic;
using System.IO;
using Valve.Newtonsoft.Json.Linq;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LookapediaDataPackTests
    {
        public LookapediaDataPackTests(VamFixture vam) { }

        private static string Read(VpbSqlite3.Connection conn, string query)
        {
            using (var stmt = conn.Prepare(query))
            {
                Assert.Equal(VpbSqlite3.SqliteRow, stmt.Step());
                return stmt.ColumnText(0);
            }
        }

        private static string Catalog(string filenames = "Author.Preset.2.var\nAuthor.Other.1.var")
        {
            return new JArray(new JObject {
                ["id"] = "00000000-0000-0000-0000-000000000001", ["this_looks_like"] = "Subject",
                ["creator"] = "Author", ["hub_look_name"] = "[Look] Pretty\tPreset", ["category"] = "Gaming",
                ["type"] = "Free", ["hub_resource_id"] = JValue.CreateNull(), ["hub_link"] = "https://hub.virtamate.com/resources/preset.123/",
                ["hub_first_release"] = "2025-01-01", ["hub_last_update"] = JValue.CreateNull(),
                ["var_file"] = filenames, ["hub_tags"] = new JArray("One|Two"), ["lap_tags"] = new JArray("Game")
            }).ToString();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Version14MigratesWithoutReplacingCatalogOrUserData(bool previouslyDownloaded)
        {
            using (var install = new TempInstall("lap_upgrade"))
            {
                string seed = new DataPackFixture("lookapedia").WithEntry(7, subject: "Existing", title: "Preset").WriteTo(install.PathTo("seed.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", seed, out _, out _, out string error), error);
                Assert.True(VpbLocalDatabase.TryEnsureGalleryUserTagInVocabulary("mine", out _));
                using (var old = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    old.ExecUtf8("DROP TABLE datapack_fetch; DELETE FROM meta WHERE k='schema_migration:lookapedia_update_v15';" +
                        "UPDATE meta SET v='14' WHERE k='schema_version';");
                    if (previouslyDownloaded) old.ExecUtf8("UPDATE datapack SET sync_utc=12345 WHERE pack_id='lookapedia';");
                }

                Assert.Equal(!previouslyDownloaded, VpbLocalDatabase.ClaimLookapediaFetch(false));
                Assert.False(VpbLocalDatabase.ClaimLookapediaFetch(false));
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(true));
                using (var migrated = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    Assert.Equal("15", Read(migrated, "SELECT v FROM meta WHERE k='schema_version'"));
                    Assert.Equal("Existing", Read(migrated, "SELECT subject FROM datapack_entry WHERE entry_id=7"));
                    Assert.Equal("mine", Read(migrated, "SELECT name FROM gallery_user_tag WHERE name='mine'"));
                    if (previouslyDownloaded) Assert.Equal("12345", Read(migrated, "SELECT first_attempt_utc FROM datapack_fetch"));
                }
            }
        }

        [Fact]
        public void FailedMigrationCanRetryWithoutAdvertisingVersion15()
        {
            using (var install = new TempInstall("lap_retry"))
            using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
            {
                conn.ExecUtf8("CREATE TABLE meta(k TEXT PRIMARY KEY,v TEXT); INSERT INTO meta VALUES('schema_version','14');" +
                    "CREATE TABLE datapack(pack_id TEXT,sync_utc INTEGER);" +
                    "CREATE TRIGGER fail_stamp BEFORE INSERT ON meta WHEN NEW.k='schema_migration:lookapedia_update_v15' BEGIN SELECT RAISE(ABORT,'fail'); END;");
                Assert.Throws<InvalidOperationException>(() => VpbLocalDatabase.EnsureLookapediaUpdateSchema(conn));
                Assert.Equal("14", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
                Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM sqlite_master WHERE name='datapack_fetch'"));
                conn.ExecUtf8("BEGIN; INSERT INTO meta VALUES('caller_owns','1');");
                Assert.Throws<InvalidOperationException>(() => VpbLocalDatabase.EnsureLookapediaUpdateSchema(conn));
                Assert.True(conn.InTransaction);
                Assert.Equal("1", Read(conn, "SELECT v FROM meta WHERE k='caller_owns'"));
                conn.ExecUtf8("ROLLBACK;");
                conn.ExecUtf8("DROP TRIGGER fail_stamp;");
                VpbLocalDatabase.EnsureLookapediaUpdateSchema(conn);
                VpbLocalDatabase.EnsureLookapediaUpdateSchema(conn);
                Assert.Equal("15", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
            }
        }

        [Fact]
        public void MissingFetchHistoryRollsBackVersionAndMarker()
        {
            using (var install = new TempInstall("lap_history"))
            using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
            {
                conn.ExecUtf8("CREATE TABLE meta(k TEXT PRIMARY KEY,v TEXT); INSERT INTO meta VALUES('schema_version','14');" +
                    "CREATE TABLE datapack(pack_id TEXT PRIMARY KEY,sync_utc INTEGER); INSERT INTO datapack VALUES('lookapedia',123);" +
                    "CREATE TABLE datapack_fetch(pack_id TEXT PRIMARY KEY, first_attempt_utc INTEGER NOT NULL);" +
                    "CREATE TRIGGER skip_fetch BEFORE INSERT ON datapack_fetch BEGIN SELECT RAISE(IGNORE); END;");
                Assert.Throws<InvalidOperationException>(() => VpbLocalDatabase.EnsureLookapediaUpdateSchema(conn));
                Assert.Equal("14", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
                Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM meta WHERE k='schema_migration:lookapedia_update_v15'"));
                Assert.Equal("123", Read(conn, "SELECT sync_utc FROM datapack"));
            }
        }

        [Fact]
        public void LiveSnapshotSurvivesStartupSeedAndFailedReplacement()
        {
            using (var install = new TempInstall("lap_import"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                string live = install.PathTo("live.tsv");
                string seed = new DataPackFixture("lookapedia").WithEntry(1, subject: "Old").WriteTo(install.PathTo("seed.tsv"));
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog() }, 1, seed, live);
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", live, out _, out _, out string error, true), error);
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", seed, out _, out _, out error), error);
                File.WriteAllText(live, File.ReadAllText(live).Replace("#entry_count=1", "#entry_count=2"));
                Assert.False(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", live, out _, out _, out _, true));

                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    Assert.Equal("Subject", Read(conn, "SELECT subject FROM datapack_entry"));
                    Assert.Equal("123", Read(conn, "SELECT resource_id FROM datapack_entry"));
                    Assert.Equal("2", Read(conn, "SELECT COUNT(*) FROM datapack_var WHERE exact=1"));
                    Assert.Equal("1", Read(conn, "SELECT COUNT(*) FROM datapack_ident WHERE ident_key='author|prettypreset'"));
                    Assert.Equal("1", Read(conn, "SELECT COUNT(*) FROM datapack_tag WHERE ns='lap' AND tag='game'"));
                    Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM datapack_tag WHERE tag='two'"));
                    Assert.Equal("1", Read(conn, "SELECT COUNT(*) FROM datapack WHERE sync_utc>0"));
                }
                Assert.True(VpbLocalDatabase.TryRemoveDataPack("lookapedia"));
                Assert.False(VpbLocalDatabase.ClaimLookapediaFetch(false));
            }
        }

        [Theory]
        [InlineData(3)]
        [InlineData(4)]
        public void FailedRelinkRestoresBothCatalogsAndTheirMatches(int rejectedKind)
        {
            using (var install = new TempInstall("lap_link_rollback"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Pretty_Dress.1'),('Author.Otherword.1');");
                string hub = new DataPackFixture("hubtags")
                    .WithEntry(1, category: "Looks", identKeys: "author|pretty")
                    .WithEntry(2, category: "Looks", identKeys: "author|otherwordextended").WriteTo(install.PathTo("hub.tsv"));
                string old = new DataPackFixture("lookapedia").WithEntry(7, creator: "Author", subject: "Original", vars: "author.pretty_dress:1:1").WriteTo(install.PathTo("old.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out string error), error);
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", old, out _, out _, out error, true), error);
                const string signature = "SELECT group_concat(pack_id||'/'||pkg_uid||'/'||entry_id||'/'||match_kind) FROM " +
                    "(SELECT pack_id,pkg_uid,entry_id,match_kind FROM datapack_link ORDER BY pack_id,pkg_uid,entry_id)";
                string before;
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    before = Read(conn, signature);
                    Assert.Contains("hubtags/Author.Otherword.1/2/4", before);
                    Assert.Contains("lookapedia/Author.Pretty_Dress.1/7/1", before);
                    conn.ExecUtf8("CREATE TRIGGER fail_link BEFORE INSERT ON datapack_link WHEN NEW.match_kind=" + rejectedKind +
                        " OR (NEW.pack_id='lookapedia' AND NEW.entry_id=7) BEGIN SELECT RAISE(ABORT,'link failed'); END;");
                }
                string live = install.PathTo("new.tsv");
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog() }, 1, null, live);
                HeadlessVam.ClearLog();
                Assert.False(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", live, out _, out _, out error, true));
                string log = HeadlessVam.LogDump();
                Assert.Contains("link failed", log);
                Assert.Contains("stage=rebuild package links", log);
                Assert.Contains("rollback=succeeded", log);
                Assert.False(VpbLocalDatabase.TryRelinkDataPack("lookapedia", out _, true));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    Assert.Equal(before, Read(conn, signature));
                    conn.ExecUtf8("BEGIN IMMEDIATE; UPDATE pkg SET psize=246 WHERE uid='Author.Pretty_Dress.1';");
                    VpbLocalDatabase.RefreshDataPackLinksAfterIndexChange(conn);
                    conn.ExecUtf8("COMMIT;");
                    Assert.Equal("246", Read(conn, "SELECT psize FROM pkg WHERE uid='Author.Pretty_Dress.1'"));
                    Assert.Equal(before, Read(conn, signature));
                    Assert.Equal("Original", Read(conn, "SELECT subject FROM datapack_entry WHERE pack_id='lookapedia'"));
                }
            }
        }

        [Fact]
        public void SubjectFiltersRequireWholePackageEvidenceAfterRelink()
        {
            using (var install = new TempInstall("lap_strict_links"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES ('Author.Gilga#147.2'),('Author.Gilga#150.1')," +
                        "('Author.Jenny.1'),('Author.Jenny_Tortuga.1'),('Author.BPRTS_Zombie.1')," +
                        "('Author.Listed.1'),('Author.Listed.2'),('Author.Hub_File.1'),('Author.Conflict.1')," +
                        "('Two Words.æon_look.1'),('Two_Words.æon_look.1');");
                string catalog = new DataPackFixture("lookapedia")
                    .WithEntry(1, "Gilga#150", "Author", "Miniloona", identKeys: "author|gilga")
                    .WithEntry(2, "Gilga#154", "Author", "Susu", identKeys: "author|gilga")
                    .WithEntry(3, "Jenny Tortuga", "Author", "Jenna Ortega", identKeys: "author|jenny")
                    .WithEntry(4, "BPRTS Sweet Fox", "Author", "Sweetie Fox", identKeys: "author|bprts")
                    .WithEntry(5, "BPRTS SkyVox", "Author", "Skylar Vox", identKeys: "author|bprts")
                    .WithEntry(6, "Jenny", "Author", "Listed subject", vars: "author.listed:2:1")
                    .WithEntry(7, "Unlisted", "Author", "Hub subject")
                    .WithEntry(8, "Conflict", "Author", "First subject")
                    .WithEntry(9, "Conflict", "Author", "Second subject")
                    .WithEntry(10, "Æon Look", "Two Words", "Whole title")
                    .WriteTo(install.PathTo("looks.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", catalog, out _, out _, out string error, true), error);
                string hub = new DataPackFixture("hubtags")
                    .WithEntry(123, "BPRTS", "Author", vars: "author.hub_file:1:1", identKeys: "author|bprts")
                    .WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    conn.ExecUtf8("UPDATE datapack_entry SET resource_id='123' WHERE pack_id='lookapedia' AND entry_id=7;" +
                        "INSERT INTO datapack_link VALUES('lookapedia','Author.Gilga#147.2',2,3);");
                }
                Assert.True(VpbLocalDatabase.TryRelinkDataPack("lookapedia", out _, true));
                const string links = "SELECT group_concat(uid,';') FROM (SELECT pkg_uid||'/'||entry_id AS uid " +
                    "FROM datapack_link WHERE pack_id='lookapedia' ORDER BY pkg_uid,entry_id)";
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("Author.Gilga#150.1/1;Author.Hub_File.1/7;Author.Jenny_Tortuga.1/3;Author.Listed.1/6;Author.Listed.2/6;Two Words.æon_look.1/10", Read(conn, links));
                Assert.True(VpbLocalDatabase.TryRemoveDataPack("hubtags"));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("Author.Gilga#150.1/1;Author.Jenny_Tortuga.1/3;Author.Listed.1/6;Author.Listed.2/6;Two Words.æon_look.1/10", Read(conn, links));
            }
        }

        [Fact]
        public void GilgameshNumberedLookMatchesItsFullPackageNumber()
        {
            using (var install = new TempInstall("lap_numbered_look"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES ('GilgameshVR.#150.3'),('GilgameshVR.Gilga#147.2')," +
                        "('GilgameshVR.#15.1'),('GilgameshVR.#1500.1'),('GilgameshVR.#151.1'),('Other.#150.3')," +
                        "('GilgameshVR.154.2'),('Other.Moon_Lily.1'),('Other.Raven_Preset.2')," +
                        "('Other.Night_Rose_Blue.1'),('Other.Night_Rose_Red.2'),('Other.Moon_Lily_7.2');");
                string catalog = new DataPackFixture("lookapedia")
                    .WithEntry(1, "Gilga#150", "GilgameshVR", "Miniloona")
                    .WithEntry(2, "Gilga#154", "GilgameshVR", "Susu")
                    .WithEntry(3, "Gilga#150", "Third", "Another look")
                    .WithEntry(4, "Gilga#150 Remix", "GilgameshVR", "Remix")
                    .WithEntry(5, "Gilga#151", "GilgameshVR", "Different file", vars: "gilgameshvr.other:1:1")
                    .WithEntry(6, "Moon Lily Deluxe", "Other", "Lily")
                    .WithEntry(7, "Raven Look", "Other", "Raven")
                    .WithEntry(8, "Night Rose", "Other", "Ambiguous")
                    .WithEntry(9, "Gilga#150", "Third", "Wrong creator", vars: "other.#150:3:1")
                    .WriteTo(install.PathTo("numbered.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("lookapedia", catalog, out _, out _, out string error, true), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("GilgameshVR.#150.3/1;GilgameshVR.154.2/2;Other.Moon_Lily.1/6;Other.Raven_Preset.2/7",
                        Read(conn, "SELECT group_concat(match,';') FROM (SELECT pkg_uid||'/'||entry_id AS match FROM datapack_link " +
                            "WHERE pack_id='lookapedia' ORDER BY pkg_uid)"));
            }
        }

        [Fact]
        public void PartialTitlesOnlyUseEvidenceThatIdentifiesTheCreatorsLook()
        {
            var names = new VpbLookPackageNames();
            foreach (string uid in new[] { "Author.22.1", "Author.80.3", "Author.Night_Rose_Hair.1",
                "Author.Moon_Amber.1", "Author.Amber_Dusk.1", "Author.Electra.2", "Author.Miela.1" })
                names.Add(uid, "Author");

            Assert.Null(names.Find("Author", "Alice age 22", out _));
            Assert.Null(names.Find("Author", "Night Rose", out _));
            Assert.Null(names.Find("Author", "Moon Amber Dusk", out _));
            Assert.Null(names.Find("Other", "Shapers Model 80", out _));
            Assert.Equal("80", names.Find("Author", "Shapers Model 80", out _));
            Assert.Equal("Electra", names.Find("Author", "JG aka Electra / request", out _));
            Assert.Equal("Miela", names.Find("Author", "Mary Qu33n aka Miela - Model", out _));
        }

        [Fact]
        public void OversizedResponseChunkIsRejectedBeforeAnyOfItsBytesAreSaved()
        {
            using (var body = new MemoryStream())
            {
                var chunk = new byte[32768];
                for (int i = 0; i < 128; i++)
                    Assert.True(VpbLookapediaUpdate.TryAppendResponse(body, chunk, chunk.Length));
                Assert.False(VpbLookapediaUpdate.TryAppendResponse(body, chunk, 1));
                Assert.Equal(4L * 1024 * 1024, body.Length);
            }
        }

        [Fact]
        public void UpdatedLookReclassifiesAnUnsearchedSceneThroughTheHubResource()
        {
            using (var install = new TempInstall("lap_scene_filter"))
            {
                const string uid = "Author.Preset.2";
                var filter = GalleryPanel.SceneHubSubfilter.All & ~GalleryPanel.SceneHubSubfilter.HubLooks;
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Preset.2');");
                string hub = new DataPackFixture("hubtags").WithEntry(123, category: "Looks").WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out string error), error);
                VpbDataPackService.BumpStatusRevision();
                Assert.True(VpbLocalDatabase.TryGetSceneHubBucketMasks(out var masks));
                Assert.True(VpbLocalDatabase.PassesSceneHubSubfilterMask(filter, masks, uid));
                string live = install.PathTo("new.tsv");
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog() }, 1, null, live);
                VpbDataPackService.ApplyLookapediaDownload(live);
                Assert.True(VpbLocalDatabase.TryGetSceneHubBucketMasks(out masks));
                Assert.False(VpbLocalDatabase.PassesSceneHubSubfilterMask(filter, masks, uid));
            }
        }

        [Fact]
        public void ForcedRefreshReplacesUnchangedCatalogAndRollsBackAFailedRebuild()
        {
            using (var install = new TempInstall("lap_clear_cache"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                string live = install.PathTo("catalog.tsv");
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog() }, 1, null, live);
                VpbDataPackService.ApplyLookapediaDownload(live);
                Assert.True(VpbLocalDatabase.TryEnsureGalleryUserTagInVocabulary("mine", out _));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    conn.ExecUtf8("UPDATE datapack_entry SET subject='old' WHERE pack_id='lookapedia';" +
                        "INSERT INTO datapack_tag(pack_id,entry_id,ns,tag) VALUES('lookapedia',1,'lap','stale');");
                    VpbDataPackService.ApplyLookapediaDownload(live);
                    const string subject = "SELECT subject FROM datapack_entry WHERE pack_id='lookapedia'";
                    Assert.Equal("old", Read(conn, subject));
                    conn.ExecUtf8("CREATE TRIGGER fail_rebuild BEFORE INSERT ON datapack_entry BEGIN SELECT RAISE(ABORT,'failed rebuild'); END;");
                    Assert.Throws<InvalidOperationException>(() => VpbDataPackService.ApplyLookapediaDownload(live, true));
                    Assert.Equal("old", Read(conn, subject));
                    conn.ExecUtf8("DROP TRIGGER fail_rebuild;");
                    VpbDataPackService.ApplyLookapediaDownload(live, true);
                    Assert.Equal("Subject", Read(conn, subject));
                    Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM datapack_tag WHERE tag='stale'"));
                    Assert.Equal("mine", Read(conn, "SELECT name FROM gallery_user_tag WHERE name='mine'"));
                }
                Assert.False(VpbLocalDatabase.ClaimLookapediaFetch(false));
            }
        }

        [Fact]
        public void DownloadedVarFilenameRetainsTheLookNumberAcrossPackageUpgrades()
        {
            using (var install = new TempInstall("lap_newer_var"))
            {
                Assert.True(VpbLocalDatabase.ClaimLookapediaFetch(false));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.#150.3'),('Author.#147.150'),('Other.#150.1');");
                string live = install.PathTo("snapshot.tsv");
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog("Author.#150.1.var") }, 1, null, live);
                VpbDataPackService.ApplyLookapediaDownload(live);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("Author.#150.3", Read(conn,
                        "SELECT group_concat(pkg_uid) FROM datapack_link WHERE pack_id='lookapedia'"));
            }
        }

        [Fact]
        public void VarLinksUseTheFilenameAndRetainTwoPartNumericNames()
        {
            using (var install = new TempInstall("lap_var_links"))
            {
                string path = install.PathTo("links.tsv");
                string page = Catalog("https://example.invalid/files/Author.My%20Look.3.var?download=1\nTwoPart.1.var\nAuthor.Other.latest.var\nhttps://example.invalid/A.Bad%0AName.1.var");
                VpbLookapediaCatalog.WriteSnapshot(new List<string> { page }, 1, null, path);
                using (var reader = new VpbDataPackReader())
                {
                    Assert.True(reader.Open(path, out string error), error);
                    Assert.True(reader.ReadEntry());
                    Assert.Equal(new[] { "author.my look", "twopart.1", "author.other" }, reader.VarKeys);
                    Assert.Equal(new[] { "3", "", "" }, reader.VarVersions);
                }
            }
        }

        [Fact]
        public void MissingRowsDuplicateIdsAndChangingCountsAreRejected()
        {
            using (var install = new TempInstall("lap_pages"))
            {
                string path = install.PathTo("snapshot.tsv");
                var one = JArray.Parse(Catalog());
                string duplicate = new JArray(one[0], one[0]).ToString();
                Assert.Throws<InvalidDataException>(() => VpbLookapediaCatalog.WriteSnapshot(new List<string> { duplicate }, 2, null, path));
                Assert.Throws<InvalidDataException>(() => VpbLookapediaCatalog.WriteSnapshot(new List<string> { Catalog() }, 2, null, path));
                Assert.False(File.Exists(path));
                Assert.Equal(501, VpbLookapediaCatalog.CheckRange("500-500/501", 500, 501));
                Assert.Throws<InvalidDataException>(() => VpbLookapediaCatalog.CheckRange("0-249/501", 0, 0));
                Assert.Throws<InvalidDataException>(() => VpbLookapediaCatalog.CheckRange("500-501/502", 500, 501));
            }
        }
    }
}
