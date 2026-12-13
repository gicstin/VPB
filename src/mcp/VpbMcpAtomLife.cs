using System.Collections.Generic;

namespace VPB
{
    /// <summary>
    /// A token per atom life. VaM pools atoms (SuperController.PutAtomBackInPool / GetAtomOfTypeFromPool):
    /// a removed Person comes back as the same Atom object under the next add of that type, so merge_outfit
    /// and import_from_scene undo compare this token, never the object. VaM's own atom-removed and
    /// scene-loaded events end a life, as they do for VPB's import sidebar.
    /// </summary>
    internal static class VpbMcpAtomLife
    {
        private static readonly Dictionary<object, object> s_Tokens = new Dictionary<object, object>();
        private static SuperController s_Hooked;
        /// <summary>VaM's SuperController (a seam: tests hand in one whose events they fire).</summary>
        internal static System.Func<SuperController> Controller = () => SuperController.singleton;

        internal static object TokenOf(object atom)
        {
            if (atom == null) return null;
            Hook();
            object token;
            if (!s_Tokens.TryGetValue(atom, out token))
            {
                token = new object();
                s_Tokens[atom] = token;
            }
            return token;
        }

        internal static void Forget(object atom)
        {
            if (atom != null) s_Tokens.Remove(atom);
        }

        internal static void ForgetAll()
        {
            s_Tokens.Clear();
        }

        private static void Hook()
        {
            SuperController sc;
            try { sc = Controller(); } catch { return; }
            if (ReferenceEquals(sc, null) || ReferenceEquals(sc, s_Hooked)) return;
            sc.onAtomRemovedHandlers -= OnAtomRemoved;
            sc.onAtomRemovedHandlers += OnAtomRemoved;
            sc.onSceneLoadedHandlers -= ForgetAll;
            sc.onSceneLoadedHandlers += ForgetAll;
            s_Hooked = sc;
        }

        private static void OnAtomRemoved(Atom atom) { Forget(atom); }
    }
}
