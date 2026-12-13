using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using SimpleJSON;
using UnityEngine;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class TextureCacheUpgradeTests
    {
        public TextureCacheUpgradeTests(VamFixture vam) { }

        private static int payloadReads;

        private static bool CountPayloadRead(ref byte[] __result)
        {
            payloadReads++;
            __result = null;
            return false;
        }

        [Fact]
        public void ExistingUpgradePathDoesNotReadPixelsForCurrentMetadata()
        {
            using (var install = new TempInstall("metadata-upgrade"))
            {
                string path = install.PathTo("current.zvamcache");
                File.WriteAllBytes(path, new byte[] { 1 });
                File.WriteAllText(path + "meta", Metadata(TextureFormat.RGBA32, false, false).ToString());
                var manager = (ImageLoadingMgr)FormatterServices.GetUninitializedObject(typeof(ImageLoadingMgr));
                FieldInfo cache = AccessTools.Field(typeof(ImageLoadingMgr), "metadataCache");
                cache.SetValue(manager, Activator.CreateInstance(cache.FieldType));
                AccessTools.Field(typeof(ImageLoadingMgr), "metadataCacheLock").SetValue(manager, new object());
                MethodInfo payload = AccessTools.Method(typeof(ImageLoadingMgr), "FastGetDecompressed", new[] { typeof(string) });
                var harmony = new Harmony("vpb.tests.metadata-upgrade");
                payloadReads = 0;
                try
                {
                    harmony.Patch(payload, prefix: new HarmonyMethod(typeof(TextureCacheUpgradeTests), "CountPayloadRead"));
                    AccessTools.Method(typeof(ImageLoadingMgr), "TryUpgradeExistingZstdMeta")
                        .Invoke(manager, new object[] { path, false });
                    Assert.Equal(0, payloadReads);
                }
                finally
                {
                    harmony.Unpatch(payload, HarmonyPatchType.All, harmony.Id);
                }
            }
        }

        private static JSONNode Metadata(TextureFormat format, bool fullChain, bool queueMips)
        {
            var meta = new JSONClass();
            meta["width"].AsInt = 64;
            meta["height"].AsInt = 64;
            meta["format"] = format.ToString();
            int length = fullChain
                ? TextureUtil.GetExpectedFullMipChainSize(64, 64, format)
                : TextureUtil.GetExpectedRawDataSize(64, 64, format);
            TextureUtil.WriteMipFieldsToMeta(meta, 64, 64, format, length, queueMips);
            TextureUtil.WriteCacheVersionToMeta(meta);
            return meta;
        }

        private static bool NeedsPayload(JSONNode meta, bool queueMips)
        {
            MethodInfo method = typeof(ImageLoadingMgr).GetMethod("ExistingZstdMetaNeedsUpgrade",
                BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(JSONNode), typeof(bool) }, null);
            Assert.True(method != null,
                "Existing texture caches need a metadata check before a migration reads their full pixel payload.");
            return (bool)method.Invoke(null, new object[] { meta, queueMips });
        }

        [Theory]
        [InlineData(TextureFormat.RGBA32, false, false)]
        [InlineData(TextureFormat.RGBA32, false, true)]
        [InlineData(TextureFormat.RGBA32, true, false)]
        [InlineData(TextureFormat.RGBA32, true, true)]
        [InlineData(TextureFormat.DXT1, false, false)]
        [InlineData(TextureFormat.DXT1, false, true)]
        [InlineData(TextureFormat.DXT1, true, false)]
        [InlineData(TextureFormat.DXT5, false, true)]
        [InlineData(TextureFormat.DXT5, true, true)]
        public void CurrentWriterMetadataDoesNotRequireAnotherPayloadRead(TextureFormat format, bool fullChain, bool queueMips)
        {
            Assert.False(NeedsPayload(Metadata(format, fullChain, queueMips), queueMips),
                "Loading a texture whose cache metadata is already complete must not decompress it again just to check migration.");
        }

        [Fact]
        public void ANewMipRequestStillUpgradesUncompressedBaseMetadata()
        {
            Assert.True(NeedsPayload(Metadata(TextureFormat.RGBA32, false, false), true),
                "A new mip request must still upgrade a base-only cache that can generate mip levels.");
            Assert.False(NeedsPayload(Metadata(TextureFormat.RGBA32, false, true), false),
                "A request without mips must not downgrade a cache that already records generated mips.");
        }

        [Theory]
        [InlineData("mipStorage", "")]
        [InlineData("mipStorage", "unknown")]
        [InlineData("mipCount", "0")]
        [InlineData("mipCount", "2")]
        [InlineData("createMipMaps", "invalid")]
        [InlineData("format", "invalid")]
        [InlineData("width", "0")]
        [InlineData("height", "8193")]
        [InlineData("vpbVer", "0")]
        public void IncompleteOrInvalidMetadataKeepsThePayloadValidationPath(string field, string value)
        {
            JSONNode meta = Metadata(TextureFormat.RGBA32, false, false);
            meta[field] = value;
            Assert.True(NeedsPayload(meta, false),
                "Incomplete or inconsistent cache metadata must retain the existing payload validation and repair path.");
        }

        [Fact]
        public void MissingMipIntentAndInconsistentFullChainsAreNotSkipped()
        {
            JSONNode missing = Metadata(TextureFormat.RGBA32, false, false);
            missing.Remove("createMipMaps");
            Assert.True(NeedsPayload(missing, false));
            JSONNode full = Metadata(TextureFormat.DXT5, true, true);
            full["createMipMaps"].AsBool = false;
            Assert.True(NeedsPayload(full, false));
            Assert.True(NeedsPayload(null, false));
        }

        private static object NewRequests()
        {
            Type type = typeof(ImageLoadingMgr).GetNestedType("ZstdMetaUpgradeRequests", BindingFlags.NonPublic);
            Assert.True(type != null,
                "Concurrent migration requests for one texture cache must share one pending worker.");
            return Activator.CreateInstance(type, true);
        }

        private static object Call(object target, string method, params object[] arguments)
        {
            MethodInfo member = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.True(member != null, "The texture metadata migration request must support " + method + ".");
            return member.Invoke(target, arguments);
        }

        [Fact]
        public void DuplicateMetadataUpgradesShareAWorkerAndPreserveStrongerMipIntent()
        {
            object requests = NewRequests();
            object[] first = { "cache.zvamcache", false, null };
            Assert.True((bool)Call(requests, "TryBegin", first));
            object request = first[2];
            object[] duplicate = { "cache.zvamcache", true, null };
            Assert.False((bool)Call(requests, "TryBegin", duplicate));
            Assert.Same(request, duplicate[2]);
            Assert.True((bool)Call(requests, "GetMipIntent", request));
            Assert.True((bool)Call(requests, "Complete", "cache.zvamcache", request, false),
                "A mip request arriving during a base-only migration must receive its own validation pass.");
            Assert.False((bool)Call(requests, "Complete", "cache.zvamcache", request, true));
            object[] next = { "cache.zvamcache", false, null };
            Assert.True((bool)Call(requests, "TryBegin", next));
        }

        [Fact]
        public void FailedDispatchReleasesOnlyItsOwnMetadataRequest()
        {
            object requests = NewRequests();
            object[] first = { "cache.zvamcache", false, null };
            Assert.True((bool)Call(requests, "TryBegin", first));
            object oldRequest = first[2];
            Call(requests, "Cancel", "cache.zvamcache", oldRequest);
            object[] replacement = { "cache.zvamcache", false, null };
            Assert.True((bool)Call(requests, "TryBegin", replacement));
            Call(requests, "Cancel", "cache.zvamcache", oldRequest);
            object[] duplicate = { "cache.zvamcache", false, null };
            Assert.False((bool)Call(requests, "TryBegin", duplicate),
                "A completed worker must not remove a newer migration for the same cache.");
            Assert.False((bool)Call(requests, "Complete", "cache.zvamcache", replacement[2], false));
        }
    }
}
