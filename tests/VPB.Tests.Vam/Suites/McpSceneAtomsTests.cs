using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using VPB.src.util;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// import_from_scene atoms / import_atoms / import_cuas / undo_atoms: VPB's import sidebar's other-atom and
    /// linked-CUA import, with its Remap Atom UIDs choice given as arguments. VPB's importers are seams here;
    /// what is tested is the orchestration around them.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpSceneAtomsTests : IDisposable
    {
        private const string Scene = "Saves/scene/Donor.json";
        private const string SceneJson = "{\"atoms\":[{\"id\":\"Anna\",\"type\":\"Person\",\"storables\":[]}]}";

        private readonly HashSet<string> _live = new HashSet<string>(StringComparer.Ordinal) { "Person", "Lamp" };
        private readonly List<VpbMcpSceneAtoms.AtomsRequest> _atomImports = new List<VpbMcpSceneAtoms.AtomsRequest>();
        private readonly List<VpbMcpSceneAtoms.CuasRequest> _cuaImports = new List<VpbMcpSceneAtoms.CuasRequest>();
        private readonly List<IEnumerator> _running = new List<IEnumerator>();
        private readonly List<string> _removed = new List<string>();
        private readonly Dictionary<string, object> _life = new Dictionary<string, object>(StringComparer.Ordinal);
        private List<SceneAtomImporter.BrokenUidRef> _rows = new List<SceneAtomImporter.BrokenUidRef>();
        private Func<HashSet<string>, List<SceneAtomImporter.BrokenUidRef>> _refsFor;
        private readonly HashSet<string> _needs = new HashSet<string>(StringComparer.Ordinal);
        private string[] _spawns = { "Lamp#2", "Toy" };
        private string _busy;
        private readonly HashSet<string> _collides = new HashSet<string>(StringComparer.Ordinal);
        private bool _vpbImporting;          // VPB's own importer flag (SceneAtomImporter.IsImportRunning)

        /// <summary>VPB's import as its own flag sees it: set while it runs, cleared in its finally.</summary>
        private IEnumerator VpbImportSettingItsFlag()
        {
            _vpbImporting = true;
            try
            {
                yield return null;
                yield return null;
            }
            finally { _vpbImporting = false; }
        }
        private bool _loading;
        private Func<bool> _wasLoading;
        private Action _duringImport, _afterSpawn;
        private readonly List<string> _logged = new List<string>();
        private long _now = 1000;

        public McpSceneAtomsTests(VamFixture vam)
        {
            VpbMcpWorker.Start = work => work();
            VpbMcpWorker.Clock = () => _now;
            VpbMcpSceneImport.ReadRaw = scene => scene == Scene ? new VpbMcpSceneImport.RawDonor { Text = SceneJson } : null;
            VpbMcpSceneImport.AtomType = uid => uid == "Person" ? "Person" : _live.Contains(uid) ? "Cube" : null;
            VpbMcpSceneImport.AtomIdentity = uid => Life(uid);
            VpbMcpSceneAtoms.Enumerate = (scene, from) => new List<SceneAtomImporter.SceneAtomEntry>
            {
                new SceneAtomImporter.SceneAtomEntry { Id = "Lamp", Type = "InvisibleLight", UidCollision = true },
                new SceneAtomImporter.SceneAtomEntry { Id = "Toy", Type = "CustomUnityAsset", LinksToPerson = from == "Anna" },
                new SceneAtomImporter.SceneAtomEntry { Id = "Room", Type = "SubScene", SubSceneDescendantIds = new[] { "Room/Chair" }, UidCollision = _collides.Contains("Room") },
            };
            VpbMcpSceneAtoms.Cuas = (scene, from) => new List<CUAAtomImporter.CuaEntry>
            {
                new CUAAtomImporter.CuaEntry { Id = "Toy", LinksToPerson = from == "Anna" },
                new CUAAtomImporter.CuaEntry { Id = "Sword", LinksToPerson = false },
            };
            _refsFor = ids => _rows;
            VpbMcpSceneAtoms.Refs = (scene, ids, to) => _refsFor(ids);
            VpbMcpSceneAtoms.Attention = rows => rows.FindAll(r => _needs.Contains(r.OriginalUid));
            VpbMcpSceneAtoms.AutoReceivers = rows => Receivers("auto", rows);
            VpbMcpSceneAtoms.Receivers = (rows, choices) => Receivers("chosen", rows);
            VpbMcpSceneAtoms.ImportAtoms = req => { _atomImports.Add(req); return Spawn(); };
            VpbMcpSceneAtoms.ImportCuas = req => { _cuaImports.Add(req); return Spawn(); };
            VpbMcpSceneAtoms.LogError = m => _logged.Add(m);
            _wasLoading = VpbMcpAtomLife.SceneLoading;
            VpbMcpAtomLife.SceneLoading = () => _loading;
            VpbMcpSceneAtoms.RunCoroutine = e => _running.Add(e);
            VpbMcpSceneAtoms.LiveUids = () => new HashSet<string>(_live, StringComparer.Ordinal);
            VpbMcpSceneAtoms.RemoveAtom = uid => { _removed.Add(uid); return _live.Remove(uid); };
            VpbMcpSceneAtoms.Busy = () => _busy ?? (_vpbImporting ? "VPB is importing" : null);
            VpbMcpSceneAtoms.Forget();
        }

        public void Dispose()
        {
            VpbMcpWorker.Start = VpbMcpWorker.Pool;
            VpbMcpWorker.Clock = VpbMcpWorker.Monotonic;
            VpbMcpSceneImport.ResetSeams();
            VpbMcpSceneAtoms.ResetSeams();
            VpbMcpAtomLife.SceneLoading = _wasLoading;
        }

        private object Life(string uid)
        {
            if (!_live.Contains(uid)) return null;
            object t;
            if (!_life.TryGetValue(uid, out t)) { t = new object(); _life[uid] = t; }
            return t;
        }

        private static Dictionary<string, Dictionary<string, string>> Receivers(string tag, List<SceneAtomImporter.BrokenUidRef> rows)
        {
            var d = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (SceneAtomImporter.BrokenUidRef r in rows)
                d[r.OriginalUid] = new Dictionary<string, string> { { "plugin#0_X", tag } };
            return d;
        }

        /// <summary>VPB's import: a frame, then each atom it spawns (one it finds already live it skips, as
        /// SpawnAndRestoreAtoms does), reported through VPB's spawn hook; then a frame of restore.</summary>
        private IEnumerator Spawn()
        {
            yield return null;
            if (_duringImport != null) _duringImport();
            foreach (string uid in _spawns)
            {
                if (_live.Contains(uid)) continue;
                _live.Add(uid);
                SceneAtomImporter.NoteSpawned(uid);
            }
            yield return null;
            if (_afterSpawn != null) _afterSpawn();
        }

        private static SceneAtomImporter.BrokenUidRef Row(string uid, string suggested, bool canCreate)
        {
            return new SceneAtomImporter.BrokenUidRef { OriginalUid = uid, SourceType = "Person", SuggestedLiveUid = suggested, CanCreateFromSource = canCreate };
        }

        private void Finish()
        {
            foreach (IEnumerator e in _running.ToArray()) Drive(e);
        }

        private static void Drive(IEnumerator e)
        {
            while (e.MoveNext())
            {
                var inner = e.Current as IEnumerator;
                if (inner != null) Drive(inner);
            }
        }

        private static VamMcpTools.Result Call(string json)
        {
            return VpbMcpSceneImport.Run(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static VamMcpTools.Job Start(string json)
        {
            return VpbMcpSceneImport.Start(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), t => VpbMcpSceneImport.OutputSchemaOf(), VpbMcpSceneImport.Tool, json);
        }

        /// <summary>Starts a call, lets VPB's import finish, and returns the answer.</summary>
        private VamMcpTools.Result Import(string args)
        {
            VamMcpTools.Job job = Start("{\"scene\":\"" + Scene + "\"," + args + "}");
            VamMcpTools.Result r = job.Step();
            if (r != null) return r;
            Finish();
            r = job.Step();
            Assert.NotNull(r);
            return r;
        }

        // ---- atoms ----

        [Fact]
        public void Atoms_lists_the_scenes_other_atoms_and_its_cuas_as_vpbs_sidebar_does()
        {
            JSONNode r = Ok("{\"mode\":\"atoms\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\"}");
            Assert.Equal(3, r["atoms"].Count);
            Assert.Equal("Lamp", r["atoms"][0]["id"].Value);
            Assert.True(r["atoms"][0]["uidTaken"].AsBool);
            Assert.True(r["atoms"][1]["linksToPerson"].AsBool);
            Assert.Equal("Room/Chair", r["atoms"][2]["subSceneChildren"][0].Value);
            Assert.Equal(2, r["cuas"].Count);
            Assert.True(r["cuas"][0]["linksToPerson"].AsBool);
            Assert.False(r["cuas"][1]["linksToPerson"].AsBool);
        }

        // ---- import_atoms ----

        [Fact]
        public void Import_atoms_takes_every_listed_atom_with_the_sidebars_defaults()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("ok", r.Status);
            VpbMcpSceneAtoms.AtomsRequest req = Assert.Single(_atomImports);
            Assert.Equal(new[] { "Lamp", "Room", "Toy" }, Sorted(req.Ids));
            Assert.True(req.Relative);
            Assert.True(req.SkipExisting);
            Assert.Null(req.From);
            Assert.Null(req.To);
        }

        [Fact]
        public void The_answer_lists_the_atoms_the_import_added()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Lamp\",\"Toy\"],\"from\":\"Anna\",\"to\":\"Person\",\"relativeToPerson\":false,\"skipExisting\":false");
            Assert.Equal("ok", r.Status);
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(r.Content["added"]));
            VpbMcpSceneAtoms.AtomsRequest req = _atomImports[0];
            Assert.Equal("Anna", req.From);
            Assert.Equal("Person", req.To);
            Assert.False(req.Relative);
            Assert.False(req.SkipExisting);
        }

        [Fact]
        public void An_atom_the_scene_does_not_list_is_refused_and_nothing_imported()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Lamp\",\"Nope\"]");
            Assert.Equal("error", r.Status);
            Assert.Contains("Nope", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void From_without_to_is_refused_before_the_scene_is_read()
        {
            bool read = false;
            VpbMcpSceneImport.ReadRaw = scene => { read = true; return null; };
            Assert.Equal("error", Call("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\"}").Status);
            Assert.Equal("error", Call("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\",\"to\":\"Person\"}").Status);
            Assert.False(read);
        }

        [Fact]
        public void A_busy_vpb_or_vam_refuses_and_imports_nothing()
        {
            _busy = "VaM is loading a scene";
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("error", r.Status);
            Assert.Contains("loading", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void References_that_resolve_as_is_import_with_vpbs_auto_receiver_map_and_no_uid_map()
        {
            _rows.Add(Row("Person", "Person", false));
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\"").Status);
            VpbMcpSceneAtoms.AtomsRequest req = _atomImports[0];
            Assert.Null(req.UidRemap);
            Assert.Equal("auto", req.ReceiverRemap["Person"]["plugin#0_X"]);
        }

        [Fact]
        public void References_needing_a_choice_are_refused_by_name_without_remap_or_acceptSuggested()
        {
            _rows.Add(Row("Anna", "Person", true));
            _needs.Add("Anna");
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("error", r.Status);
            Assert.Contains("Anna", r.Message);
            Assert.Contains("acceptSuggested", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void AcceptSuggested_takes_the_remap_dialogs_prefilled_choices()
        {
            _rows.Add(Row("Anna", "Person", true));          // a live suggestion: remapped
            _rows.Add(Row("Stool", null, true));             // only in the donor: created with the import
            _rows.Add(Row("Gone", null, false));             // neither: left as it is
            _needs.UnionWith(new[] { "Anna", "Stool", "Gone" });
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\",\"acceptSuggested\":true").Status);
            VpbMcpSceneAtoms.AtomsRequest req = Assert.Single(_atomImports);
            Assert.Equal("Person", req.UidRemap["Anna"]);
            Assert.False(req.UidRemap.ContainsKey("Stool"));
            Assert.False(req.UidRemap.ContainsKey("Gone"));
            Assert.Contains("Stool", req.Ids);
            Assert.Equal("chosen", req.ReceiverRemap["Anna"]["plugin#0_X"]);
        }

        [Fact]
        public void Remap_chooses_per_reference_over_the_defaults()
        {
            _rows.Add(Row("Anna", "Person", true));
            _rows.Add(Row("Stool", null, true));
            _needs.UnionWith(new[] { "Anna", "Stool" });
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\",\"remap\":{\"Anna\":\"Lamp\",\"Stool\":\"skip\"}").Status);
            VpbMcpSceneAtoms.AtomsRequest req = _atomImports[0];
            Assert.Equal("Lamp", req.UidRemap["Anna"]);
            Assert.DoesNotContain("Stool", req.Ids);
        }

        [Fact]
        public void A_remap_that_is_not_a_reference_or_names_no_live_atom_is_refused()
        {
            _rows.Add(Row("Anna", "Person", true));
            _needs.Add("Anna");
            VamMcpTools.Result notARef = Import("\"mode\":\"import_atoms\",\"remap\":{\"Anna\":\"Person\",\"Bob\":\"Person\"}");
            Assert.Equal("error", notARef.Status);
            Assert.Contains("Bob", notARef.Message);
            VamMcpTools.Result noAtom = Import("\"mode\":\"import_atoms\",\"remap\":{\"Anna\":\"Nobody\"}");
            Assert.Equal("error", noAtom.Status);
            Assert.Contains("Nobody", noAtom.Message);
            VamMcpTools.Result cannotCreate = Import("\"mode\":\"import_atoms\",\"remap\":{\"Anna\":\"create\"}");
            Assert.Equal("ok", cannotCreate.Status); // Anna can be created from the donor
            Assert.Empty(new List<string>(_removed));
        }

        [Fact]
        public void An_atom_created_for_a_reference_has_its_own_references_checked_in_a_second_pass()
        {
            _rows.Add(Row("Stool", null, true));
            _needs.Add("Stool");
            var second = new List<SceneAtomImporter.BrokenUidRef> { Row("Stool", null, true), Row("Rug", null, true) };
            _refsFor = ids => ids.Contains("Stool") ? second : _rows;
            VamMcpTools.Result refused = Import("\"mode\":\"import_atoms\",\"remap\":{\"Stool\":\"create\"}");
            Assert.Equal("ok", refused.Status); // Rug resolves as-is (not needing attention): auto receivers
            VpbMcpSceneAtoms.AtomsRequest req = _atomImports[0];
            Assert.Contains("Stool", req.Ids);
            Assert.Equal("auto", req.ReceiverRemap["Rug"]["plugin#0_X"]);

            _atomImports.Clear();
            _needs.Add("Rug");
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"remap\":{\"Stool\":\"create\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("Rug", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void A_long_list_of_references_keeps_the_remedy_within_what_the_hub_passes_on()
        {
            for (int i = 0; i < 30; i++)
            {
                _rows.Add(Row("GrabPoint with a long descriptive name " + i, null, true));
                _needs.Add("GrabPoint with a long descriptive name " + i);
            }
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("error", r.Status);
            Assert.True(r.Message.Length <= 900, "message is " + r.Message.Length + " chars");
            Assert.Contains("acceptSuggested", r.Message);
            Assert.Contains("GrabPoint with a long descriptive name 0", r.Message);
            Assert.Contains("more", r.Message);
        }

        [Fact]
        public void Cuas_among_the_atoms_without_from_and_to_are_reported_skipped_not_imported()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\",\"Toy\"]");
            Assert.Equal("ok", r.Status);
            Assert.Equal(new[] { "Room" }, Sorted(r.Content["imported"]));
            Assert.Equal(new[] { "Toy" }, Sorted(r.Content["skipped"]));
            Assert.Contains("'from' and 'to'", r.Content["note"].Value);
            // With both, VPB places the CUA: no CUA is skipped for want of them.
            Assert.DoesNotContain("'from' and 'to'", Import("\"mode\":\"import_atoms\",\"from\":\"Anna\",\"to\":\"Person\"").Content["note"].Value);
        }

        [Fact]
        public void Only_cuas_without_from_and_to_is_refused_before_vpb_runs()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Toy\"]");
            Assert.Equal("error", r.Status);
            Assert.Contains("import_cuas", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void A_slow_import_answers_pending_after_30_seconds_and_still_records_what_it_added()
        {
            VamMcpTools.Job job = Start("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\"}");
            Assert.Null(job.Step());
            _now += 30001;
            VamMcpTools.Result r = job.Step();
            Assert.Equal("ok", r.Status);
            Assert.True(r.Content["pending"].AsBool);
            Assert.Equal("error", Call("{\"mode\":\"undo_atoms\"}").Status); // still importing
            Finish();
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(u["removed"]));
        }

        [Fact]
        public void An_import_that_throws_ends_with_what_it_added_and_frees_the_next_import()
        {
            bool vpbFinallyRan = false;
            VpbMcpSceneAtoms.ImportAtoms = req => Throwing(() => vpbFinallyRan = true);
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("ok", r.Status);
            Assert.Contains("boom", r.Content["failed"].Value);
            Assert.Equal(new[] { "Lamp#2" }, Sorted(r.Content["added"]));
            Assert.True(vpbFinallyRan);           // VPB's own running flag is reset in its finally
            Assert.Contains(_logged, m => m.Contains("boom") && m.Contains("Inner") && m.Contains(Scene));  // the stack reaches VaM's log
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            Assert.Equal(new[] { "Lamp#2" }, Sorted(u["removed"]));
            VpbMcpSceneAtoms.ImportAtoms = req => { _atomImports.Add(req); return Spawn(); };
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\"").Status);
        }

        private IEnumerator Throwing(Action onFinally)
        {
            try
            {
                yield return Inner();
            }
            finally { onFinally(); }
        }

        private IEnumerator Inner()
        {
            _live.Add("Lamp#2");
            SceneAtomImporter.NoteSpawned("Lamp#2");
            yield return null;
            throw new InvalidOperationException("boom");
        }

        // ---- what the import added (review C1) ----

        [Fact]
        public void An_atom_someone_else_adds_during_the_import_is_never_undone()
        {
            _duringImport = () => _live.Add("UsersLight");      // the user, or an agent after 'pending'
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(r.Content["added"]));
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(u["removed"]));
            Assert.Contains("UsersLight", _live);
        }

        [Fact]
        public void An_atom_the_user_makes_under_a_name_vpb_meant_to_use_is_never_undone()
        {
            // Final review N2: VPB picks its live ids before spawning; the user's 'Toy' arrives first.
            _duringImport = () => _live.Add("Toy");
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"from\":\"Anna\",\"to\":\"Person\"");
            Assert.Equal(new[] { "Lamp#2" }, Sorted(r.Content["added"]));
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            Assert.DoesNotContain("Toy", _removed);
            Assert.Contains("Toy", _live);
        }

        [Fact]
        public void An_atom_vpb_spawned_then_replaced_before_the_import_ends_is_not_undone()
        {
            // The life is taken when VPB spawns, not when the import ends.
            _afterSpawn = () => _life.Remove("Toy");          // removed and a new 'Toy' made: a new life
            Import("\"mode\":\"import_atoms\",\"from\":\"Anna\",\"to\":\"Person\"");
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            Assert.Equal(new[] { "Lamp#2" }, Sorted(u["removed"]));
            Assert.Contains("Toy", _live);
        }

        [Fact]
        public void A_subscenes_own_atoms_are_recorded_with_it()
        {
            _spawns = new[] { "Room", "Room/Chair" };
            _duringImport = null;
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\"]");
            Assert.Equal(new[] { "Room", "Room/Chair" }, Sorted(r.Content["added"]));
        }

        [Fact]
        public void A_scene_loaded_during_the_import_leaves_nothing_to_undo()
        {
            _duringImport = () => VpbMcpAtomLife.ForgetAll();   // VaM's scene-loaded event
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("ok", r.Status);
            McpResultCheck.NoItems(r.Content["added"]);
            Assert.Contains("scene", r.Content["note"].Value);
            Assert.Equal("error", Call("{\"mode\":\"undo_atoms\"}").Status);
            Assert.Empty(_removed);
        }

        [Fact]
        public void An_import_that_ends_while_vam_loads_a_scene_leaves_nothing_to_undo()
        {
            _duringImport = () => _loading = true;
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("ok", r.Status);
            McpResultCheck.NoItems(r.Content["added"]);
            Assert.Contains("scene was loaded", r.Content["note"].Value);
            _loading = false;                                     // the load ends: still nothing of ours to remove
            Assert.Equal("error", Call("{\"mode\":\"undo_atoms\"}").Status);
        }

        // ---- review C minors ----

        [Fact]
        public void A_from_that_is_not_a_donor_person_is_refused()
        {
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"from\":\"Anan\",\"to\":\"Person\"");
            Assert.Equal("error", r.Status);
            Assert.Contains("Anan", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void An_atom_the_open_scene_already_has_is_listed_skipped_not_imported()
        {
            // 'Lamp' is live: VPB's skipExisting leaves it out, so it is not imported.
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Lamp\",\"Room\"]");
            Assert.Equal(new[] { "Room" }, Sorted(r.Content["imported"]));
            Assert.Equal(new[] { "Lamp" }, Sorted(r.Content["skipped"]));
            Assert.Contains("already has", r.Content["note"].Value);
            VamMcpTools.Result all = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Lamp\"]");
            Assert.Equal("error", all.Status);
            Assert.Contains("skipExisting", all.Message);
            VamMcpTools.Result renamed = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Lamp\"],\"skipExisting\":false");
            Assert.Equal(new[] { "Lamp" }, Sorted(renamed.Content["imported"]));
        }

        [Fact]
        public void An_atom_vpb_counts_as_already_in_the_scene_by_a_numbered_copy_is_skipped()
        {
            // Final review N3: VPB's AtomAlreadyInScene also counts a live 'Room#2'; the exact id is not live.
            _collides.Add("Room");
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\"]");
            Assert.Equal("error", r.Status);
            Assert.Contains("already has every atom", r.Message);
            VamMcpTools.Result two = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\",\"Toy\"],\"from\":\"Anna\",\"to\":\"Person\"");
            Assert.Equal(new[] { "Room" }, Sorted(two.Content["skipped"]));
        }

        [Fact]
        public void A_remap_for_a_reference_vpb_resolves_itself_says_so()
        {
            // Final review N5: 'Auto1' first appears in pass 2 and needs no choice; VPB maps it on its own.
            _refsFor = ids => ids.Contains("Chain1")
                ? new List<SceneAtomImporter.BrokenUidRef> { Row("Auto1", "Person", false) }
                : new List<SceneAtomImporter.BrokenUidRef> { Row("Chain1", null, true) };
            _needs.Clear();
            _needs.Add("Chain1");
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\"],\"acceptSuggested\":true,\"remap\":{\"Auto1\":\"skip\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("resolves 'Auto1' itself", r.Message);
            Assert.DoesNotContain("last pass", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void A_remap_for_a_reference_beyond_vpbs_last_pass_is_refused()
        {
            // Each created atom brings in the next one: Chain1 .. Chain10; VPB's dialog stops after 8 passes.
            _refsFor = ids =>
            {
                int n = 1;
                while (ids.Contains("Chain" + n)) n++;
                return new List<SceneAtomImporter.BrokenUidRef> { Row("Chain" + n, null, true) };
            };
            _needs.Clear();
            for (int i = 1; i <= 10; i++) _needs.Add("Chain" + i);
            // Chain9 first appears after the 8th pass: VPB's dialog never asks about it.
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\",\"atoms\":[\"Room\"],\"acceptSuggested\":true,\"remap\":{\"Chain9\":\"skip\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("Chain9", r.Message);
            Assert.Empty(_atomImports);
        }

        [Fact]
        public void A_coroutine_host_that_refuses_the_import_does_not_block_the_next_one()
        {
            VpbMcpSceneAtoms.RunCoroutine = e => { throw new InvalidOperationException("host gone"); };
            VamMcpTools.Result r = Call("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("host gone", r.Message);
            VpbMcpSceneAtoms.RunCoroutine = e => _running.Add(e);
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\"").Status);
        }

        [Fact]
        public void An_import_whose_coroutine_stopped_running_frees_the_next_after_two_minutes()
        {
            VpbMcpSceneAtoms.ImportAtoms = req => VpbImportSettingItsFlag();
            VamMcpTools.Job first = Start("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\"}");
            Assert.Null(first.Step());
            _running[0].MoveNext();                             // VPB's import starts and sets its flag
            Assert.True(_vpbImporting);
            _running.Clear();                                   // Unity stopped it (host destroyed): never stepped again
            Assert.Equal("error", Call("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\"}").Status);
            Assert.Contains("still importing", Call("{\"mode\":\"undo_atoms\"}").Message);
            _now += VpbMcpSceneAtoms.StaleAfterMs + 1;
            VamMcpTools.Result u = Call("{\"mode\":\"undo_atoms\"}");
            Assert.DoesNotContain("still importing", u.Message);   // the stopped import holds nothing up
            Assert.False(_vpbImporting);                             // and VPB's own import was ended too
            Assert.Contains(_logged, m => m.Contains("was not stepped") && m.Contains(Scene));
            VpbMcpSceneAtoms.ImportAtoms = req => { _atomImports.Add(req); return Spawn(); };
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\"").Status);
        }

        [Fact]
        public void A_stale_import_that_wakes_late_leaves_the_next_import_alone()
        {
            // An import declared stale may still be stepped later (it was slow, not dropped): it must not end
            // or unhook the import that started after it.
            VpbMcpSceneAtoms.ImportAtoms = req => VpbImportSettingItsFlag();
            Assert.Null(Start("{\"mode\":\"import_atoms\",\"scene\":\"" + Scene + "\"}").Step());
            IEnumerator old = _running[0];
            old.MoveNext();
            _running.Clear();
            _now += VpbMcpSceneAtoms.StaleAfterMs + 1;
            Call("{\"mode\":\"undo_atoms\"}");                       // ends the stale one
            VpbMcpSceneAtoms.ImportAtoms = req => { _atomImports.Add(req); return Spawn(); };
            VamMcpTools.Job second = Start("{\"mode\":\"import_atoms\",\"from\":\"Anna\",\"to\":\"Person\",\"scene\":\"" + Scene + "\"}");
            Assert.Null(second.Step());
            Assert.Equal(1, _running.Count);                           // the second import is running
            Drive(old);                                                // the old coroutine wakes and runs out
            Assert.Contains("still importing", Call("{\"mode\":\"undo_atoms\"}").Message);
            Finish();
            VamMcpTools.Result done = second.Step();
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(done.Content["added"]));
        }

        [Fact]
        public void Import_atoms_is_refused_while_vam_loads_a_scene()
        {
            _loading = true;
            VamMcpTools.Result r = Import("\"mode\":\"import_atoms\"");
            Assert.Equal("error", r.Status);
            Assert.Contains("loading", r.Message);
        }

        [Fact]
        public void Every_vpb_job_tool_marks_its_quick_modes_instant_and_undo_is_one()
        {
            // Review C M8: the toolkit refuses a Job tool's call while any job runs, unless the call is instant.
            // This checks VPB's side (which calls are instant); the toolkit's side (an instant call answers beside
            // a running job, which keeps its slot) is tested with the toolkit in vam-mcp's
            // tests/csharp-plugin/VamMcpToolsTests.cs, which can host it (VPB's tests cannot make a MonoBehaviour).
            var built = new Dictionary<string, VamMcpTools.ToolBuilder>();
            VpbMcpHost.DeclareAll(delegate(string name)
            {
                var b = new VamMcpTools.ToolBuilder(name);
                built[name] = b;
                return b;
            });
            VamMcpTools.ToolBuilder t = built["import_from_scene"];
            Assert.NotNull(t.InstantFn);
            Assert.True(t.InstantFn(new VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"undo_atoms\"}"))));
            Assert.True(t.InstantFn(new VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"undo\",\"to\":\"Person\"}"))));
            Assert.False(t.InstantFn(new VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"import_atoms\"}"))));
            Assert.False(t.InstantFn(new VamMcpTools.Args((JSONClass)JSON.Parse("{\"mode\":\"people\"}"))));
            foreach (VamMcpTools.ToolBuilder b in built.Values)
                if (b.JobFn != null) Assert.True(b.InstantFn != null, b.Name + " has no InstantWhen");
        }

        // ---- undo_atoms ----

        [Fact]
        public void Undo_atoms_removes_only_added_atoms_that_are_still_the_same_atom()
        {
            Assert.Equal("ok", Import("\"mode\":\"import_atoms\"").Status);
            _live.Remove("Toy");                 // the user removed it
            _life.Remove("Lamp#2");              // pooled and reused for another atom: a new life
            JSONNode u = Ok("{\"mode\":\"undo_atoms\"}");
            McpResultCheck.NoItems(u["removed"]);
            Assert.Equal(new[] { "Lamp#2", "Toy" }, Sorted(u["gone"]));
            Assert.Empty(_removed);
            Assert.Equal("error", Call("{\"mode\":\"undo_atoms\"}").Status); // nothing left to undo
        }

        [Fact]
        public void Undo_atoms_with_nothing_imported_is_refused()
        {
            Assert.Equal("error", Call("{\"mode\":\"undo_atoms\"}").Status);
        }

        // ---- import_cuas ----

        [Fact]
        public void Import_cuas_merges_every_linked_cua_by_default_and_removes_nothing()
        {
            _spawns = new[] { "Toy" };
            VamMcpTools.Result r = Import("\"mode\":\"import_cuas\",\"from\":\"Anna\",\"to\":\"Person\"");
            Assert.Equal("ok", r.Status);
            VpbMcpSceneAtoms.CuasRequest req = Assert.Single(_cuaImports);
            Assert.Null(req.Ids);
            Assert.True(req.Relative);
            Assert.Equal("Anna", req.From);
            Assert.Equal("Person", req.To);
            Assert.Equal(new[] { "Toy" }, Sorted(r.Content["added"]));
            Assert.Empty(_removed);
        }

        [Fact]
        public void Import_cuas_refuses_a_cua_the_scene_lacks_and_a_target_that_is_not_a_person()
        {
            VamMcpTools.Result missing = Import("\"mode\":\"import_cuas\",\"from\":\"Anna\",\"to\":\"Person\",\"cuas\":[\"Toy\",\"Cape\"]");
            Assert.Equal("error", missing.Status);
            Assert.Contains("Cape", missing.Message);
            Assert.Equal("error", Call("{\"mode\":\"import_cuas\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Lamp\"}").Status);
            Assert.Empty(_cuaImports);
        }

        [Fact]
        public void Import_cuas_takes_the_chosen_ones()
        {
            Assert.Equal("ok", Import("\"mode\":\"import_cuas\",\"from\":\"Anna\",\"to\":\"Person\",\"cuas\":[\"Sword\"],\"relativeToPerson\":false").Status);
            Assert.Equal(new[] { "Sword" }, Sorted(_cuaImports[0].Ids));
            Assert.False(_cuaImports[0].Relative);
        }

        private static string[] Sorted(IEnumerable<string> items)
        {
            var l = new List<string>(items);
            l.Sort(StringComparer.Ordinal);
            return l.ToArray();
        }

        private static string[] Sorted(JSONNode arr)
        {
            var l = new List<string>();
            foreach (JSONNode n in arr.AsArray) l.Add(n.Value);
            l.Sort(StringComparer.Ordinal);
            return l.ToArray();
        }
    }
}
