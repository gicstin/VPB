using System;
using System.Collections.Generic;

namespace VPB
{
    internal enum ContentsPageKind { Package, Scene, Source, Textures }

    internal sealed class ContentsPage
    {
        public ContentsPageKind Kind;
        public string PkgUid;
        public string InternalPath;
        public string AtomId;
        public string Title;
        public string HighlightPath;

        public float ScrollY;
        public string FilterText = "";
        public readonly HashSet<string> Collapsed = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> Selected = new HashSet<string>(StringComparer.Ordinal);

        public bool SameTarget(ContentsPage other)
        {
            return other != null && Kind == other.Kind
                && string.Equals(PkgUid, other.PkgUid, StringComparison.OrdinalIgnoreCase)
                && string.Equals(InternalPath ?? "", other.InternalPath ?? "", StringComparison.OrdinalIgnoreCase)
                && string.Equals(AtomId ?? "", other.AtomId ?? "", StringComparison.Ordinal);
        }
    }

    // Page history of the contents window; each page keeps its own scroll, filter and selection so Back restores it exactly.
    internal sealed class ContentsNav
    {
        internal const int MaxDepth = 32;
        private readonly List<ContentsPage> _pages = new List<ContentsPage>();

        public int Count { get { return _pages.Count; } }
        public ContentsPage Current { get { return _pages.Count > 0 ? _pages[_pages.Count - 1] : null; } }
        public ContentsPage this[int index] { get { return _pages[index]; } }

        // Re-opening the page already on top keeps its state instead of stacking a duplicate.
        public ContentsPage Push(ContentsPage page)
        {
            if (page == null) return Current;
            ContentsPage top = Current;
            if (top != null && top.SameTarget(page))
            {
                if (!string.IsNullOrEmpty(page.HighlightPath)) top.HighlightPath = page.HighlightPath;
                return top;
            }
            _pages.Add(page);
            if (_pages.Count > MaxDepth) _pages.RemoveAt(0);
            return page;
        }

        // False on the first page: the caller closes the window and the page stays for the next open.
        public bool Pop()
        {
            if (_pages.Count <= 1) return false;
            _pages.RemoveAt(_pages.Count - 1);
            return true;
        }

        public void Clear()
        {
            _pages.Clear();
        }
    }
}
