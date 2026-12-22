using System.Collections.Generic;
using System.IO;
using ICSharpCode.SharpZipLib.Zip;
using SimpleJSON;
using VPB.src.util;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class ContentsWindowTests
    {
        public ContentsWindowTests(VamFixture vam) { }

        private static ContentKind KindOf(List<ContentEntry> entries, string path)
        {
            return entries.Find(e => e.InternalPath == path).Kind;
        }

        [Fact]
        public void ClassifiesEveryKindAndTellsThumbnailsFromTextures()
        {
            string[] paths =
            {
                "meta.json",
                "Saves/scene/A.json", "Saves/scene/A.jpg",
                "Custom/Atom/Person/Appearance/Preset_X.vap", "Custom/Atom/Person/Appearance/Preset_X.jpg",
                "Custom/Atom/Person/Clothing/Preset_C.vap", "Custom/Atom/Person/Hair/Preset_H.vap",
                "Custom/Atom/Person/Skin/Preset_S.vap", "Custom/Atom/Person/Morphs/Preset_M.vap",
                "Custom/Atom/Person/Pose/Preset_P.vap", "Custom/Atom/Person/BreastPhysics/Preset_B.vap",
                "Custom/Atom/Person/GlutePhysics/Preset_G.vap", "Custom/Atom/Person/Plugins/Preset_Pl.vap",
                "Custom/Atom/Person/General/Preset_Ge.vap", "Custom/Atom/Empty/Preset_E.vap",
                "Custom/Clothing/Female/a/Dress/Dress.vam", "Custom/Clothing/Female/a/Dress/Dress.jpg",
                "Custom/Clothing/Female/a/Dress/Dress_D.jpg",
                "Custom/Clothing/Female/a/Dress/Dress_Red.vap", "Custom/Clothing/Female/a/Dress/Dress_Red.jpg",
                "Custom/Hair/Female/a/Bob/Bob_Blonde.vap",
                "Custom/Hair/Female/a/Bob/Bob.vam",
                "Custom/Atom/Person/Textures/x/Face_D.png", "Custom/Atom/Person/Textures/x/TorsoDecal.jpg",
                "Custom/Atom/Person/Morphs/female/M.vmi", "Custom/Atom/Person/Morphs/female/M.vmb",
                "Custom/Assets/a/Prop.assetbundle", "Custom/Scripts/a/P.cs", "Custom/Sounds/a.mp3"
            };
            var entries = new List<ContentEntry>();
            foreach (string p in paths) entries.Add(new ContentEntry { InternalPath = p });
            VpbContentCatalog.ClassifyAll(entries);

            Assert.Equal(ContentKind.Other, KindOf(entries, "meta.json"));
            Assert.Equal(ContentKind.Scene, KindOf(entries, "Saves/scene/A.json"));
            Assert.Equal(ContentKind.Thumbnail, KindOf(entries, "Saves/scene/A.jpg"));
            Assert.Equal(ContentKind.AppearancePreset, KindOf(entries, "Custom/Atom/Person/Appearance/Preset_X.vap"));
            Assert.Equal(ContentKind.Thumbnail, KindOf(entries, "Custom/Atom/Person/Appearance/Preset_X.jpg"));
            Assert.Equal(ContentKind.ClothingPreset, KindOf(entries, "Custom/Atom/Person/Clothing/Preset_C.vap"));
            Assert.Equal(ContentKind.HairPreset, KindOf(entries, "Custom/Atom/Person/Hair/Preset_H.vap"));
            Assert.Equal(ContentKind.SkinPreset, KindOf(entries, "Custom/Atom/Person/Skin/Preset_S.vap"));
            Assert.Equal(ContentKind.MorphPreset, KindOf(entries, "Custom/Atom/Person/Morphs/Preset_M.vap"));
            Assert.Equal(ContentKind.PosePreset, KindOf(entries, "Custom/Atom/Person/Pose/Preset_P.vap"));
            Assert.Equal(ContentKind.BreastPreset, KindOf(entries, "Custom/Atom/Person/BreastPhysics/Preset_B.vap"));
            Assert.Equal(ContentKind.GlutePreset, KindOf(entries, "Custom/Atom/Person/GlutePhysics/Preset_G.vap"));
            Assert.Equal(ContentKind.PluginPreset, KindOf(entries, "Custom/Atom/Person/Plugins/Preset_Pl.vap"));
            Assert.Equal(ContentKind.GeneralPreset, KindOf(entries, "Custom/Atom/Person/General/Preset_Ge.vap"));
            Assert.Equal(ContentKind.OtherPreset, KindOf(entries, "Custom/Atom/Empty/Preset_E.vap"));
            Assert.Equal(ContentKind.ClothingItem, KindOf(entries, "Custom/Clothing/Female/a/Dress/Dress.vam"));
            Assert.Equal(ContentKind.Thumbnail, KindOf(entries, "Custom/Clothing/Female/a/Dress/Dress.jpg"));
            Assert.Equal(ContentKind.Texture, KindOf(entries, "Custom/Clothing/Female/a/Dress/Dress_D.jpg"));
            Assert.Equal(ContentKind.HairItem, KindOf(entries, "Custom/Hair/Female/a/Bob/Bob.vam"));
            Assert.Equal(ContentKind.ClothingItemPreset, KindOf(entries, "Custom/Clothing/Female/a/Dress/Dress_Red.vap"));
            Assert.Equal(ContentKind.Thumbnail, KindOf(entries, "Custom/Clothing/Female/a/Dress/Dress_Red.jpg"));
            Assert.Equal(ContentKind.HairItemPreset, KindOf(entries, "Custom/Hair/Female/a/Bob/Bob_Blonde.vap"));
            Assert.Equal(ContentKind.Texture, KindOf(entries, "Custom/Atom/Person/Textures/x/Face_D.png"));
            Assert.Equal(ContentKind.Texture, KindOf(entries, "Custom/Atom/Person/Textures/x/TorsoDecal.jpg"));
            Assert.Equal(ContentKind.MorphFile, KindOf(entries, "Custom/Atom/Person/Morphs/female/M.vmi"));
            Assert.Equal(ContentKind.Other, KindOf(entries, "Custom/Atom/Person/Morphs/female/M.vmb"));
            Assert.Equal(ContentKind.Asset, KindOf(entries, "Custom/Assets/a/Prop.assetbundle"));
            Assert.Equal(ContentKind.Script, KindOf(entries, "Custom/Scripts/a/P.cs"));
            Assert.Equal(ContentKind.Other, KindOf(entries, "Custom/Sounds/a.mp3"));
        }

        [Fact]
        public void ReadsTheZipFileListAndCachesUntilTheStampChanges()
        {
            string dir = Path.Combine(Path.GetTempPath(), "vpb-contents-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string var = Path.Combine(dir, "Creator.Pkg.1.var");
            try
            {
                WriteZip(var, "meta.json", "Custom/Atom/Person/Textures/x/Face_D.png");
                List<ContentEntry> first = VpbContentCatalog.Get("Creator.Pkg.1", var, 0);
                Assert.Equal(2, first.Count);
                Assert.Same(first, VpbContentCatalog.Get("Creator.Pkg.1", var, 0));

                WriteZip(var, "meta.json", "Custom/Atom/Person/Textures/x/Face_D.png", "Saves/scene/A.json");
                File.SetLastWriteTimeUtc(var, System.DateTime.UtcNow.AddMinutes(5));
                List<ContentEntry> second = VpbContentCatalog.Get("Creator.Pkg.1", var, 0);
                Assert.NotSame(first, second);
                Assert.Equal(3, second.Count);
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void WriteZip(string path, params string[] names)
        {
            using (var zs = new ZipOutputStream(File.Create(path)))
            {
                foreach (string n in names)
                {
                    zs.PutNextEntry(new ZipEntry(n));
                    zs.WriteByte((byte)'x');
                    zs.CloseEntry();
                }
            }
        }

        private const string Appearance =
            "{ \"storables\" : [" +
            " { \"id\" : \"geometry\", \"character\" : \"Female 1\"," +
            "   \"clothing\" : [ { \"id\" : \"SELF:/Custom/Clothing/Female/a/Dress/Dress.vam\", \"internalId\" : \"a:Dress\", \"enabled\" : \"true\" }," +
            "                  { \"id\" : \"Other.Pack.2:/Custom/Clothing/Female/b/Shoes/Shoes.vam\", \"internalId\" : \"b:Shoes\", \"enabled\" : \"true\" }," +
            "                  { \"id\" : \"Off.Pack.1:/Custom/Clothing/Female/c/Hat/Hat.vam\", \"enabled\" : \"false\" } ]," +
            "   \"hair\" : [ { \"id\" : \"Hair.Pack.1:/Custom/Hair/Female/h/Bob/Bob.vam\", \"internalId\" : \"h:Bob\", \"enabled\" : \"true\" } ]," +
            "   \"morphs\" : [ { \"uid\" : \"m1\", \"name\" : \"m1\", \"value\" : \"0.5\" } ] }," +
            " { \"id\" : \"textures\", \"faceDiffuseUrl\" : \"SELF:/t/face.jpg\", \"torsoDecalUrl\" : \"SELF:/t/tat.png\" }," +
            " { \"id\" : \"skin\", \"Gloss\" : \"4\" }, { \"id\" : \"irises\", \"Irises\" : \"Blue\" }," +
            " { \"id\" : \"BreastControl\", \"mass\" : \"1\" } ] }";

        [Fact]
        public void ProjectsWholeTypesItemsTexturesMaterialsAndMorphs()
        {
            List<ContentPart> parts = VpbContentParts.Project(JSON.Parse(Appearance).AsObject, "Creator.Pkg.1", VpbResourceType.Appearance);

            Assert.Contains(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Appearance);
            Assert.Contains(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Clothing && p.Count == 2);
            Assert.Contains(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.BreastPhysics);
            Assert.DoesNotContain(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Pose);

            List<ContentPart> clothing = parts.FindAll(p => p.Kind == ContentPartKind.ClothingItem);
            Assert.Equal(2, clothing.Count);
            Assert.Equal("a:Dress", clothing[0].DisplayName);
            Assert.Equal("Creator.Pkg.1", clothing[0].PackageUid);
            Assert.Equal("Other.Pack.2", clothing[1].PackageUid);
            Assert.Single(parts.FindAll(p => p.Kind == ContentPartKind.HairItem));

            List<ContentPart> slots = parts.FindAll(p => p.Kind == ContentPartKind.SkinSlot);
            Assert.Equal(2, slots.Count);
            Assert.Contains(slots, p => p.DisplayName == "Face Diffuse" && p.ItemUid == "faceDiffuseUrl" && p.StorableId == "textures" && p.PackageUid == "Creator.Pkg.1");
            Assert.Contains(slots, p => p.DisplayName == "Torso Decal" && p.Detail == "SELF:/t/tat.png");
            List<ContentPart> materials = parts.FindAll(p => p.Kind == ContentPartKind.Material);
            Assert.Equal(2, materials.Count);
            Assert.Contains(materials, p => p.DisplayName == "Irises" && p.StorableId == "irises" && p.Count == 1);
            Assert.Contains(materials, p => p.DisplayName == "Skin material" && p.StorableId == "skin");
            ContentPart morph = Assert.Single(parts.FindAll(p => p.Kind == ContentPartKind.Morph));
            Assert.Equal("m1", morph.ItemUid);
            Assert.Equal("0.5", morph.Detail);
        }

        [Fact]
        public void MaterialCopyFillsWhatTheSourceLeavesOutAndSpotsWhatDidNotTake()
        {
            JSONClass defaults = JSON.Parse("{ \"Gloss\" : \"2\", \"hide\" : \"false\", \"Tint\" : { \"h\" : \"0\", \"s\" : \"0\", \"v\" : \"1\" }, \"customTexture_MainTex\" : \"\" }").AsObject;
            JSONClass source = JSON.Parse("{ \"id\" : \"irises\", \"Gloss\" : \"6.5\", \"customTexture_MainTex\" : \"Eye.Pack.latest:/Custom/e.png\", \"Unknown\" : \"x\" }").AsObject;

            JSONClass copy = VpbMaterialCopy.Overlay("irises", defaults, source);
            Assert.Equal("irises", copy["id"].Value);
            Assert.Equal("6.5", copy["Gloss"].Value);
            Assert.Equal("false", copy["hide"].Value);
            Assert.Equal("1", copy["Tint"]["v"].Value);
            Assert.Equal("", copy["Unknown"].Value);

            JSONClass took = JSON.Parse("{ \"Gloss\" : \"6.50001\", \"hide\" : \"False\", \"Tint\" : { \"h\" : \"0\", \"s\" : \"0\", \"v\" : \"1\" }, \"customTexture_MainTex\" : \"Eye.Pack.3:/Custom/e.png\" }").AsObject;
            Assert.Equal(0, VpbMaterialCopy.CountDifferences(copy, took, null));

            JSONClass partly = JSON.Parse("{ \"Gloss\" : \"2\", \"hide\" : \"false\", \"Tint\" : { \"h\" : \"0\", \"s\" : \"0\", \"v\" : \"0.5\" }, \"customTexture_MainTex\" : \"Eye.Pack.3:/Custom/e.png\" }").AsObject;
            var names = new List<string>();
            Assert.Equal(2, VpbMaterialCopy.CountDifferences(copy, partly, names));
            Assert.Contains("Gloss", names);
            Assert.Contains("Tint", names);
        }

        [Fact]
        public void ReadsImageSizeFromPngAndJpegHeaders()
        {
            foreach (System.Drawing.Imaging.ImageFormat format in new[] { System.Drawing.Imaging.ImageFormat.Png, System.Drawing.Imaging.ImageFormat.Jpeg })
            {
                using (var bmp = new System.Drawing.Bitmap(37, 21))
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, format);
                    int w, h;
                    bool jpeg;
                    Assert.True(ContentThumbs.TryReadDimensions(ms.ToArray(), (int)ms.Length, out w, out h, out jpeg));
                    Assert.Equal(37, w);
                    Assert.Equal(21, h);
                    Assert.Equal(format == System.Drawing.Imaging.ImageFormat.Jpeg, jpeg);
                }
            }
            int a, b;
            bool j;
            Assert.False(ContentThumbs.TryReadDimensions(new byte[40], 40, out a, out b, out j));
        }

        [Fact]
        public void TextureSlotsMapParamsPresetReferencesAndFileNames()
        {
            Assert.Equal("torsoDecalUrl", TextureSlots.ParamFor("torso", "Decal"));
            Assert.Equal("customTexture_MainTex", TextureSlots.ParamFor("irises", "Diffuse"));
            Assert.Null(TextureSlots.ParamFor("irises", "Detail"));
            Assert.Null(TextureSlots.ParamFor(null, "Decal"));

            string target, type;
            Assert.True(TextureSlots.TryFromParam("textures", "genitalsGlossUrl", out target, out type));
            Assert.Equal("genitals", target);
            Assert.Equal("Gloss", type);
            Assert.True(TextureSlots.TryFromParam("MaleEyelashes", "customTexture_BumpMap", out target, out type));
            Assert.Equal("lashes", target);
            Assert.Equal("Normal", type);
            Assert.False(TextureSlots.TryFromParam("textures", "faceUrl", out target, out type));
            Assert.False(TextureSlots.TryFromParam("skin", "customTexture_MainTex", out target, out type));

            var refs = new Dictionary<string, SlotChoice>();
            TextureSlots.CollectReferences(JSON.Parse(Appearance), "Creator.Pkg.1", "used by X", refs);
            Assert.Equal(2, refs.Count);
            SlotChoice tat = refs[TextureSlots.KeyFor("Creator.Pkg.7", "t/tat.png")];
            Assert.True(tat.IsComplete);
            Assert.Equal("torso", tat.Target);
            Assert.Equal("Decal", tat.Type);
            Assert.Equal("used by X", tat.Reason);

            SlotChoice named = TextureSlots.FromName("Custom/Atom/Person/Textures/Anna/Anna_face_D.jpg");
            Assert.Equal("face", named.Target);
            Assert.Equal("Diffuse", named.Type);
            SlotChoice tattoo = TextureSlots.FromName("Custom/Textures/Tattoos/dragon.png");
            Assert.Null(tattoo.Target);
            Assert.Equal("Decal", tattoo.Type);
            Assert.False(tattoo.IsComplete);
            Assert.Equal("Diffuse", TextureSlots.FromName("Custom/Textures/x/Anna_brown_face_D.jpg").Type);

            const string eyes = "{ \"storables\" : [ { \"id\" : \"irises\", \"customTexture_MainTex\" : \"Eye.Pack.2:/Custom/Eyes/blue.png\", \"Irises\" : \"Blue\" } ] }";
            List<ContentPart> eyeParts = VpbContentParts.Project(JSON.Parse(eyes).AsObject, "Creator.Pkg.1", null);
            Assert.Contains(eyeParts, p => p.Kind == ContentPartKind.SkinSlot && p.StorableId == "irises" && p.DisplayName == "Irises Diffuse" && p.PackageUid == "Eye.Pack.2");

            SlotChoice unknown = TextureSlots.FromName("Custom/Textures/x/image01.png");
            Assert.Null(unknown.Target);
            Assert.Null(unknown.Type);
        }

        [Fact]
        public void ASkinPresetIsNotOfferedAsAWholeAppearance()
        {
            string skin = "{ \"storables\" : [ { \"id\" : \"geometry\", \"character\" : \"Female 1\" }, { \"id\" : \"textures\", \"faceDiffuseUrl\" : \"SELF:/t/face.jpg\" }, { \"id\" : \"skin\", \"Gloss\" : \"4\" } ] }";
            List<ContentPart> parts = VpbContentParts.Project(JSON.Parse(skin).AsObject, "P.1", VpbResourceType.Skin);
            Assert.DoesNotContain(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Appearance);
            Assert.Contains(parts, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Skin);
        }

        [Fact]
        public void ATypedPresetOffersOnlyItsOwnType()
        {
            string pose = "{ \"storables\" : [ { \"id\" : \"geometry\", \"morphs\" : [ { \"uid\" : \"m1\", \"value\" : \"1\" } ] }, { \"id\" : \"hipControl\", \"position\" : { \"x\" : \"0\" } } ] }";
            List<ContentPart> parts = VpbContentParts.Project(JSON.Parse(pose).AsObject, "P.1", VpbResourceType.Pose);
            Assert.Single(parts);
            Assert.Equal(VpbResourceType.Pose, parts[0].Type);

            List<ContentPart> atom = VpbContentParts.Project(JSON.Parse(pose).AsObject, "P.1", null);
            Assert.Contains(atom, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Morphs);
            Assert.Contains(atom, p => p.Kind == ContentPartKind.WholeType && p.Type == VpbResourceType.Pose);
        }

        [Fact]
        public void ListsWhatEachPresetOfARealPackageOffers()
        {
            string var = @"E:\VaM backup\AddonPackages\caelryn\caelryn.Ada_Wong.6.var";
            if (!File.Exists(var)) return;
            var lines = new List<string>();
            foreach (ContentEntry e in VpbContentCatalog.Read(var, 0))
            {
                VpbResourceType? own = VpbContentCatalog.OwnTypeOf(e.Kind);
                if (own == null) continue;
                string text;
                using (var zip = new ZipFile(File.OpenRead(var)))
                using (var reader = new StreamReader(zip.GetInputStream(zip.GetEntry(e.InternalPath))))
                    text = reader.ReadToEnd();
                var offered = new List<string>();
                foreach (ContentPart p in VpbContentParts.Project(JSON.Parse(text).AsObject, "caelryn.Ada_Wong.6", own))
                {
                    if (p.Kind == ContentPartKind.WholeType) offered.Add(p.Type.ToString());
                    if (own != VpbResourceType.Appearance) Assert.True(p.Kind != ContentPartKind.WholeType || p.Type == own, e.InternalPath + " offers " + p.Type);
                }
                lines.Add(VpbContentCatalog.LeafOf(e.InternalPath) + " [" + own + "] -> " + string.Join(",", offered.ToArray()));
            }
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "vpb-ada-offers.txt"), lines.ToArray());
            Assert.NotEmpty(lines);
        }

        [Fact]
        public void BackRestoresThePreviousPageAndClosesOnTheFirst()
        {
            var nav = new ContentsNav();
            ContentsPage pkg = nav.Push(new ContentsPage { Kind = ContentsPageKind.Package, PkgUid = "A.B.1" });
            pkg.ScrollY = 420f;
            pkg.FilterText = "dress";
            pkg.Collapsed.Add("Scenes");
            nav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = "A.B.1", InternalPath = "Custom/Atom/Person/Appearance/Preset_X.vap" });
            Assert.Same(nav.Current, nav.Push(new ContentsPage { Kind = ContentsPageKind.Source, PkgUid = "a.b.1", InternalPath = "custom/atom/person/appearance/preset_x.vap" }));
            Assert.Equal(2, nav.Count);

            Assert.True(nav.Pop());
            Assert.Same(pkg, nav.Current);
            Assert.Equal(420f, nav.Current.ScrollY);
            Assert.Equal("dress", nav.Current.FilterText);
            Assert.Contains("Scenes", nav.Current.Collapsed);

            Assert.False(nav.Pop());
            Assert.Same(pkg, nav.Current);

            for (int i = 0; i < ContentsNav.MaxDepth + 5; i++)
                nav.Push(new ContentsPage { Kind = ContentsPageKind.Scene, PkgUid = "A.B.1", InternalPath = "Saves/scene/" + i + ".json" });
            Assert.Equal(ContentsNav.MaxDepth, nav.Count);
        }
    }
}
