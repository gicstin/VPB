using System;
using System.Collections.Generic;
using SimpleJSON;
using VamMcpToolkit;
using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// Outfits (wave 2 part 3): check_outfit lists a look's pieces, what VPB's Replace would take off and
    /// what a person wears; merge_outfit merges picked pieces with VPB's Merge Outfit and undoes it.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpOutfitTests : IDisposable
    {
        private const string Look = "Someone.Looks.2:/Custom/Atom/Person/Appearance/Preset_Ann.vap";
        private const string Dress = "Someone.Dress.1:/Custom/Clothing/Female/Someone/Dress/Dress.vam";
        private const string Shoes = "Someone.Shoes.3:/Custom/Clothing/Female/Someone/Shoes/Shoes.vam";
        private const string Hair = "Someone.Hair.1:/Custom/Hair/Female/Someone/Bob/Bob.vam";

        private readonly List<string> _merged = new List<string>();
        private string _mergedOnto;
        private int _undone;
        private bool _captured, _capturedBeforeMerge;

        private object _identity = new object();
        private bool _lookCaptured, _loading;
        private int _lookUndone;
        private Func<bool> _wasLoading;

        public McpOutfitTests(VamFixture vam)
        {
            VpbMcpOutfit.AtomType = uid => uid == "Person" ? "Person" : uid == "Cube" ? "Cube" : null;
            VpbMcpOutfit.ListItems = (look, hairAndSkin) =>
            {
                if (look != Look) return null;
                var l = new List<AppearanceOutfitPickItem>
                {
                    Item(Dress, "Dress", "Garment", AppearanceOutfitPickKind.Clothing),
                    Item(Shoes, "Shoes", "Garment", AppearanceOutfitPickKind.Clothing),
                };
                if (hairAndSkin)
                {
                    l.Add(Item(Hair, "Bob", "Hair", AppearanceOutfitPickKind.Hair));
                    l.Add(Item(VpbImport.MergeOutfitSkinUid, "Skin (from appearance)", "Skin", AppearanceOutfitPickKind.Skin));
                }
                return l;
            };
            VpbMcpOutfit.Worn = uid => new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("clothing", "Other.Skirt.1:/Custom/Clothing/Female/Other/Skirt/Skirt.vam"),
                new KeyValuePair<string, string>("hair", "Other.Hair.1:/Custom/Hair/Female/Other/Long/Long.vam"),
            };
            VpbMcpOutfit.Displaced = (atom, item) => item == Dress
                ? new List<string> { "clothing:Other.Skirt.1:/Custom/Clothing/Female/Other/Skirt/Skirt.vam" }
                : item == Shoes ? new List<string>() : null;
            VpbMcpOutfit.ReplaceSetting = () => "Anything in the way";
            VpbMcpOutfit.CaptureUndo = atom => { _captured = true; return () => _undone++; };
            VpbMcpOutfit.CaptureLookUndo = atom => { _lookCaptured = true; return () => _lookUndone++; };
            _wasLoading = VpbMcpAtomLife.SceneLoading;
            VpbMcpAtomLife.SceneLoading = () => _loading;
            VpbMcpOutfit.AtomIdentity = atom => _identity;
            VpbMcpOutfit.Merge = (look, atom, uids) => { _capturedBeforeMerge = _captured; _mergedOnto = atom; _merged.AddRange(uids); };
        }

        public void Dispose()
        {
            VpbMcpOutfit.ResetSeams();
            VpbMcpAtomLife.SceneLoading = _wasLoading;
        }

        [Fact]
        public void A_merge_with_the_looks_skin_snapshots_the_skin_so_undo_puts_it_back()
        {
            JSONNode r = Ok(MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"" + Dress + "\",\"" + VpbImport.MergeOutfitSkinUid + "\"]}");
            Assert.True(_lookCaptured);
            Assert.Contains("skin", r["undo"].Value);
            // Final review N7: VPB's fuller snapshot also puts back morphs and scale; the texts say so.
            Assert.Contains("morphs", r["undo"].Value);
            JSONNode u = Ok(MergeTool, "{\"mode\":\"undo\",\"atom\":\"Person\"}");
            Assert.Equal(1, _lookUndone);
            Assert.Contains("skin", u["note"].Value);
            Assert.Contains("morphs", u["note"].Value);
        }

        [Fact]
        public void The_merge_description_says_a_merge_with_the_skin_undoes_the_look_too()
        {
            var built = new List<VamMcpTools.ToolBuilder>();
            VpbMcpOutfit.Declare(delegate(string name)
            {
                var b = new VamMcpTools.ToolBuilder(name);
                built.Add(b);
                return b;
            });
            string text = built.Find(b => b.Name == VpbMcpOutfit.MergeTool).DescriptionText;
            Assert.Contains("morphs", text);
            Assert.True(text.Length <= 1024, text.Length.ToString());
        }

        [Fact]
        public void A_merge_without_the_skin_keeps_the_clothing_and_hair_snapshot()
        {
            Ok(MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"" + Dress + "\"]}");
            Assert.True(_captured);
            Assert.False(_lookCaptured);
        }

        [Fact]
        public void Merge_and_undo_are_refused_while_vam_loads_a_scene()
        {
            Ok(MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"" + Dress + "\"]}");
            _merged.Clear();
            _loading = true;
            VamMcpTools.Result m = Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\"}");
            Assert.Equal("error", m.Status);
            Assert.Contains("loading", m.Message);
            VamMcpTools.Result u = Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"undo\",\"atom\":\"Person\"}");
            Assert.Equal("error", u.Status);
            Assert.Empty(_merged);
            Assert.Equal(0, _undone);
        }

        private const string MergeTool = VpbMcpOutfit.MergeTool;

        private static AppearanceOutfitPickItem Item(string uid, string name, string cat, AppearanceOutfitPickKind kind)
        {
            return new AppearanceOutfitPickItem { Uid = uid, DisplayName = name, CategoryLabel = cat, Kind = kind };
        }

        private static VamMcpTools.Result Call(string tool, string json)
        {
            var a = new VamMcpTools.Args((JSONClass)JSON.Parse(json));
            return tool == VpbMcpOutfit.CheckTool ? VpbMcpOutfit.RunCheck(a) : VpbMcpOutfit.RunMerge(a);
        }

        private static JSONNode Ok(string tool, string json)
        {
            return McpResultCheck.Ok((t, j) => Call(t, j), VpbMcpOutfit.OutputSchemaOf, tool, json);
        }

        [Fact]
        public void Items_lists_the_looks_clothing()
        {
            JSONNode r = Ok(VpbMcpOutfit.CheckTool, "{\"mode\":\"items\",\"look\":\"" + Look + "\"}");
            JSONArray items = (JSONArray)r["items"];
            Assert.Equal(2, items.Count);
            Assert.Equal(Dress, items[0]["uid"].Value);
            Assert.Equal("Dress", items[0]["name"].Value);
            Assert.Equal("clothing", items[0]["kind"].Value);
        }

        [Fact]
        public void Items_adds_hair_and_skin_when_asked()
        {
            JSONNode r = Ok(VpbMcpOutfit.CheckTool, "{\"mode\":\"items\",\"look\":\"" + Look + "\",\"includeHairAndSkin\":true}");
            JSONArray items = (JSONArray)r["items"];
            Assert.Equal(4, items.Count);
            Assert.Equal("skin", items[3]["kind"].Value);
        }

        [Fact]
        public void An_unknown_look_is_refused()
        {
            VamMcpTools.Result r = Call(VpbMcpOutfit.CheckTool, "{\"mode\":\"items\",\"look\":\"No.Such.1:/Custom/Atom/Person/Appearance/x.vap\"}");
            Assert.Equal("error", r.Status);
            Assert.Contains("look", r.Message);
        }

        [Fact]
        public void Worn_lists_the_persons_clothing_and_hair()
        {
            JSONNode r = Ok(VpbMcpOutfit.CheckTool, "{\"mode\":\"worn\",\"atom\":\"Person\"}");
            Assert.Single((JSONArray)r["clothing"]);
            Assert.Single((JSONArray)r["hair"]);
        }

        [Fact]
        public void A_missing_atom_or_a_non_person_is_refused()
        {
            Assert.Contains("no atom", Call(VpbMcpOutfit.CheckTool, "{\"mode\":\"worn\",\"atom\":\"Gone\"}").Message);
            Assert.Contains("Person", Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Cube\",\"look\":\"" + Look + "\"}").Message);
        }

        [Fact]
        public void Displaced_says_what_replace_would_take_off_per_piece()
        {
            JSONNode r = Ok(VpbMcpOutfit.CheckTool, "{\"mode\":\"displaced\",\"atom\":\"Person\",\"look\":\"" + Look + "\"}");
            Assert.Equal("Anything in the way", r["replaceStrictness"].Value);
            JSONArray items = (JSONArray)r["items"];
            Assert.Equal(Dress, items[0]["uid"].Value);
            Assert.Equal("Other.Skirt.1:/Custom/Clothing/Female/Other/Skirt/Skirt.vam", ((JSONArray)items[0]["takesOff"])[0].Value);
            McpResultCheck.NoItems(items[1]["takesOff"]);
        }

        [Fact]
        public void Displaced_says_when_vpb_cannot_tell()
        {
            VpbMcpOutfit.Displaced = (atom, item) => null;
            JSONNode r = Ok(VpbMcpOutfit.CheckTool, "{\"mode\":\"displaced\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"" + Dress + "\"]}");
            JSONNode row = ((JSONArray)r["items"])[0];
            Assert.True(row.ToString().Contains("\"unknown\""), row.ToString());
        }

        [Fact]
        public void Merge_merges_the_looks_clothing_by_default_after_capturing_undo()
        {
            JSONNode r = Ok(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\"}");
            Assert.Equal("Person", _mergedOnto);
            Assert.Equal(new[] { Dress, Shoes }, _merged);
            Assert.Equal(2, ((JSONArray)r["merged"]).Count);
            Assert.True(_capturedBeforeMerge);
        }

        [Fact]
        public void Merge_takes_picked_pieces_hair_and_skin_included()
        {
            Ok(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"" + Hair + "\",\"" + VpbImport.MergeOutfitSkinUid + "\"]}");
            Assert.Equal(new[] { Hair, VpbImport.MergeOutfitSkinUid }, _merged);
        }

        [Fact]
        public void Merge_refuses_a_piece_the_look_does_not_have()
        {
            VamMcpTools.Result r = Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\",\"items\":[\"Not.In.1:/x.vam\"]}");
            Assert.Equal("error", r.Status);
            Assert.Contains("Not.In.1", r.Message);
            Assert.Empty(_merged);
        }

        [Fact]
        public void Undo_puts_back_what_vpb_captured_before_the_last_merge_once()
        {
            Ok(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\"}");
            Ok(VpbMcpOutfit.MergeTool, "{\"mode\":\"undo\",\"atom\":\"Person\"}");
            Assert.Equal(1, _undone);
            VamMcpTools.Result again = Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"undo\",\"atom\":\"Person\"}");
            Assert.Equal("error", again.Status);
            Assert.Contains("nothing to undo", again.Message);
        }

        [Fact]
        public void Undo_is_refused_once_the_person_is_not_the_one_merged_onto()
        {
            // Review W2 #2: a scene load makes a new 'Person'; the old clothing must not land on it.
            Ok(VpbMcpOutfit.MergeTool, "{\"mode\":\"merge\",\"atom\":\"Person\",\"look\":\"" + Look + "\"}");
            _identity = new object();
            VamMcpTools.Result u = Call(VpbMcpOutfit.MergeTool, "{\"mode\":\"undo\",\"atom\":\"Person\"}");
            Assert.Equal("error", u.Status);
            Assert.Contains("not the person", u.Message);
            Assert.Equal(0, _undone);
        }
    }
}
