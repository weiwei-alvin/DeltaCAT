using System.Reflection;
using DeltaCAT.Domain;

namespace DeltaCAT.Tests;

public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Domain_HasZeroReferences_ToWordWpfOpenXmlOrSqlite()
    {
        Assembly domainAssembly = typeof(DocumentRole).Assembly;
        AssemblyName[] referenced = domainAssembly.GetReferencedAssemblies();

        string[] forbiddenPrefixes =
        [
            "Microsoft.Data.Sqlite",
            "SQLitePCLRaw",
            "DocumentFormat.OpenXml",
            "Microsoft.Office",
            "Interop.Word",
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Xaml"
        ];

        foreach (AssemblyName refName in referenced)
        {
            string name = refName.Name ?? string.Empty;
            foreach (string forbidden in forbiddenPrefixes)
            {
                Assert.DoesNotContain(forbidden, name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
