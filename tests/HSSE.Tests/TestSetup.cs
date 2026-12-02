using System.Runtime.CompilerServices;

namespace HSSE.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Init() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
}
