using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Donor-scene import (wave 2 part 6): import_from_scene lists a scene's people and applies a donor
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
            VpbMcpSceneImport.ReadScene = scene => scene == Scene
                ? new VpbMcpSceneImport.Donor { Scene = (JSONClass)JSON.Parse(SceneJson) }
                : null;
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
        }

        private object _identity = new object();

        [Fact]
        public void A_part_the_donor_does_not_have_is_skipped_as_vpbs_sidebar_skips_it()
        {
            // Review W2 #1: Person_2 wears nothing; applying its empty clothing in Replace mode would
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
            // Review W2 #2: a scene load makes a new 'Person'; the old snapshot must not land on it.
            Ok("{\"mode\":\"import\",\"scene\":\"" + Scene + "\",\"from\":\"Anna\",\"to\":\"Person\",\"parts\":[\"hair\"]}");
            _identity = new object();
            VamMcpTools.Result u = Call("{\"mode\":\"undo\",\"to\":\"Person\"}");
            Assert.Equal("error", u.Status);
            Assert.Contains("not the person", u.Message);
            Assert.Equal(0, _undone);
        }

        public void Dispose()
        {
            VpbMcpSceneImport.ResetSeams();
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
