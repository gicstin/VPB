using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Donor-scene import: import_from_scene lists a scene's people and applies a donor
    /// Person's parts to a person in the open scene through VPB's own import apply, pose last.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpSceneImportTests : IDisposable
    {
        private const string Scene = "Saves/scene/Donor.json";
        private const string SceneJson =
            "{\"atoms\":[{\"id\":\"Anna\",\"type\":\"Person\",\"storables\":[{\"id\":\"geometry\",\"character\":\"Female 1\","
            + "\"clothing\":[{\"id\":\"Shirt\"}],\"hair\":[{\"id\":\"Bob\"}]}]},"
            + "{\"id\":\"Cube\",\"type\":\"Cube\",\"storables\":[]},"
            + "{\"type\":\"Person\",\"storables\":[{\"id\":\"geometry\"}]}]}";

        private readonly List<string> _applied = new List<string>();
        private readonly List<JSONClass> _presets = new List<JSONClass>();
        private Action _poseLater;
        private int _undone;
        private bool _capturedFirst;
        private bool _merge;

        public McpSceneImportTests(VamFixture vam)
        {
            VpbMcpWorker.Start = work => work();
            VpbMcpSceneImport.ReadRaw = scene => scene == Scene ? new VpbMcpSceneImport.RawDonor { Text = SceneJson } : null;
            VpbMcpSceneImport.AtomType = uid => uid == "Person" ? "Person" : uid == "Cube" ? "Cube" : null;
            VpbMcpSceneImport.CaptureUndo = uid => { _capturedFirst = _applied.Count == 0; return () => _undone++; };
            VpbMcpSceneImport.Apply = (type, preset, donor, from, to, merge) =>
            {
                _applied.Add(type.ToString());
                _presets.Add(preset);
                _merge = merge;
            };
            VpbMcpSceneImport.StartPose = (to, apply) => _poseLater = apply;
            VpbMcpSceneImport.AtomIdentity = uid => _identity;
            _wasLoading = VpbMcpAtomLife.SceneLoading;
            VpbMcpAtomLife.SceneLoading = () => _loading;
        }

        private bool _loading;
        private Func<bool> _wasLoading;

        private const string AnnaHairAndPose = "{\"mode\":\"import\",\"scene\":\"" + Scene
            + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\",\"pose\"]}";

        [Fact]
        public void A_pose_still_queued_when_the_import_is_undone_is_never_applied()
        {
            Ok(AnnaHairAndPose);
            Ok("{\"mode\":\"undo\",\"to\":\"Person\"}");
            _poseLater();                                    // the person settles after the undo
            Assert.DoesNotContain("Pose", _applied);
        }

        [Fact]
        public void A_queued_pose_is_not_applied_to_another_person_of_that_name()
        {
            Ok(AnnaHairAndPose);
            _identity = new object();                        // a scene load made a new 'Person'
            _poseLater();
            Assert.DoesNotContain("Pose", _applied);
        }

        [Fact]
        public void A_queued_pose_lands_on_the_person_it_was_imported_onto()
        {
            Ok(AnnaHairAndPose);
            _poseLater();
            Assert.Contains("Pose", _applied);
        }

        [Fact]
        public void Import_and_undo_are_refused_while_vam_loads_a_scene()
        {
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}");
            _applied.Clear();
            _loading = true;
            VamMcpTools.Result i = Call("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}");
            Assert.Equal("error", i.Status);
            Assert.Contains("loading", i.Message);
            VamMcpTools.Result u = Call("{\"mode\":\"undo\",\"to\":\"Person\"}");
            Assert.Equal("error", u.Status);
            Assert.Contains("loading", u.Message);
            Assert.Empty(_applied);
            Assert.Equal(0, _undone);
        }

        [Fact]
        public void The_answer_names_the_imported_parts_undo_cannot_put_back()
        {
            JSONNode r = Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\",\"pose\"]}");
            Assert.Equal(new[] { "pose" }, ToList((JSONArray)r["notUndoable"]));
            JSONNode h = Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}");
            McpResultCheck.NoItems(h["notUndoable"]);
        }

        [Fact]
        public void Undo_puts_breast_and_glute_physics_back_as_vpbs_import_snapshot_holds_them()
        {
            JSONNode r = Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"breast_physics\",\"glute_physics\"]}");
            McpResultCheck.NoItems(r["notUndoable"]);
            Assert.Contains("physics", r["undo"].Value);
            Assert.Contains("breast and glute physics", Ok("{\"mode\":\"undo\",\"to\":\"Person\"}")["note"].Value);
        }

        [Fact]
        public void A_pose_that_fails_names_the_scene_and_both_people()
        {
            Ok(AnnaHairAndPose);
            VpbMcpSceneImport.Apply = (type, preset, donor, from, to, merge) => { throw new InvalidOperationException("boom"); };
            Exception ex = Assert.ThrowsAny<Exception>(() => _poseLater());
            Assert.Contains(Scene, ex.Message);
            Assert.Contains("'Anna'", ex.Message);
            Assert.Contains("'Person'", ex.Message);
            Assert.Contains("boom", ex.Message);
        }

        [Fact]
        public void A_part_that_is_an_atom_points_at_the_modes_that_import_atoms()
        {
            VamMcpTools.Result r = Call("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"cuas\"]}");
            Assert.Equal("error", r.Status);
            Assert.Contains("import_atoms", r.Message);
            Assert.Contains("import_cuas", r.Message);
        }

        private object _identity = new object();

        [Fact]
        public void A_part_the_donor_does_not_have_is_skipped_as_vpbs_sidebar_skips_it()
        {
            // Person_2 wears nothing; applying its empty clothing in Replace mode would
            // strip the target, which VPB's sidebar never does (it greys out a type the donor lacks).
            JSONNode r = Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Person_2\",\"to\":\"Person\",\"parts\":[\"clothing\",\"appearance\"]}");
            Assert.Equal(new[] { "Appearance" }, _applied.ToArray());
            Assert.Equal(new[] { "appearance" }, ToList((JSONArray)r["parts"]));
            Assert.Equal(new[] { "clothing" }, ToList((JSONArray)r["skipped"]));
        }

        [Fact]
        public void An_import_of_only_parts_the_donor_lacks_changes_nothing()
        {
            VamMcpTools.Result r = Call("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Person_2\",\"to\":\"Person\",\"parts\":[\"clothing\",\"hair\"]}");
            Assert.Equal("error", r.Status);
            Assert.Contains("nothing was changed", r.Message);
            Assert.Empty(_applied);
            VamMcpTools.Result u = Call("{\"mode\":\"undo\",\"to\":\"Person\"}");
            Assert.Equal("error", u.Status);
        }

        [Fact]
        public void Undo_is_refused_once_the_person_is_not_the_one_imported_onto()
        {
            // A scene load makes a new 'Person'; the old snapshot must not land on it.
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}");
            _identity = new object();
            VamMcpTools.Result u = Call("{\"mode\":\"undo\",\"to\":\"Person\"}");
            Assert.Equal("error", u.Status);
            Assert.Contains("not the person", u.Message);
            Assert.Equal(0, _undone);
        }

        public void Dispose()
        {
            VpbMcpWorker.Start = VpbMcpWorker.Pool;
            VpbMcpWorker.Clock = VpbMcpWorker.Monotonic;
            VpbMcpSceneImport.ResetSeams();
            VpbMcpAtomLife.SceneLoading = _wasLoading;
        }

        private static VamMcpTools.Result Call(string json)
        {
            return VpbMcpSceneImport.Run(new VamMcpTools.Args((JSONClass)JSON.Parse(json)));
        }

        private static JSONNode Ok(string json)
        {
            return McpResultCheck.Ok((t, j) => Call(j), t => VpbMcpSceneImport.OutputSchemaOf(), VpbMcpSceneImport.Tool, json);
        }

        [Fact]
        public void People_lists_the_donors_person_atoms_as_vpbs_picker_names_them()
        {
            JSONNode r = Ok("{\"mode\":\"people\",\"scene\":\"" + Scene + "\"}");
            JSONArray people = (JSONArray)r["people"];
            Assert.Equal(2, people.Count);
            Assert.Equal("Anna", people[0].Value);
            Assert.Equal("Person_2", people[1].Value);
        }

        [Fact]
        public void An_unreadable_scene_is_refused()
        {
            VamMcpTools.Result r = Call("{\"mode\":\"people\",\"scene\":\"Saves/scene/Gone.json\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("Gone.json", r.Message);
        }

        [Fact]
        public void Import_applies_each_part_from_the_donor_atom_with_pose_last()
        {
            JSONNode r = Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"pose\",\"hair\",\"appearance\"]}");
            Assert.Equal(new[] { "Appearance", "Hair" }, _applied);
            Assert.True(_capturedFirst);
            Assert.NotNull(_poseLater);
            Assert.True(r["poseQueued"].AsBool);
            _poseLater();
            Assert.Equal("Pose", _applied[2]);
            Assert.Equal(new[] { "appearance", "hair", "pose" }, ToList((JSONArray)r["parts"]));
        }

        [Fact]
        public void Each_part_gets_its_own_copy_of_the_donor_atom_as_a_preset()
        {
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"appearance\",\"skin\"]}");
            Assert.Equal(2, _presets.Count);
            Assert.NotSame(_presets[0], _presets[1]);
            Assert.Contains("Female 1", _presets[0].ToString());
        }

        [Fact]
        public void Clothing_and_hair_replace_unless_merge_is_asked()
        {
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"clothing\"]}");
            Assert.False(_merge);
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"clothing\"],\"mergeClothingAndHair\":true}");
            Assert.True(_merge);
        }

        [Theory]
        [InlineData("\"from\":\"Cube\",\"to\":\"Person\",\"parts\":[\"hair\"]", "Cube")]
        [InlineData("\"from\":\"Nobody\",\"to\":\"Person\",\"parts\":[\"hair\"]", "Nobody")]
        [InlineData("\"from\":\"Anna\",\"to\":\"Cube\",\"parts\":[\"hair\"]", "not a Person")]
        [InlineData("\"from\":\"Anna\",\"to\":\"Gone\",\"parts\":[\"hair\"]", "no atom")]
        [InlineData("\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"atoms\"]", "atoms")]
        public void Import_refuses_a_wrong_donor_target_or_part_and_changes_nothing(string args, string named)
        {
            VamMcpTools.Result r = Call("{\"mode\":\"import\",\"scene\":\"" + Scene + "\"," + args + "}");
            Assert.Equal("error", r.Status);
            Assert.Contains(named, r.Message);
            Assert.Empty(_applied);
        }

        [Fact]
        public void A_part_is_applied_with_the_sidebars_defaults_and_the_callers_choices()
        {
            // What the sidebar applies with its options untouched, plus from / merge / VPB's scale setting.
            GalleryPanel.ImportSliceOptions o = VpbMcpSceneImport.SliceOptions("Base", true, true);
            Assert.Equal("Base", o.SourceAtomId);
            Assert.True(o.MergeClothingOrHair);
            Assert.True(o.SuppressScale);
            Assert.Null(o.PluginKeys);              // every plugin of the donor
            Assert.Null(o.DeleteTargetCUAs);        // the target's CUAs are kept
            Assert.False(o.ClearExistingPlugins);
            Assert.True(o.OnlySuppressRealClothing);

            GalleryPanel.ImportSliceOptions replace = VpbMcpSceneImport.SliceOptions("Girl", false, false);
            Assert.Equal("Girl", replace.SourceAtomId);
            Assert.False(replace.MergeClothingOrHair);
            Assert.False(replace.SuppressScale);
        }

        [Fact]
        public void An_appearance_part_follows_vpbs_appearance_clothing_setting_as_the_sidebar_does()
        {
            string was = VPBConfig.Instance.AppearanceClothingApplyMode;
            try
            {
                VPBConfig.Instance.AppearanceClothingApplyMode = "replace";
                Assert.Equal(ClothingApplyMode.Replace, VpbMcpSceneImport.SliceOptions("Base", false, false).AppearanceMode);
                VPBConfig.Instance.AppearanceClothingApplyMode = "mergeoutfit";
                Assert.Equal(ClothingApplyMode.MergeOutfit, VpbMcpSceneImport.SliceOptions("Base", false, false).AppearanceMode);
                // The sidebar keeps clothing only through its own "suppress clothing load" toggle; a "keep" setting imports as Replace there too.
                VPBConfig.Instance.AppearanceClothingApplyMode = "keep";
                Assert.Equal(ClothingApplyMode.Replace, VpbMcpSceneImport.SliceOptions("Base", false, false).AppearanceMode);
            }
            finally
            {
                VPBConfig.Instance.AppearanceClothingApplyMode = was;
            }
        }

        [Fact]
        public void The_donor_scene_is_parsed_on_a_worker_not_on_vams_main_thread()
        {
            // A multi-MB scene parsed in one call stalls VaM; VPB's sidebar parses it on a
            // thread-pool worker, so the tool does too and answers once it is parsed.
            var held = new List<Action>();
            VpbMcpWorker.Start = work => held.Add(work);
            VamMcpTools.Job job = VpbMcpSceneImport.Start(Args("{\"mode\":\"people\",\"scene\":\"" + Scene + "\"}"));
            Assert.Null(job.Step());
            Assert.Single(held);
            held[0]();
            VamMcpTools.Result r = job.Step();
            Assert.Equal("ok", r.Status);
            Assert.Contains("Anna", r.Content["people"].ToString());
        }

        [Fact]
        public void An_import_applies_nothing_until_the_donor_is_parsed()
        {
            var held = new List<Action>();
            VpbMcpWorker.Start = work => held.Add(work);
            VamMcpTools.Job job = VpbMcpSceneImport.Start(Args("{\"mode\":\"import\",\"scene\":\"" + Scene
                + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}"));
            Assert.Null(job.Step());
            Assert.Empty(_applied);
            held[0]();
            Assert.Equal("ok", job.Step().Status);
            Assert.Equal(new[] { "Hair" }, _applied.ToArray());
        }

        [Fact]
        public void A_scene_that_takes_over_a_minute_to_parse_is_given_up_without_a_change()
        {
            long now = 1000;
            VpbMcpWorker.Clock = () => now;
            VpbMcpWorker.Start = work => { };
            VamMcpTools.Job job = VpbMcpSceneImport.Start(Args("{\"mode\":\"import\",\"scene\":\"" + Scene
                + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}"));
            Assert.Null(job.Step());
            now += 60001;
            VamMcpTools.Result r = job.Step();
            Assert.Equal("error", r.Status);
            Assert.Contains("nothing was changed", r.Message);
            Assert.Empty(_applied);
        }

        private static VamMcpTools.Args Args(string json)
        {
            return new VamMcpTools.Args((JSONClass)JSON.Parse(json));
        }

        [Fact]
        public void Undo_puts_back_the_snapshot_taken_before_the_last_import_once()
        {
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"appearance\"]}");
            JSONNode r = Ok("{\"mode\":\"undo\",\"to\":\"Person\"}");
            Assert.Equal(1, _undone);
            Assert.Contains("pose", r["note"].Value);
            Assert.Equal("error", Call("{\"mode\":\"undo\",\"to\":\"Person\"}").Status);
        }

        private static List<string> ToList(JSONArray a)
        {
            var l = new List<string>();
            foreach (JSONNode n in a) l.Add(n.Value);
            return l;
        }
    }
}
