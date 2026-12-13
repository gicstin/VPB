using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace VPB.Tests.Runtime
{
    [VpbRuntimeSuite(Name = "ThumbnailPersistence", Order = 12)]
    public static class ThumbnailPersistenceSuite
    {
        private sealed class Fixture : IDisposable
        {
            internal readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "vpb-thumb-persist-" + Guid.NewGuid().ToString("N"));
            internal readonly GalleryThumbnailCache Cache;
            internal readonly string ImagePath;
            internal readonly long LastWriteTime;
            internal readonly Texture2D Texture;
            internal readonly CustomImageLoaderThreaded.QueuedImage Image;

            internal Fixture(int width, int height)
            {
                Cache = new GalleryThumbnailCache(DirectoryPath);
                ImagePath = Path.Combine(DirectoryPath, "preview.png");
                File.WriteAllBytes(ImagePath, new byte[] { 1 });
                LastWriteTime = File.GetLastWriteTime(ImagePath).ToFileTime();
                Texture = new Texture2D(width, height, TextureFormat.RGB24, false);
                Texture.LoadRawTextureData(new byte[width * height * 3]);
                Texture.Apply(false, false);
                Image = new CustomImageLoaderThreaded.QueuedImage
                {
                    imgPath = ImagePath,
                    isThumbnail = true,
                    tex = Texture,
                    turboJpegScaleDenom = 4
                };
            }

            internal bool Read(out int width, out int height)
            {
                byte[] data;
                TextureFormat format;
                bool hit = Cache.TryGetThumbnail(ImagePath, LastWriteTime, out data, out width, out height, out format, 4);
                if (data != null) ByteArrayPool.Return(data);
                return hit;
            }

            public void Dispose()
            {
                Image.Reset();
                UnityEngine.Object.DestroyImmediate(Texture);
                Cache.Close();
                Directory.Delete(DirectoryPath, true);
            }
        }

        [VpbRuntimeTest]
        public static void PausedThumbnailSaveRemainsEligibleForDeferredPersistence()
        {
            using (var fixture = new Fixture(4, 4))
            {
                fixture.Cache.SavingPaused = true;
                bool suppressNativeWrite = false;
                fixture.Image.TrySaveGalleryThumbnail(fixture.Cache, ref suppressNativeWrite);
                RuntimeAssert.True(suppressNativeWrite,
                    "Deferring a gallery save must not trigger a synchronous native texture cache write.");
                RuntimeAssert.False(fixture.Image.loadedFromGalleryCache,
                    "A paused save must leave the gallery callback eligible to queue delayed persistence.");
                int width, height;
                RuntimeAssert.False(fixture.Read(out width, out height), "A paused save must not append a cache entry.");
                fixture.Cache.SavingPaused = false;
                fixture.Image.TrySaveGalleryThumbnail(fixture.Cache, ref suppressNativeWrite);
                RuntimeAssert.True(fixture.Image.loadedFromGalleryCache && fixture.Read(out width, out height),
                    "A resumed square thumbnail save must publish a readable cache entry.");
            }
        }

        [VpbRuntimeTest]
        public static IEnumerator RectangularThumbnailUsesTheDeferredSquareWriter()
        {
            using (var fixture = new Fixture(8, 4))
            {
                bool suppressNativeWrite = false;
                fixture.Image.TrySaveGalleryThumbnail(fixture.Cache, ref suppressNativeWrite);
                RuntimeAssert.True(suppressNativeWrite && !fixture.Image.loadedFromGalleryCache,
                    "A rectangular thumbnail must reach the deferred square writer without a native disk write.");
                int width, height;
                RuntimeAssert.False(fixture.Read(out width, out height),
                    "The direct writer must not append a rectangular entry that the cache reader rejects.");
                yield return fixture.Cache.GenerateAndSaveThumbnailRoutine(
                    fixture.ImagePath, fixture.Texture, fixture.LastWriteTime, 4);
                RuntimeAssert.True(fixture.Read(out width, out height),
                    "The deferred square thumbnail must be reusable without decoding its source again.");
                RuntimeAssert.Equal(256, width, "Deferred persistence must preserve the gallery's square thumbnail size.");
                RuntimeAssert.Equal(width, height, "Deferred persistence must preserve the reader's square cache contract.");
            }
        }

        [VpbRuntimeTest]
        public static void AClosedCacheDoesNotReportTheThumbnailAsPersisted()
        {
            using (var fixture = new Fixture(4, 4))
            {
                fixture.Cache.Close();
                bool suppressNativeWrite = false;
                fixture.Image.TrySaveGalleryThumbnail(fixture.Cache, ref suppressNativeWrite);
                RuntimeAssert.True(suppressNativeWrite && !fixture.Image.loadedFromGalleryCache,
                    "A failed gallery write must preserve deferred-save eligibility without moving disk work into native completion.");
            }
        }

        [VpbRuntimeTest]
        public static void CacheSaveReportsOnlyReadablePersistedEntries()
        {
            using (var fixture = new Fixture(4, 4))
            {
                byte[] pixels = new byte[48];
                fixture.Cache.SavingPaused = true;
                RuntimeAssert.False(fixture.Cache.TrySaveThumbnail(fixture.ImagePath, pixels, pixels.Length,
                    4, 4, TextureFormat.RGB24, fixture.LastWriteTime, 4),
                    "The cache must report a paused write as deferred.");
                fixture.Cache.SavingPaused = false;
                RuntimeAssert.False(fixture.Cache.TrySaveThumbnail(fixture.ImagePath, pixels, pixels.Length,
                    8, 2, TextureFormat.RGB24, fixture.LastWriteTime, 4),
                    "The cache must reject non-square entries before appending unusable pixels.");
                RuntimeAssert.True(fixture.Cache.TrySaveThumbnail(fixture.ImagePath, pixels, pixels.Length,
                    4, 4, TextureFormat.RGB24, fixture.LastWriteTime, 4),
                    "A successful cache write must report its readable entry.");
            }
        }
    }
}
