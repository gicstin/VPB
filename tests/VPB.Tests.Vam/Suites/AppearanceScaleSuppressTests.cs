using System.Linq;
using SimpleJSON;
using VPB.src.util;
using Xunit;

namespace VPB.Tests
{
    [Collection(VamCollection.Name)]
    public class AppearanceScaleSuppressTests
    {
        public AppearanceScaleSuppressTests(VamFixture vam) { }

        [Fact]
        public void PresetWithoutRescaleObjectGetsTargetScale()
        {
            JSONArray storables = JSON.Parse(@"{""storables"":[{""id"":""geometry"",""character"":""Female 1""}]}")["storables"].AsArray;
            AppearancePresetSuppress.SetPresetScale(storables, 0.95f);
            JSONNode rescale = storables.Childs.Single(n => n["id"].Value == "rescaleObject");
            Assert.Equal(0.95, rescale["scale"].AsFloat, 3);
            Assert.Equal(2, storables.Count);
        }

        [Fact]
        public void PresetScaleIsReplacedWithTargetScale()
        {
            JSONArray storables = JSON.Parse(@"{""storables"":[{""id"":""rescaleObject"",""scale"":""1.2""}]}")["storables"].AsArray;
            AppearancePresetSuppress.SetPresetScale(storables, 0.95f);
            JSONNode rescale = Assert.Single(storables.Childs);
            Assert.Equal(0.95, rescale["scale"].AsFloat, 3);
        }
    }
}
