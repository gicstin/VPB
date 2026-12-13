using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace VPB
{
    public partial class GalleryPanel
    {
        private DuplicateScan duplicateScan;
        private bool lastShowDuplicates;
        private bool duplicateGridNeedsRefresh;

        private static bool ShowGalleryDuplicates
        {
            get { return Settings.Instance != null && Settings.Instance.ShowGalleryDuplicates != null && Settings.Instance.ShowGalleryDuplicates.Value; }
        }

        private List<FileEntry> DisplayedFiles
        {
            get
            {
                if (duplicateScan != null && duplicateScan.Visible != null)
                {
                    if (duplicateScan.Matches(currentFilteredFiles)) return duplicateScan.Visible;
                    CancelDuplicateGalleryRows();
                }
                return currentFilteredFiles;
            }
        }

        private void CancelDuplicateGalleryRows()
        {
            if (duplicateScan == null) return;
            duplicateGridNeedsRefresh |= duplicateScan.Visible != null;
            duplicateScan.Cancelled = true;
            duplicateScan = null;
        }

        private void UpdateDuplicateGalleryRows()
        {
            bool show = ShowGalleryDuplicates;
            if (lastShowDuplicates != show)
            {
                lastShowDuplicates = show;
                CancelDuplicateGalleryRows();
                if (globalSourceFilterMenuRoot != null && globalSourceFilterMenuRoot.activeSelf)
                    RebuildGlobalSourceFilterMenuOptions();
            }

            bool browse = !show && !settingsListViewActive && !cleanupModeActive && activeContentType != ContentType.History;
            if (!browse || (duplicateScan != null && !duplicateScan.Matches(currentFilteredFiles)))
                CancelDuplicateGalleryRows();

            if (refreshCoroutine != null || recyclingGrid == null) return;

            if (browse && duplicateScan == null && currentFilteredFiles.Count > 1)
            {
                duplicateScan = new DuplicateScan(currentFilteredFiles);
                duplicateScan.Enqueue();
            }
            if (duplicateScan != null && duplicateScan.Ready)
            {
                duplicateScan.Ready = false;
                duplicateScan.Published = true;
                duplicateScan.Visible = duplicateScan.Result;
                duplicateScan.Result = null;
                duplicateGridNeedsRefresh |= duplicateScan.Visible != null;
                if (duplicateScan.Error != null)
                    LogUtil.LogWarning("[VPB] Could not compare duplicate gallery entries: " + duplicateScan.Error);
            }
            if (duplicateGridNeedsRefresh && !_quietGalleryRefresh)
            {
                duplicateGridNeedsRefresh = false;
                if (duplicateScan != null && duplicateScan.Hidden != null)
                {
                    DropCollapsedSelections(duplicateScan.Hidden);
                    duplicateScan.Hidden = null;
                }
                InvalidateGridLabelDualBandCache();
                RefreshRecycleGridAfterFilterChange();
                UpdatePaginationText();
                UpdateSelectionContextMenu();
            }
        }

        private void DropCollapsedSelections(HashSet<string> hidden)
        {
            if (selectedFiles == null || selectedFiles.Count == 0 || hidden == null) return;
            bool changed = false;
            for (int i = selectedFiles.Count - 1; i >= 0; i--)
            {
                FileEntry row = selectedFiles[i];
                if (row == null || !hidden.Contains(row.Uid)) continue;
                selectedFilePaths.Remove(string.IsNullOrEmpty(row.Path) ? row.Uid : row.Path);
                selectedFiles.RemoveAt(i);
                changed = true;
            }
            if (!changed) return;
            DetailStripUnlockAfterExternalSelectionChange();
            FileEntry anchor = selectedFiles.Count > 0 ? selectedFiles[0] : null;
            selectedPath = anchor == null ? null : anchor.Path;
            selectionAnchorPath = null;
            selectionAnchorIdentityKey = null;
            SetSelectionAnchor(anchor, false);
            RefreshSelectionVisuals();
        }

        internal sealed class DuplicateScan
        {
            private readonly List<FileEntry> source;
            private readonly List<FileEntry>.Enumerator version;
            private FileEntry[] snapshot;
            internal volatile bool Cancelled;
            internal volatile bool Ready;
            internal bool Published;
            internal List<FileEntry> Result;
            internal List<FileEntry> Visible;
            internal HashSet<string> Hidden;
            internal string Error;

            internal DuplicateScan(List<FileEntry> rows)
            {
                source = rows;
                version = rows.GetEnumerator();
                snapshot = rows.ToArray();
            }

            internal bool Matches(List<FileEntry> rows)
            {
                if (!ReferenceEquals(rows, source)) return false;
                // A filter can rewrite the same list in place without changing its count.
                var probe = version;
                try { probe.MoveNext(); return true; }
                catch (InvalidOperationException) { return false; }
            }

            private static readonly Queue<DuplicateScan> pending = new Queue<DuplicateScan>();
            private static int workers;

            internal void Enqueue()
            {
                lock (pending)
                {
                    pending.Enqueue(this);
                    if (workers >= 2) return;
                    workers++;
                    ThreadPool.QueueUserWorkItem(ProcessQueue);
                }
            }

            private static void ProcessQueue(object unused)
            {
                while (true)
                {
                    DuplicateScan scan;
                    lock (pending)
                    {
                        if (pending.Count == 0)
                        {
                            workers--;
                            return;
                        }
                        scan = pending.Dequeue();
                    }
                    scan.Run();
                }
            }

            internal void Run()
            {
                try { if (!Cancelled) FindDuplicates(); }
                catch (Exception ex) { Error = ex.Message; }
                finally { snapshot = null; Ready = true; }
            }

            private void FindDuplicates()
            {
                var first = new Dictionary<string, VarFileEntry>(StringComparer.Ordinal);
                var archives = new Dictionary<string, List<VarFileEntry>>(StringComparer.OrdinalIgnoreCase);
                foreach (FileEntry file in snapshot)
                {
                    if (Cancelled) return;
                    VarFileEntry row = file as VarFileEntry;
                    if (row == null) continue;
                    string key = GalleryDuplicateFingerprint.GroupKey(row.InternalPath);
                    if (key == null) continue;
                    VarFileEntry previous;
                    if (!first.TryGetValue(key, out previous))
                    {
                        first.Add(key, row);
                        continue;
                    }
                    if (previous != null)
                    {
                        AddArchiveCandidate(archives, previous);
                        first[key] = null;
                    }
                    AddArchiveCandidate(archives, row);
                }

                var hidden = new HashSet<string>(StringComparer.Ordinal);
                var winners = new Dictionary<string, VarFileEntry>(StringComparer.Ordinal);
                var standaloneWinners = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in archives)
                {
                    if (Cancelled) return;
                    var values = ReadArchive(group.Key, group.Value);
                    if (values == null) continue;
                    for (int i = 0; i < group.Value.Count; i++)
                    {
                        CachedFingerprint value = values[i];
                        if (value == null || value.Hash == null) continue;
                        VarFileEntry row = group.Value[i];
                        string identity = GalleryDuplicateFingerprint.GroupKey(row.InternalPath) + "|" + value.Hash;
                        VarFileEntry winner;
                        if (winners.TryGetValue(identity, out winner))
                        {
                            if (row.Uid == winner.Uid) continue;
                            bool winnerStandalone = standaloneWinners.Contains(identity);
                            bool prefer = value.Standalone == winnerStandalone
                                ? string.CompareOrdinal(row.Uid, winner.Uid) < 0 : value.Standalone;
                            hidden.Add(prefer ? winner.Uid : row.Uid);
                            if (!prefer) continue;
                        }
                        winners[identity] = row;
                        if (value.Standalone) standaloneWinners.Add(identity);
                    }
                }
                if (Cancelled || hidden.Count == 0) return;
                var visible = new List<FileEntry>(snapshot.Length);
                foreach (FileEntry row in snapshot)
                    if (row == null || !(row is VarFileEntry) || !hidden.Contains(row.Uid)) visible.Add(row);
                Hidden = hidden;
                Result = visible;
            }

            private sealed class CachedFingerprint
            {
                internal long Length;
                internal DateTime Modified;
                internal string Hash;
                internal bool Standalone;
            }

            private static readonly Dictionary<string, CachedFingerprint> fingerprints =
                new Dictionary<string, CachedFingerprint>(StringComparer.Ordinal);

            private static readonly Queue<string> insertionOrder = new Queue<string>();

            private static void AddArchiveCandidate(Dictionary<string, List<VarFileEntry>> archives, VarFileEntry row)
            {
                string archive = row.RowArchivePath;
                if (string.IsNullOrEmpty(archive)) return;
                List<VarFileEntry> entries;
                if (!archives.TryGetValue(archive, out entries))
                {
                    entries = new List<VarFileEntry>();
                    archives.Add(archive, entries);
                }
                entries.Add(row);
            }

            private CachedFingerprint[] ReadArchive(string path, List<VarFileEntry> rows)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) return null;
                    long length = info.Length;
                    DateTime modified = info.LastWriteTimeUtc;
                    var values = new CachedFingerprint[rows.Count];
                    GalleryDuplicateFingerprint.Archive archive = null;
                    try
                    {
                        for (int i = 0; i < rows.Count; i++)
                        {
                            if (Cancelled) return null;
                            string member = rows[i].InternalPath;
                            string key = info.FullName + "|" + member;
                            CachedFingerprint cached;
                            lock (fingerprints)
                            {
                                if (fingerprints.TryGetValue(key, out cached) && cached.Length == length && cached.Modified == modified)
                                {
                                    values[i] = cached;
                                    continue;
                                }
                            }
                            if (archive == null) archive = new GalleryDuplicateFingerprint.Archive(info.FullName, () => Cancelled);
                            var value = new CachedFingerprint { Length = length, Modified = modified };
                            value.Hash = archive.Fingerprint(member, out value.Standalone);
                            if (Cancelled) return null;
                            values[i] = value;
                        }
                    }
                    finally { if (archive != null) archive.Dispose(); }

                    info.Refresh();
                    if (!info.Exists || length != info.Length || modified != info.LastWriteTimeUtc) return null;
                    if (archive != null)
                    {
                        lock (fingerprints)
                        {
                            for (int i = 0; i < rows.Count; i++)
                            {
                                if (values[i].Hash == null) continue;
                                string key = info.FullName + "|" + rows[i].InternalPath;
                                if (!fingerprints.ContainsKey(key))
                                {
                                    if (insertionOrder.Count >= 32768) fingerprints.Remove(insertionOrder.Dequeue());
                                    insertionOrder.Enqueue(key);
                                }
                                fingerprints[key] = values[i];
                            }
                        }
                    }
                    return values;
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }
    }
}
