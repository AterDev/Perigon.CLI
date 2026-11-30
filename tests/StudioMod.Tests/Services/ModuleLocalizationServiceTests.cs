using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CoreMod.Services;
using Xunit;

namespace CoreMod.Tests.Services;

public sealed class ModuleLocalizationServiceTests
{
    [Fact]
    public void Pack_ShouldIncludeOnlySelectedBackendPrefixAndFrontendModule()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            ModuleLocalizationService.Pack(
                zip,
                solution.Root,
                "AuditMod",
                solution.Frontend);
        }

        archive.Position = 0;
        using var packed = new ZipArchive(archive, ZipArchiveMode.Read);
        Assert.Contains("Localization/Backend/Localizer.en-US.resx", packed.Entries.Select(entry => entry.FullName));
        Assert.Contains("Localization/Backend/Localizer.zh-CN.resx", packed.Entries.Select(entry => entry.FullName));
        Assert.Contains("Localization/Frontend/en-US.json", packed.Entries.Select(entry => entry.FullName));
        Assert.Contains("Localization/Frontend/zh-CN.json", packed.Entries.Select(entry => entry.FullName));

        string englishResources = ReadEntry(packed, "Localization/Backend/Localizer.en-US.resx");
        Assert.Contains("Audit_RecordNotFound", englishResources);
        Assert.DoesNotContain("System_NoPermission", englishResources);

        using JsonDocument englishFrontend = JsonDocument.Parse(
            ReadEntry(packed, "Localization/Frontend/en-US.json"));
        Assert.True(englishFrontend.RootElement.TryGetProperty("audit", out JsonElement audit));
        Assert.Equal("Record missing", audit.GetProperty("recordNotFound").GetString());
        Assert.False(englishFrontend.RootElement.TryGetProperty("system", out _));
    }

    [Fact]
    public void Pack_ShouldRejectCultureWithoutModuleBackendKeys()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        File.WriteAllText(
            solution.GetBackendResource("zh-CN"),
            ResourceFile(("System_NoPermission", "没有权限")));
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            Assert.Throws<InvalidDataException>(() => ModuleLocalizationService.Pack(
                zip,
                solution.Root,
                "AuditMod",
                solution.Frontend));
        }
    }

    [Fact]
    public void Install_ShouldMergeResourcesAndPreserveExistingKeys()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        string extractedRoot = Path.Combine(solution.Root, "extracted");
        Directory.CreateDirectory(extractedRoot);
        WritePackageResources(extractedRoot, includeConflict: false);

        ModuleLocalizationService.Install(
            extractedRoot,
            solution.Root,
            "AuditMod",
            solution.Frontend);

        string englishResources = File.ReadAllText(solution.GetBackendResource("en-US"));
        Assert.Contains("name=\"Audit_RecordNotFound\"", englishResources);
        Assert.Contains("name=\"Audit_Added\"", englishResources);
        Assert.Contains("name=\"System_NoPermission\"", englishResources);
        Assert.Contains("name=\"Audit_Conflict\"", englishResources);
        Assert.Contains("value>Existing value</value>", englishResources);
        Assert.Contains("value>Added value</value>", englishResources);

        using JsonDocument englishFrontend = JsonDocument.Parse(
            File.ReadAllText(solution.GetFrontendResource("en-US")));
        Assert.Equal("Record missing", englishFrontend.RootElement
            .GetProperty("audit")
            .GetProperty("recordNotFound")
            .GetString());
        Assert.Equal("Added frontend text", englishFrontend.RootElement
            .GetProperty("audit")
            .GetProperty("added")
            .GetString());
        Assert.Equal("Existing host text", englishFrontend.RootElement
            .GetProperty("system")
            .GetProperty("title")
            .GetString());
    }

    [Fact]
    public void Install_ShouldRejectConflictsWithoutOverwritingExistingFiles()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        string extractedRoot = Path.Combine(solution.Root, "extracted");
        Directory.CreateDirectory(extractedRoot);
        WritePackageResources(extractedRoot, includeConflict: true);
        string originalBackend = File.ReadAllText(solution.GetBackendResource("en-US"));
        string originalFrontend = File.ReadAllText(solution.GetFrontendResource("en-US"));

        Assert.Throws<InvalidDataException>(() => ModuleLocalizationService.Install(
            extractedRoot,
            solution.Root,
            "AuditMod",
            solution.Frontend));

        Assert.Equal(originalBackend, File.ReadAllText(solution.GetBackendResource("en-US")));
        Assert.Equal(originalFrontend, File.ReadAllText(solution.GetFrontendResource("en-US")));
    }

    [Fact]
    public void Install_ShouldRejectDuplicateBackendResourceKeys()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        string extractedRoot = Path.Combine(solution.Root, "extracted");
        string backend = Path.Combine(extractedRoot, "Localization", "Backend");
        Directory.CreateDirectory(backend);
        File.WriteAllText(
            Path.Combine(backend, "Localizer.en-US.resx"),
            ResourceFile(
                ("Audit_Duplicate", "First value"),
                ("Audit_Duplicate", "Second value")));
        string originalBackend = File.ReadAllText(solution.GetBackendResource("en-US"));

        Assert.Throws<InvalidDataException>(() => ModuleLocalizationService.Install(
            extractedRoot,
            solution.Root,
            "AuditMod",
            solution.Frontend));

        Assert.Equal(originalBackend, File.ReadAllText(solution.GetBackendResource("en-US")));
    }

    [Fact]
    public void Install_ShouldBeIdempotentAndKeepExistingConflictValue()
    {
        using TemporarySolution solution = TemporarySolution.Create();
        string extractedRoot = Path.Combine(solution.Root, "extracted");
        Directory.CreateDirectory(extractedRoot);
        WritePackageResources(extractedRoot, includeConflict: false);

        ModuleLocalizationService.Install(extractedRoot, solution.Root, "AuditMod", solution.Frontend);
        string firstBackend = File.ReadAllText(solution.GetBackendResource("en-US"));
        string firstFrontend = File.ReadAllText(solution.GetFrontendResource("en-US"));

        ModuleLocalizationService.Install(extractedRoot, solution.Root, "AuditMod", solution.Frontend);

        Assert.Equal(firstBackend, File.ReadAllText(solution.GetBackendResource("en-US")));
        Assert.Equal(firstFrontend, File.ReadAllText(solution.GetFrontendResource("en-US")));
        Assert.Contains("value>Existing value</value>", firstBackend);
    }

    private static void WritePackageResources(string extractedRoot, bool includeConflict)
    {
        string backend = Path.Combine(extractedRoot, "Localization", "Backend");
        string frontend = Path.Combine(extractedRoot, "Localization", "Frontend");
        Directory.CreateDirectory(backend);
        Directory.CreateDirectory(frontend);

        File.WriteAllText(
            Path.Combine(backend, "Localizer.en-US.resx"),
            ResourceFile(
                ("Audit_RecordNotFound", "Record missing"),
                ("Audit_Added", "Added value"),
                ("Audit_Conflict", includeConflict ? "New conflict" : "Existing value")));
        File.WriteAllText(
            Path.Combine(backend, "Localizer.zh-CN.resx"),
            ResourceFile(
                ("Audit_RecordNotFound", "记录不存在"),
                ("Audit_Added", "新增值"),
                ("Audit_Conflict", includeConflict ? "新的冲突" : "已有值")));
        File.WriteAllText(
            Path.Combine(frontend, "en-US.json"),
            includeConflict
                ? "{\"audit\":{\"recordNotFound\":\"New conflict\"}}\n"
                : "{\"audit\":{\"recordNotFound\":\"Record missing\",\"added\":\"Added frontend text\"}}\n");
        File.WriteAllText(
            Path.Combine(frontend, "zh-CN.json"),
            includeConflict
                ? "{\"audit\":{\"recordNotFound\":\"新的冲突\"}}\n"
                : "{\"audit\":{\"recordNotFound\":\"记录不存在\",\"added\":\"新增前端文本\"}}\n");
    }

    private static string ResourceFile(params (string Name, string Value)[] resources)
    {
        var root = new XElement("root", resources.Select(resource =>
            new XElement(
                "data",
                new XAttribute("name", resource.Name),
                new XElement("value", resource.Value))));
        return new XDocument(root).ToString();
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        ZipArchiveEntry entry = archive.GetEntry(name) ?? throw new InvalidOperationException(name);
        using StreamReader reader = new(entry.Open());
        return reader.ReadToEnd();
    }

    private sealed class TemporarySolution : IDisposable
    {
        private TemporarySolution(string root, string frontend)
        {
            Root = root;
            Frontend = frontend;
        }

        public string Root
        {
            get;
        }

        public string Frontend
        {
            get;
        }

        public static TemporarySolution Create()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string share = Path.Combine(root, "src", "Definition", "Share");
            string frontend = Path.Combine(root, "web");
            Directory.CreateDirectory(share);
            Directory.CreateDirectory(Path.Combine(frontend, "src", "assets", "i18n"));
            File.WriteAllText(Path.Combine(share, "Localizer.en-US.resx"), ResourceFile(
                ("System_NoPermission", "No permission"),
                ("Audit_RecordNotFound", "Record missing"),
                ("Audit_Conflict", "Existing value")));
            File.WriteAllText(Path.Combine(share, "Localizer.zh-CN.resx"), ResourceFile(
                ("System_NoPermission", "没有权限"),
                ("Audit_RecordNotFound", "记录不存在"),
                ("Audit_Conflict", "已有值")));
            File.WriteAllText(Path.Combine(frontend, "src", "assets", "i18n", "en-US.json"),
                "{\"system\":{\"title\":\"Existing host text\"},\"audit\":{\"recordNotFound\":\"Record missing\"}}\n");
            File.WriteAllText(Path.Combine(frontend, "src", "assets", "i18n", "zh-CN.json"),
                "{\"system\":{\"title\":\"宿主文案\"},\"audit\":{\"recordNotFound\":\"记录不存在\"}}\n");
            return new TemporarySolution(root, frontend);
        }

        public string GetBackendResource(string culture)
        {
            return Path.Combine(Root, "src", "Definition", "Share", $"Localizer.{culture}.resx");
        }

        public string GetFrontendResource(string culture)
        {
            return Path.Combine(Frontend, "src", "assets", "i18n", $"{culture}.json");
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
