using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace VPB.Tests.Static
{
    /// <summary>
    /// VaM runs VPB on Mono's .NET 3.5 profile, which has Action with at most 4 type arguments and Func with at
    /// most 5. The test projects compile the same sources against a newer framework, so a six-argument
    /// Action passes every test and only breaks the Release build against VaM (it happened in
    /// VpbMcpSceneImport). This keeps that out of src.
    /// </summary>
    public class Net35DelegateTests
    {
        [Fact]
        public void No_Action_or_Func_has_more_type_arguments_than_net35_provides()
        {
            var bad = new List<string>();
            foreach (string file in Repo.SourceFilesOnDisk())
            {
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Repo.Path_(file)));
                foreach (GenericNameSyntax g in tree.GetRoot().DescendantNodes().OfType<GenericNameSyntax>())
                {
                    string name = g.Identifier.ValueText;
                    int n = g.TypeArgumentList.Arguments.Count;
                    if ((name == "Action" && n > 4) || (name == "Func" && n > 5))
                        bad.Add(Path.GetFileName(file) + ":" + (g.GetLocation().GetLineSpan().StartLinePosition.Line + 1) + " " + g);
                }
            }
            Assert.True(bad.Count == 0, "declare a delegate type instead: " + string.Join("; ", bad));
        }
    }
}
