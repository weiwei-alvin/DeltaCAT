using System.Reflection;
using DeltaCAT.Application;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.Tests;

public sealed class DesktopArchitectureBoundaryTests
{
    [Fact]
    public void Domain_And_Application_HaveZeroReferences_ToWpfOpenXmlSqliteOrWord()
    {
        string[] forbiddenPrefixes =
        [
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Xaml",
            "DocumentFormat.OpenXml",
            "Microsoft.Data.Sqlite",
            "SQLitePCLRaw",
            "Microsoft.Office",
            "Interop.Word"
        ];

        Assembly[] guardedAssemblies =
        [
            typeof(DocumentRole).Assembly,
            typeof(CreateProjectAndRegisterSourcesUseCase).Assembly
        ];

        foreach (Assembly asm in guardedAssemblies)
        {
            foreach (AssemblyName refName in asm.GetReferencedAssemblies())
            {
                string name = refName.Name ?? string.Empty;
                foreach (string forbidden in forbiddenPrefixes)
                {
                    Assert.DoesNotContain(forbidden, name, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }
}
