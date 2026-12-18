using System.Runtime.Serialization;

namespace VPB.Tests
{
    internal static class MorphTestData
    {
        internal static DAZMorph Create()
        {
            return new DAZMorph
            {
                morphBank = (DAZMorphBank)FormatterServices.GetUninitializedObject(typeof(DAZMorphBank))
            };
        }
    }
}
