using Xunit;

namespace VPB.Tests
{
    /// <summary>
    /// VaM pools atoms (SuperController.PutAtomBackInPool): a removed Person comes back from the pool as the
    /// same object under a new add, so an undo must key on the atom's current life, not the object.
    /// </summary>
    [Collection(VamCollection.Name)]
    public class McpAtomLifeTests
    {
        public McpAtomLifeTests(VamFixture vam) { }

        [Fact]
        public void An_atom_keeps_one_token_while_it_lives()
        {
            var atom = new object();
            VpbMcpAtomLife.ForgetAll();
            Assert.Same(VpbMcpAtomLife.TokenOf(atom), VpbMcpAtomLife.TokenOf(atom));
        }

        [Fact]
        public void A_removed_atom_back_from_the_pool_gets_a_new_token()
        {
            var atom = new object();
            object before = VpbMcpAtomLife.TokenOf(atom);
            VpbMcpAtomLife.Forget(atom);
            Assert.NotSame(before, VpbMcpAtomLife.TokenOf(atom));
        }

        [Fact]
        public void A_scene_load_gives_every_atom_a_new_token()
        {
            var a = new object();
            var b = new object();
            object ta = VpbMcpAtomLife.TokenOf(a), tb = VpbMcpAtomLife.TokenOf(b);
            VpbMcpAtomLife.ForgetAll();
            Assert.NotSame(ta, VpbMcpAtomLife.TokenOf(a));
            Assert.NotSame(tb, VpbMcpAtomLife.TokenOf(b));
        }

        [Fact]
        public void Vams_atom_removed_event_ends_that_atoms_life()
        {
            var sc = Uninitialized<SuperController>();
            var atom = Uninitialized<Atom>();
            VpbMcpAtomLife.Controller = () => sc;
            try
            {
                object before = VpbMcpAtomLife.TokenOf(atom);
                Assert.NotNull(sc.onAtomRemovedHandlers);
                sc.onAtomRemovedHandlers(atom);
                Assert.NotSame(before, VpbMcpAtomLife.TokenOf(atom));
            }
            finally { VpbMcpAtomLife.Controller = () => SuperController.singleton; }
        }

        [Fact]
        public void Vams_scene_loaded_event_ends_every_atoms_life()
        {
            var sc = Uninitialized<SuperController>();
            var atom = Uninitialized<Atom>();
            VpbMcpAtomLife.Controller = () => sc;
            try
            {
                object before = VpbMcpAtomLife.TokenOf(atom);
                Assert.NotNull(sc.onSceneLoadedHandlers);
                sc.onSceneLoadedHandlers();
                Assert.NotSame(before, VpbMcpAtomLife.TokenOf(atom));
            }
            finally { VpbMcpAtomLife.Controller = () => SuperController.singleton; }
        }

        private static T Uninitialized<T>()
        {
            // Unity objects cannot be constructed outside the engine; their event fields work without it.
            return (T)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(T));
        }

        [Fact]
        public void No_atom_has_no_token()
        {
            Assert.Null(VpbMcpAtomLife.TokenOf(null));
        }
    }
}
