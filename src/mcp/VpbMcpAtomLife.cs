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
        /// <summary>True while VaM loads a scene (a seam). Changes are refused then: the new scene's atoms are
        /// being restored, and the load's end ends every life.</summary>
        internal static System.Func<bool> SceneLoading = () =>
        {
            SuperController sc = SuperController.singleton;
            return !ReferenceEquals(sc, null) && sc.isLoading;
        };
        internal const string LoadingRefusal = "VaM is loading a scene; try again when it finishes";
        private static int s_SceneGeneration;

        /// <summary>Goes up each time a loaded scene ends every life: compare two readings to tell whether a scene
        /// was loaded in between.</summary>
        internal static int SceneGeneration
        {
            get { Hook(); return s_SceneGeneration; }
        }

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
            s_SceneGeneration++;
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
