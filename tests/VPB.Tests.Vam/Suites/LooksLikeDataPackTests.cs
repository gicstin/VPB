using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class LooksLikeDataPackTests
    {
        private const string Pack = VpbDataPackService.LooksLikePackId;
        private const string Marker = "schema_migration:looks_like_v15";

        public LooksLikeDataPackTests(VamFixture vam) { }

        private static string Read(VpbSqlite3.Connection conn, string query)
        {
            using (var stmt = conn.Prepare(query))
            {
                Assert.Equal(VpbSqlite3.SqliteRow, stmt.Step());
                return stmt.ColumnText(0);
            }
        }

        // Opening the database through any data pack call creates the full schema the tests insert into.
        private static void PrepareDatabase()
        {
            Assert.True(VpbLocalDatabase.TryRemoveDataPack(Pack));
        }

        private static string Shipped(TempInstall install, string name, string vars = "author.preset:2:1|author.other:1:1")
        {
            return new DataPackFixture(Pack)
                .WithEntry(1, "Pretty Preset", "Author", "Subject", "Gaming", vars, "hub:one|look:game|meta:category:gaming", "author|prettypreset", resourceId: "123")
                .WriteTo(install.PathTo(name));
        }

        private static string Fingerprint(VpbSqlite3.Connection conn, string packId)
        {
            var parts = new System.Text.StringBuilder();
            foreach (string table in new[] { "datapack", "datapack_entry", "datapack_tag", "datapack_var", "datapack_ident", "datapack_link" })
            {
                string columns = table == "datapack" ? "pack_version||'/'||content_hash||'/'||entry_count||'/'||source_url||'/'||attribution||'/'||sync_utc"
                    : table == "datapack_entry" ? "entry_id||'/'||subject||'/'||title||'/'||link"
                    : table == "datapack_tag" ? "entry_id||'/'||ns||'/'||tag"
                    : table == "datapack_var" ? "entry_id||'/'||var_key||'/'||exact"
                    : table == "datapack_ident" ? "entry_id||'/'||ident_key"
                    : "pkg_uid||'/'||entry_id||'/'||match_kind";
                parts.Append(table).Append('=').Append(Read(conn, "SELECT ifnull(group_concat(r,';'),'') FROM (SELECT " + columns +
                    " AS r FROM " + table + " WHERE pack_id='" + packId + "' ORDER BY 1)")).Append('\n');
            }
            return parts.ToString();
        }

        private static void SeedRetiredPack(TempInstall install, string packId, VpbSqlite3.Connection conn)
        {
            conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Preset.2');");
            string old = new DataPackFixture(packId)
                .WithHeaderLine("source_url", "https://example.invalid/old")
                .WithHeaderLine("attribution", "Old source")
                .WithEntry(7, "Preset", "Author", "Old Subject", "Gaming", "author.preset:2:1", "hub:one|look:old", "author|preset", resourceId: "123")
                .WithEntry(8, "Elsewhere", "Author", "Off Hub", "Gaming", "", "", "author|elsewhere")
                .WriteTo(install.PathTo(packId + ".tsv"));
            Assert.True(VpbLocalDatabase.TryApplyDataPackFile(packId, old, out _, out _, out string error), error);
            conn.ExecUtf8("UPDATE datapack SET sync_utc=1796749000 WHERE pack_id='" + packId + "';");
        }

        [Fact]
        public void RetiredPackIsRelabeledInPlaceThenReplacedByTheShippedList()
        {
            using (var install = new TempInstall("looks_relabel"))
            {
                PrepareDatabase();
                Assert.True(VpbLocalDatabase.TryEnsureGalleryUserTagInVocabulary("mine", out _));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    SeedRetiredPack(install, "retired", conn);
                    string before = Fingerprint(conn, "retired");
                    Assert.Contains("Author.Preset.2/7/1", before);
                    conn.ExecUtf8("DELETE FROM meta WHERE k='" + Marker + "';");
                    HeadlessVam.ClearLog();
                    VpbLocalDatabase.EnsureLooksLikeSchema(conn);
                    Assert.Contains("looks like migration committed | from=retired | to=" + Pack, HeadlessVam.LogDump());
                    Assert.Equal(before, Fingerprint(conn, Pack));
                    Assert.Equal("0", Read(conn, "SELECT (SELECT COUNT(*) FROM datapack WHERE pack_id='retired')+(SELECT COUNT(*) FROM datapack_entry WHERE pack_id='retired')" +
                        "+(SELECT COUNT(*) FROM datapack_link WHERE pack_id='retired')"));
                    Assert.Equal("1", Read(conn, "SELECT v FROM meta WHERE k='" + Marker + "'"));
                    Assert.Equal("15", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
                    Assert.Equal("mine", Read(conn, "SELECT name FROM gallery_user_tag WHERE name='mine'"));
                    HeadlessVam.ClearLog();
                    VpbLocalDatabase.EnsureLooksLikeSchema(conn);
                    Assert.DoesNotContain("looks like migration", HeadlessVam.LogDump());
                }

                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, Shipped(install, "shipped.tsv"), out _, out _, out string error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    Assert.Equal("Subject", Read(conn, "SELECT group_concat(subject) FROM datapack_entry WHERE pack_id='" + Pack + "'"));
                    Assert.Equal("||0", Read(conn, "SELECT source_url||'|'||attribution||'|'||sync_utc FROM datapack WHERE pack_id='" + Pack + "'"));
                    Assert.Equal("Author.Preset.2/1", Read(conn, "SELECT group_concat(pkg_uid||'/'||entry_id) FROM datapack_link WHERE pack_id='" + Pack + "'"));
                    Assert.Equal("ok", Read(conn, "PRAGMA integrity_check"));
                }
            }
        }

        [Fact]
        public void HubPacksAreNeverRelabeled()
        {
            using (var install = new TempInstall("looks_known"))
            {
                PrepareDatabase();
                string hub = new DataPackFixture(VpbDataPackService.HubTagsPackId).WithEntry(1, "Hub", "Author").WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(VpbDataPackService.HubTagsPackId, hub, out _, out _, out string error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    conn.ExecUtf8("DELETE FROM meta WHERE k='" + Marker + "';");
                    VpbLocalDatabase.EnsureLooksLikeSchema(conn);
                    Assert.Equal("1", Read(conn, "SELECT COUNT(*) FROM datapack WHERE pack_id='" + VpbDataPackService.HubTagsPackId + "'"));
                    Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM datapack WHERE pack_id='" + Pack + "'"));
                }
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnclearPackStateIsLeftUntouchedAndLogged(bool secondRetiredPack)
        {
            using (var install = new TempInstall("looks_unclear"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    SeedRetiredPack(install, "retired", conn);
                    string other = secondRetiredPack ? "other" : Pack;
                    string extra = new DataPackFixture(other).WithEntry(1, "Extra", "Author", "Extra").WriteTo(install.PathTo("extra.tsv"));
                    Assert.True(VpbLocalDatabase.TryApplyDataPackFile(other, extra, out _, out _, out string error), error);
                    conn.ExecUtf8("DELETE FROM meta WHERE k='" + Marker + "';");
                    string before = Fingerprint(conn, "retired") + Fingerprint(conn, other);
                    HeadlessVam.ClearLog();
                    VpbLocalDatabase.EnsureLooksLikeSchema(conn);
                    Assert.Contains("looks like migration left packs untouched", HeadlessVam.LogDump());
                    Assert.Equal(before, Fingerprint(conn, "retired") + Fingerprint(conn, other));
                    Assert.Equal("1", Read(conn, "SELECT v FROM meta WHERE k='" + Marker + "'"));
                }
            }
        }

        [Fact]
        public void FailedMigrationRollsBackTheRelabelAndVersion()
        {
            using (var install = new TempInstall("looks_retry"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    SeedRetiredPack(install, "retired", conn);
                    string before = Fingerprint(conn, "retired");
                    conn.ExecUtf8("UPDATE meta SET v='14' WHERE k='schema_version'; DELETE FROM meta WHERE k='" + Marker + "';" +
                        "CREATE TRIGGER fail_stamp BEFORE INSERT ON meta WHEN NEW.k='" + Marker + "' BEGIN SELECT RAISE(ABORT,'fail'); END;");
                    HeadlessVam.ClearLog();
                    Assert.Throws<InvalidOperationException>(() => VpbLocalDatabase.EnsureLooksLikeSchema(conn));
                    string log = HeadlessVam.LogDump();
                    Assert.Contains("looks like migration failed | stage=write migration metadata", log);
                    Assert.Contains("rollback=succeeded", log);
                    Assert.False(conn.InTransaction);
                    Assert.Equal("14", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
                    Assert.Equal(before, Fingerprint(conn, "retired"));
                    Assert.Equal("0", Read(conn, "SELECT COUNT(*) FROM datapack_entry WHERE pack_id='" + Pack + "'"));

                    conn.ExecUtf8("BEGIN; INSERT INTO meta VALUES('caller_owns','1');");
                    Assert.Throws<InvalidOperationException>(() => VpbLocalDatabase.EnsureLooksLikeSchema(conn));
                    Assert.True(conn.InTransaction);
                    conn.ExecUtf8("ROLLBACK; DROP TRIGGER fail_stamp;");

                    VpbLocalDatabase.EnsureLooksLikeSchema(conn);
                    Assert.Equal("15", Read(conn, "SELECT v FROM meta WHERE k='schema_version'"));
                    Assert.Equal(before, Fingerprint(conn, Pack));
                }
            }
        }

        [Fact]
        public void ShippedListHasOnlyHubLinksAndNoSourceHeader()
        {
            string path = Path.Combine(TestEnvironment.RepoRoot, "vam_patch/BepInEx/plugins/VPB/assets/datapacks/lookslike.tsv");
            Assert.True(VpbDataPackReader.TryReadHeader(path, out VpbDataPackHeader header));
            Assert.Equal(Pack, header.PackId);
            Assert.True(string.IsNullOrEmpty(header.SourceUrl));
            Assert.True(string.IsNullOrEmpty(header.Attribution));
            int entries = 0;
            using (var reader = new VpbDataPackReader())
            {
                Assert.True(reader.Open(path, out string error), error);
                while (reader.ReadEntry())
                {
                    entries++;
                    Assert.True(reader.ResourceId.Length > 0, "entry " + reader.EntryId + " has no Hub resource id");
                    Assert.True(reader.Link.Length == 0 || reader.Link.StartsWith("https://hub.virtamate.com/resources/", StringComparison.Ordinal),
                        "entry " + reader.EntryId + " links off the Hub: " + reader.Link);
                }
                Assert.Equal(0, reader.MalformedLines);
            }
            Assert.Equal(header.EntryCount, entries);
            foreach (string line in File.ReadAllLines(path))
                Assert.True(line.IndexOf("://", StringComparison.Ordinal) < 0 || line.IndexOf("https://hub.virtamate.com/", StringComparison.Ordinal) >= 0, line);
        }

        [Fact]
        public void AnyLookTermListsOnlyPackagesWithALooksLikeMatch()
        {
            using (var install = new TempInstall("looks_any"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Preset.2'),('Author.Other.1'),('Author.HubOnly.1'),('Author.Unlisted.1');");
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, Shipped(install, "looks.tsv"), out _, out _, out string error), error);
                string hub = new DataPackFixture("hubtags")
                    .WithEntry(5, "Hub Only", "Author", vars: "author.hubonly:1:1")
                    .WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out error), error);
                VpbDataPackService.BumpStatusRevision();

                var any = new Dictionary<string, HashSet<string>>();
                Assert.True(VpbLocalDatabase.TryCollectPackageUidsForDataPackTerms(
                    new[] { GallerySearchQuery.DataPackAnyValue }, GallerySearchQuery.DataPackAtomKind.Subject, any));
                Assert.Equal(new[] { "Author.Other.1", "Author.Preset.2" },
                    any[GallerySearchQuery.DataPackAnyValue].OrderBy(u => u, StringComparer.Ordinal).ToArray());

                var none = new Dictionary<string, HashSet<string>>();
                Assert.True(VpbLocalDatabase.TryCollectPackageUidsForDataPackTerms(
                    new[] { "no such look" }, GallerySearchQuery.DataPackAtomKind.Subject, none));
                Assert.Empty(none["no such look"]);
            }
        }

        [Fact]
        public void FailedRelinkRestoresBothCatalogsAndTheirMatches()
        {
            using (var install = new TempInstall("looks_link_rollback"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Pretty_Dress.1'),('Author.Otherword.1');");
                string hub = new DataPackFixture("hubtags")
                    .WithEntry(1, category: "Looks", identKeys: "author|pretty")
                    .WithEntry(2, category: "Looks", identKeys: "author|otherwordextended").WriteTo(install.PathTo("hub.tsv"));
                string old = new DataPackFixture(Pack).WithEntry(7, creator: "Author", subject: "Original", vars: "author.pretty_dress:1:1").WriteTo(install.PathTo("old.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out string error), error);
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, old, out _, out _, out error), error);
                const string signature = "SELECT group_concat(pack_id||'/'||pkg_uid||'/'||entry_id||'/'||match_kind) FROM " +
                    "(SELECT pack_id,pkg_uid,entry_id,match_kind FROM datapack_link ORDER BY pack_id,pkg_uid,entry_id)";
                string before;
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    before = Read(conn, signature);
                    Assert.Contains("hubtags/Author.Otherword.1/2/4", before);
                    Assert.Contains("lookslike/Author.Pretty_Dress.1/7/1", before);
                    conn.ExecUtf8("CREATE TRIGGER fail_link BEFORE INSERT ON datapack_link WHEN NEW.pack_id='" + Pack + "' " +
                        "BEGIN SELECT RAISE(ABORT,'link failed'); END;");
                }
                string live = Shipped(install, "new.tsv", "author.pretty_dress:1:1");
                HeadlessVam.ClearLog();
                Assert.False(VpbLocalDatabase.TryApplyDataPackFile(Pack, live, out _, out _, out error));
                string log = HeadlessVam.LogDump();
                Assert.Contains("link failed", log);
                Assert.Contains("stage=rebuild package links", log);
                Assert.Contains("rollback=succeeded", log);
                Assert.False(VpbLocalDatabase.TryRelinkDataPack(Pack, out _, true));
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    Assert.Equal(before, Read(conn, signature));
                    conn.ExecUtf8("BEGIN IMMEDIATE; UPDATE pkg SET psize=246 WHERE uid='Author.Pretty_Dress.1';");
                    VpbLocalDatabase.RefreshDataPackLinksAfterIndexChange(conn);
                    conn.ExecUtf8("COMMIT;");
                    Assert.Equal("246", Read(conn, "SELECT psize FROM pkg WHERE uid='Author.Pretty_Dress.1'"));
                    Assert.Equal(before, Read(conn, signature));
                    Assert.Equal("Original", Read(conn, "SELECT subject FROM datapack_entry WHERE pack_id='lookslike'"));
                }
            }
        }

        [Fact]
        public void SubjectFiltersRequireWholePackageEvidenceAfterRelink()
        {
            using (var install = new TempInstall("looks_strict_links"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES ('Author.Gilga#147.2'),('Author.Gilga#150.1')," +
                        "('Author.Jenny.1'),('Author.Jenny_Tortuga.1'),('Author.BPRTS_Zombie.1')," +
                        "('Author.Listed.1'),('Author.Listed.2'),('Author.Hub_File.1'),('Author.Conflict.1')," +
                        "('Two Words.æon_look.1'),('Two_Words.æon_look.1');");
                string catalog = new DataPackFixture(Pack)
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
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, catalog, out _, out _, out string error), error);
                string hub = new DataPackFixture("hubtags")
                    .WithEntry(123, "BPRTS", "Author", vars: "author.hub_file:1:1", identKeys: "author|bprts")
                    .WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                {
                    conn.ExecUtf8("UPDATE datapack_entry SET resource_id='123' WHERE pack_id='lookslike' AND entry_id=7;" +
                        "INSERT INTO datapack_link VALUES('lookslike','Author.Gilga#147.2',2,3);");
                }
                Assert.True(VpbLocalDatabase.TryRelinkDataPack(Pack, out _, true));
                const string links = "SELECT group_concat(uid,';') FROM (SELECT pkg_uid||'/'||entry_id AS uid " +
                    "FROM datapack_link WHERE pack_id='lookslike' ORDER BY pkg_uid,entry_id)";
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
            using (var install = new TempInstall("looks_numbered_look"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES ('GilgameshVR.#150.3'),('GilgameshVR.Gilga#147.2')," +
                        "('GilgameshVR.#15.1'),('GilgameshVR.#1500.1'),('GilgameshVR.#151.1'),('Other.#150.3')," +
                        "('GilgameshVR.154.2'),('Other.Moon_Lily.1'),('Other.Raven_Preset.2')," +
                        "('Other.Night_Rose_Blue.1'),('Other.Night_Rose_Red.2'),('Other.Moon_Lily_7.2');");
                string catalog = new DataPackFixture(Pack)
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
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, catalog, out _, out _, out string error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("GilgameshVR.#150.3/1;GilgameshVR.154.2/2;Other.Moon_Lily.1/6;Other.Raven_Preset.2/7",
                        Read(conn, "SELECT group_concat(match,';') FROM (SELECT pkg_uid||'/'||entry_id AS match FROM datapack_link " +
                            "WHERE pack_id='lookslike' ORDER BY pkg_uid)"));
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
        public void UpdatedLookReclassifiesAnUnsearchedSceneThroughTheHubResource()
        {
            using (var install = new TempInstall("looks_scene_filter"))
            {
                const string uid = "Author.Preset.2";
                var filter = GalleryPanel.SceneHubSubfilter.All & ~GalleryPanel.SceneHubSubfilter.HubLooks;
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.Preset.2');");
                string hub = new DataPackFixture("hubtags").WithEntry(123, category: "Looks").WriteTo(install.PathTo("hub.tsv"));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile("hubtags", hub, out _, out _, out string error), error);
                VpbDataPackService.BumpStatusRevision();
                Assert.True(VpbLocalDatabase.TryGetSceneHubBucketMasks(out var masks));
                Assert.True(VpbLocalDatabase.PassesSceneHubSubfilterMask(filter, masks, uid));
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, Shipped(install, "new.tsv"), out _, out _, out error), error);
                VpbDataPackService.BumpStatusRevision();
                Assert.True(VpbLocalDatabase.TryGetSceneHubBucketMasks(out masks));
                Assert.False(VpbLocalDatabase.PassesSceneHubSubfilterMask(filter, masks, uid));
            }
        }

        [Fact]
        public void ListedVarFilenameRetainsTheLookNumberAcrossPackageUpgrades()
        {
            using (var install = new TempInstall("looks_newer_var"))
            {
                PrepareDatabase();
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    conn.ExecUtf8("INSERT INTO pkg(uid) VALUES('Author.#150.3'),('Author.#147.150'),('Other.#150.1');");
                string live = Shipped(install, "snapshot.tsv", "author.#150:1:1");
                Assert.True(VpbLocalDatabase.TryApplyDataPackFile(Pack, live, out _, out _, out string error), error);
                using (var conn = new VpbSqlite3.Connection(install.DatabasePath))
                    Assert.Equal("Author.#150.3", Read(conn,
                        "SELECT group_concat(pkg_uid) FROM datapack_link WHERE pack_id='lookslike'"));
            }
        }
    }
}
