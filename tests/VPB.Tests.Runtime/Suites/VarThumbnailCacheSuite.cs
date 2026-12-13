using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "VarThumbnailCache", Order = 11)]
    public static class VarThumbnailCacheSuite
    {
        private const string ImagePath = "AddonPackages/VPBTest.Thumbs.1.var:/Saves/scene/cache-test.jpg";
        private static readonly byte[] Pixels = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

        private sealed class CacheFixture : IDisposable
        {
            internal readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "vpb-thumb-cache-" + Guid.NewGuid().ToString("N"));
            internal GalleryThumbnailCache Cache;

            internal CacheFixture()
            {
                Cache = new GalleryThumbnailCache(DirectoryPath);
            }

            internal void Save(int scaleDenom)
            {
                Cache.SaveThumbnail(ImagePath, Pixels, Pixels.Length, 2, 2, TextureFormat.RGB24, 0, scaleDenom);
            }

            public void Dispose()
            {
                Cache.Close();
                Directory.Delete(DirectoryPath, true);
            }
        }

        private static CustomImageLoaderThreaded.QueuedImage Request(int scaleDenom)
        {
            return new CustomImageLoaderThreaded.QueuedImage
            {
                imgPath = ImagePath,
                isThumbnail = true,
                turboJpegScaleDenom = scaleDenom
            };
        }

        private static void AssertSourceFallback(CustomImageLoaderThreaded.QueuedImage image, GalleryThumbnailCache cache)
        {
            Exception sourceError = null;
            try { CustomImageLoaderThreaded.RunVarThumbIoRead(image, cache); }
            catch (Exception ex) { sourceError = ex; }
            RuntimeAssert.True(sourceError != null && sourceError.Message == "Path " + image.imgPath + " not found",
                "A missing source VAR must be opened when its thumbnail cache cannot serve the request.");
            RuntimeAssert.False(image.loadedFromGalleryCache, "A cache bypass or invalid entry must not be reported as a thumbnail cache hit.");
        }

        [VpbRuntimeTest]
        public static void WarmVarThumbnailLoadsWithoutOpeningItsSourceArchive()
        {
            using (var fixture = new CacheFixture())
            {
                fixture.Save(4);
                var image = Request(4);
                try
                {
                    CustomImageLoaderThreaded.RunVarThumbIoRead(image, fixture.Cache);
                    RuntimeAssert.True(image.loadedFromGalleryCache && image.preprocessed && !image.needsDecoding,
                        "A warm VAR thumbnail must reach texture upload without reading or decoding its missing source archive.");
                    RuntimeAssert.Equal(2, image.width, "The cached thumbnail width must survive the VAR reader.");
                    RuntimeAssert.Equal(2, image.height, "The cached thumbnail height must survive the VAR reader.");
                    for (int i = 0; i < Pixels.Length; i++)
                        RuntimeAssert.Equal(Pixels[i], image.raw[i], "The VAR reader must return the cached thumbnail pixels.");
                }
                finally { image.Reset(); }
            }
        }

        [VpbRuntimeTest]
        public static void VarThumbnailCacheKeepsScaleAndBypassRequestsSeparate()
        {
            using (var fixture = new CacheFixture())
            {
                fixture.Save(4);
                string tiffPath = ImagePath.Replace(".jpg", ".tif");
                fixture.Cache.SaveThumbnail(tiffPath, Pixels, Pixels.Length, 2, 2, TextureFormat.RGB24, 0, 4);
                for (int variant = 0; variant < 5; variant++)
                {
                    var image = Request(variant == 0 ? 2 : 4);
                    image.skipCache = variant == 1;
                    image.thumbnailUnityDecodeOnly = variant == 2;
                    image.onDemandCacheBuild = variant == 3;
                    image.onDemandDecodeFromSource = variant == 3;
                    if (variant == 4) image.imgPath = tiffPath;
                    try { AssertSourceFallback(image, fixture.Cache); }
                    finally { image.Reset(); }
                }
            }
        }

        [VpbRuntimeTest]
        public static void CanceledVarThumbnailDoesNotAcquireACachedPayload()
        {
            using (var fixture = new CacheFixture())
            {
                fixture.Save(1);
                var image = Request(1);
                image.cancel = true;
                try
                {
                    CustomImageLoaderThreaded.RunVarThumbIoRead(image, fixture.Cache);
                    RuntimeAssert.True(image.raw == null && !image.loadedFromGalleryCache,
                        "A canceled VAR thumbnail must not acquire a pooled cache payload.");
                }
                finally { image.Reset(); }
            }
        }

        [VpbRuntimeTest]
        public static void ReplacedVarCannotReuseItsInvalidatedThumbnail()
        {
            using (var fixture = new CacheFixture())
            {
                fixture.Save(1);
                fixture.Cache.InvalidateThumbnailsForPackageFiles(new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "VPBTest.Thumbs.1.var"
                });
                var image = Request(1);
                try { AssertSourceFallback(image, fixture.Cache); }
                finally { image.Reset(); }
            }
        }

        [VpbRuntimeTest]
        public static void CorruptVarThumbnailFallsBackToItsSource()
        {
            using (var fixture = new CacheFixture())
            {
                fixture.Save(1);
                fixture.Cache.Close();
                string path = Path.Combine(fixture.DirectoryPath, "gallery_thumbnails.bin");
                byte[] bytes = File.ReadAllBytes(path);
                bytes[bytes.Length - 1] ^= 0xff;
                File.WriteAllBytes(path, bytes);
                fixture.Cache = new GalleryThumbnailCache(fixture.DirectoryPath);
                var image = Request(1);
                try { AssertSourceFallback(image, fixture.Cache); }
                finally { image.Reset(); }
            }
        }
    }
}
