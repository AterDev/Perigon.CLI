using CoreMod.Services;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Share;
using Share.Models;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace CoreMod.Tests.Services;

public class ModulePackageServiceTests
{
    [Theory]
    [InlineData(false, "Controllers")]
    [InlineData(true, "Endpoints")]
    public async Task PackageModuleAsync_ShouldCreatePackage_ForSimpleAttributes(bool isAot, string apiDirectory)
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;

            [DisplayName("Perigon::CMSMod")]
            [Description("包含内容管理相关功能")]
            public static class ModuleExtensions
            {
                public static IHostApplicationBuilder AddCMSMod(this IHostApplicationBuilder builder)
                {
                    return builder;
                }

                public static WebApplication UseCMSModServices(this WebApplication app)
                {
                    return app;
                }
            }
            """,
            isAot: isAot
        );

        Assert.Contains($"{apiDirectory}/CMSMod/Article.cs", result.EntryNames);
        Assert.NotNull(result.Metadata);
        Assert.Equal("CMSMod", result.Metadata!.ModuleName);
        Assert.Equal("Perigon", result.Metadata.Author);
        Assert.Equal("CMSMod", result.Metadata.DisplayName);
        Assert.Equal("包含内容管理相关功能", result.Metadata.Description);
        Assert.Equal(PackageMetadata.DefaultVersion, result.Metadata.Version);
        Assert.DoesNotContain("UseSelfServices", JsonSerializer.Serialize(result.Metadata));
        Assert.Null(result.Metadata.Frontend);
    }

    [Fact]
    public async Task PackageModuleAsync_ShouldIncludeDemandSkeleton()
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;
            [DisplayName("Perigon::CMSMod")]
            public static class ModuleExtensions { }
            """,
            isAot: true,
            demandContent: """
                using CMSMod.Demands;
                namespace ApiService.ModuleDemand.CMSMod;
                internal sealed class CMSDemand : ICMSDemand { }
                """
        );

        Assert.Contains("ModuleDemand/CMSMod/CMSDemand.cs", result.EntryNames);
    }

    [Theory]
    [InlineData("using SystemMod;")]
    [InlineData("using Users = global::SystemMod.Managers;")]
    [InlineData("class CMSDemand(global::SystemMod.Managers.SysUserManager users) { }")]
    public async Task PackageModuleAsync_ShouldRejectDemandWithCrossModuleReferences(string demandContent)
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;
            [DisplayName("Perigon::CMSMod")]
            public static class ModuleExtensions { }
            """,
            isAot: true,
            demandContent: demandContent,
            expectFailure: true
        );

        Assert.Null(result.Metadata);
    }

    [Fact]
    public async Task PackageModuleAsync_ShouldUseExplicitVersion()
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;

            [DisplayName("Perigon::CMSMod")]
            public static class ModuleExtensions
            {
                public static IHostApplicationBuilder AddCMSMod(this IHostApplicationBuilder builder)
                {
                    return builder;
                }
            }
            """,
            version: "1.1.0"
        );

        Assert.NotNull(result.Metadata);
        Assert.Equal("1.1.0", result.Metadata!.Version);
    }

    [Fact]
    public async Task PackageModuleAsync_ShouldCreatePackage_ForQualifiedAttributes()
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;

            [global::System.ComponentModel.DisplayNameAttribute("Perigon::CMSMod")]
            [global::System.ComponentModel.DescriptionAttribute("包含内容管理相关功能")]
            public static class ModuleExtensions
            {
                public static IHostApplicationBuilder AddCMSMod(this IHostApplicationBuilder builder)
                {
                    return builder;
                }

                public static WebApplication UseCMSModServices(this WebApplication app)
                {
                    return app;
                }
            }
            """
        );

        Assert.NotNull(result.Metadata);
        Assert.Equal("Perigon", result.Metadata!.Author);
        Assert.Equal("CMSMod", result.Metadata.DisplayName);
        Assert.Equal("包含内容管理相关功能", result.Metadata.Description);
    }

    [Fact]
    public async Task PackageModuleAsync_ShouldIncludeAngularFrontend_WhenFrontPathIsSpecified()
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;

            [DisplayName("Perigon::CMSMod")]
            public static class ModuleExtensions
            {
                public static IHostApplicationBuilder AddCMSMod(this IHostApplicationBuilder builder)
                {
                    return builder;
                }
            }
            """,
            frontendPackageJson: """{"dependencies":{"@angular/core":"20.0.0"}}"""
        );

        Assert.NotNull(result.Metadata);
        Assert.Equal("Angular", result.Metadata!.Frontend);
        Assert.Contains("Frontend/cms/cms.component.ts", result.EntryNames);
        Assert.Contains("Frontend/share/shared.component.ts", result.EntryNames);
    }

    [Theory]
    [InlineData("""{"dependencies":{"react":"19.0.0"}}""", "React")]
    [InlineData("""{"devDependencies":{"vue":"3.0.0"}}""", "Vue")]
    [InlineData("""{"dependencies":{"svelte":"5.0.0"}}""", "Else")]
    public async Task PackageModuleAsync_ShouldDetectFrontendType(string packageJson, string expectedFrontend)
    {
        var result = await RunPackageAsync(
            """
            namespace CMSMod;

            [DisplayName("Perigon::CMSMod")]
            public static class ModuleExtensions
            {
                public static IHostApplicationBuilder AddCMSMod(this IHostApplicationBuilder builder)
                {
                    return builder;
                }
            }
            """,
            frontendPackageJson: packageJson
        );

        Assert.Equal(expectedFrontend, result.Metadata!.Frontend);
    }

    [Fact]
    public async Task PackageAndExtract_ShouldInstallModuleLocalizationThroughServicePipeline()
    {
        using var source = LocalizationPackageFixture.CreateSource();
        using var target = LocalizationPackageFixture.CreateTarget();
        var packageService = new ModulePackageService(
            source.Context,
            CreateLocalizer(),
            NullLogger<ModulePackageService>.Instance
        );

        string? packagePath = await packageService.PackageModuleAsync(
            "CMSMod",
            "AdminService",
            source.FrontendModulePath
        );

        Assert.NotNull(packagePath);
        using (var archive = ZipFile.OpenRead(packagePath!))
        {
            Assert.Contains(
                "Localization/Backend/Localizer.en-US.resx",
                archive.Entries.Select(entry => entry.FullName)
            );
            Assert.Contains(
                "Localization/Backend/Localizer.zh-CN.resx",
                archive.Entries.Select(entry => entry.FullName)
            );
            Assert.Contains(
                "Localization/Frontend/en-US.json",
                archive.Entries.Select(entry => entry.FullName)
            );
            Assert.DoesNotContain(
                "System_SourceOnly",
                ReadArchiveEntry(archive, "Localization/Backend/Localizer.en-US.resx")
            );
            using JsonDocument frontend = JsonDocument.Parse(
                ReadArchiveEntry(archive, "Localization/Frontend/en-US.json")
            );
            Assert.True(frontend.RootElement.TryGetProperty("cms", out _));
            Assert.False(frontend.RootElement.TryGetProperty("system", out _));
        }

        PackageMetadata? metadata = await ExtractPackageAsync(
            target.Context,
            packagePath!,
            target.FrontendRoot
        );

        Assert.NotNull(metadata);
        Assert.Equal("CMS_ArticleTitle", ReadResourceValue(target.GetBackendResource("en-US"), "CMS_ArticleTitle").Name);
        Assert.Equal("CMS article", ReadResourceValue(target.GetBackendResource("en-US"), "CMS_ArticleTitle").Value);
        Assert.Equal("系统宿主文案", ReadResourceValue(target.GetBackendResource("zh-CN"), "System_HostTitle").Value);
        Assert.Equal(
            "existing system module",
            await File.ReadAllTextAsync(target.SystemModuleFile, TestContext.Current.CancellationToken)
        );
        Assert.True(File.Exists(Path.Combine(
            target.Context.ServicesPath!,
            "AdminService",
            ConstVal.ControllersDir,
            "CMSMod",
            "Article.cs"
        )));

        using JsonDocument installedFrontend = JsonDocument.Parse(
            await File.ReadAllTextAsync(target.GetFrontendResource("en-US"), TestContext.Current.CancellationToken)
        );
        Assert.Equal(
            "CMS article",
            installedFrontend.RootElement.GetProperty("cms").GetProperty("articleTitle").GetString()
        );
        Assert.Equal(
            "existing system module",
            installedFrontend.RootElement.GetProperty("system").GetProperty("title").GetString()
        );
    }

    [Fact]
    public async Task PackageModuleAsync_ShouldKeepExistingZipWhenLocalizationPackagingFails()
    {
        using var source = LocalizationPackageFixture.CreateSource();
        var packageService = new ModulePackageService(
            source.Context,
            CreateLocalizer(),
            NullLogger<ModulePackageService>.Instance
        );

        string? packagePath = await packageService.PackageModuleAsync(
            "CMSMod",
            "AdminService",
            source.FrontendModulePath
        );
        Assert.NotNull(packagePath);
        byte[] originalPackage = await File.ReadAllBytesAsync(
            packagePath!,
            TestContext.Current.CancellationToken
        );

        File.WriteAllText(
            source.GetBackendResource("en-US"),
            ResourceFile(
                ("CMS_ArticleTitle", "first value"),
                ("CMS_ArticleTitle", "duplicate value"))
        );

        string? failedPackagePath = await packageService.PackageModuleAsync(
            "CMSMod",
            "AdminService",
            source.FrontendModulePath
        );

        Assert.Null(failedPackagePath);
        Assert.Equal(
            originalPackage,
            await File.ReadAllBytesAsync(packagePath!, TestContext.Current.CancellationToken)
        );
    }

    [Theory]
    [InlineData(false, "Controllers")]
    [InlineData(true, "Endpoints")]
    public async Task ExtractPackageAsync_ShouldRestoreApiAndFrontend(bool isAot, string apiDirectory)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var modulesPath = Path.Combine(root, PathConst.ModulesPath);
        var entityPath = Path.Combine(root, PathConst.EntityPath);
        var servicesPath = Path.Combine(root, PathConst.ServicesPath);
        var frontendProjectPath = Path.Combine(root, "frontend");
        var frontendModulesPath = Path.Combine(frontendProjectPath, PathConst.FrontendModulesPath);
        var frontendPath = Path.Combine(frontendModulesPath, "cms");
        var sharePath = Path.Combine(frontendModulesPath, "share");
        var packagePath = Path.Combine(root, "CMSMod.zip");

        try
        {
            Directory.CreateDirectory(Path.Combine(servicesPath, "AdminService"));
            var demandTargetPath = Path.Combine(
                servicesPath,
                "AdminService",
                ConstVal.ModuleDemandDir,
                "CMSMod"
            );
            Directory.CreateDirectory(demandTargetPath);
            await File.WriteAllTextAsync(
                Path.Combine(demandTargetPath, "CMSDemand.cs"),
                "custom implementation",
                TestContext.Current.CancellationToken
            );
            Directory.CreateDirectory(sharePath);
            await File.WriteAllTextAsync(
                Path.Combine(sharePath, "shared.component.ts"),
                "existing",
                TestContext.Current.CancellationToken
            );

            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                await WriteArchiveEntryAsync(
                    archive,
                    "metadata.json",
                    JsonSerializer.Serialize(new PackageMetadata { ModuleName = "CMSMod", Frontend = "Angular" })
                );
                await WriteArchiveEntryAsync(archive, $"{apiDirectory}/CMSMod/Article.cs", "api");
                await WriteArchiveEntryAsync(
                    archive,
                    $"{ConstVal.ModuleDemandDir}/CMSMod/CMSDemand.cs",
                    "package scaffold"
                );
                await WriteArchiveEntryAsync(
                    archive,
                    $"{ConstVal.ModuleDemandDir}/CMSMod/NotificationDemand.cs",
                    "new scaffold"
                );
                await WriteArchiveEntryAsync(archive, "Frontend/cms/cms.component.ts", "module");
                await WriteArchiveEntryAsync(archive, "Frontend/share/shared.component.ts", "package");
                await WriteArchiveEntryAsync(archive, "Frontend/share/new.component.ts", "new");
            }

            var context = new SolutionContext()
            {
                SolutionPath = root,
                ModulesPath = modulesPath,
                EntityPath = entityPath,
                ServicesPath = servicesPath
            };
            var service = new ModuleInstallService(
                context,
                CreateLocalizer(),
                NullLogger<ModuleInstallService>.Instance,
                null!,
                null!
            );
            var extractMethod = typeof(ModuleInstallService).GetMethod(
                "ExtractPackageAsync",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            Assert.NotNull(extractMethod);

            var task = (Task<PackageMetadata?>)extractMethod!.Invoke(
                service,
                [packagePath, "AdminService", "frontend", isAot]
            )!;
            var metadata = await task;

            Assert.NotNull(metadata);
            Assert.True(File.Exists(Path.Combine(servicesPath, "AdminService", apiDirectory, "CMSMod", "Article.cs")));
            Assert.Equal(
                "custom implementation",
                await File.ReadAllTextAsync(
                    Path.Combine(demandTargetPath, "CMSDemand.cs"),
                    TestContext.Current.CancellationToken
                )
            );
            Assert.Equal(
                "new scaffold",
                await File.ReadAllTextAsync(
                    Path.Combine(demandTargetPath, "NotificationDemand.cs"),
                    TestContext.Current.CancellationToken
                )
            );
            Assert.Equal("module", await File.ReadAllTextAsync(
                Path.Combine(frontendPath, "cms.component.ts"),
                TestContext.Current.CancellationToken
            ));
            Assert.Equal("existing", await File.ReadAllTextAsync(
                Path.Combine(sharePath, "shared.component.ts"),
                TestContext.Current.CancellationToken
            ));
            Assert.Equal("new", await File.ReadAllTextAsync(
                Path.Combine(sharePath, "new.component.ts"),
                TestContext.Current.CancellationToken
            ));
            Assert.False(Directory.Exists(Path.Combine(frontendProjectPath, "cms")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task ExtractPackageAsync_ShouldRejectFrontendProjectWithoutAppModulesDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var modulesPath = Path.Combine(root, PathConst.ModulesPath);
        var entityPath = Path.Combine(root, PathConst.EntityPath);
        var servicesPath = Path.Combine(root, PathConst.ServicesPath);
        var frontendProjectPath = Path.Combine(root, "frontend");
        var packagePath = Path.Combine(root, "CMSMod.zip");

        try
        {
            Directory.CreateDirectory(Path.Combine(servicesPath, "AdminService"));
            Directory.CreateDirectory(frontendProjectPath);

            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create))
            {
                await WriteArchiveEntryAsync(
                    archive,
                    "metadata.json",
                    JsonSerializer.Serialize(new PackageMetadata { ModuleName = "CMSMod", Frontend = "Angular" })
                );
                await WriteArchiveEntryAsync(archive, "Frontend/cms/cms.component.ts", "module");
            }

            var context = new SolutionContext()
            {
                SolutionPath = root,
                ModulesPath = modulesPath,
                EntityPath = entityPath,
                ServicesPath = servicesPath
            };
            var service = new ModuleInstallService(
                context,
                CreateLocalizer(),
                NullLogger<ModuleInstallService>.Instance,
                null!,
                null!
            );
            var extractMethod = typeof(ModuleInstallService).GetMethod(
                "ExtractPackageAsync",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            Assert.NotNull(extractMethod);

            var task = (Task<PackageMetadata?>)extractMethod!.Invoke(
                service,
                [packagePath, "AdminService", "frontend", false]
            )!;
            var metadata = await task;

            Assert.Null(metadata);
            Assert.False(Directory.Exists(Path.Combine(frontendProjectPath, "cms")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static async Task<PackageResult> RunPackageAsync(
        string moduleExtensionsContent,
        string? frontendPackageJson = null,
        string? version = null,
        bool isAot = false,
        string? demandContent = null,
        bool expectFailure = false
    )
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var modulesPath = Path.Combine(root, PathConst.ModulesPath);
        var entityPath = Path.Combine(root, PathConst.EntityPath);
        var servicesPath = Path.Combine(root, PathConst.ServicesPath);

        Directory.CreateDirectory(Path.Combine(modulesPath, "CMSMod"));
        Directory.CreateDirectory(Path.Combine(entityPath, "CMSMod"));
        Directory.CreateDirectory(Path.Combine(servicesPath, "AdminService"));

        if (demandContent is not null)
        {
            var demandPath = Path.Combine(servicesPath, "AdminService", ConstVal.ModuleDemandDir, "CMSMod");
            Directory.CreateDirectory(demandPath);
            await File.WriteAllTextAsync(
                Path.Combine(demandPath, "CMSDemand.cs"),
                demandContent,
                TestContext.Current.CancellationToken
            );
        }

        await File.WriteAllTextAsync(
            Path.Combine(modulesPath, "CMSMod", ConstVal.ModuleExtensionFile),
            moduleExtensionsContent,
            TestContext.Current.CancellationToken
        );

        if (isAot)
        {
            var configPath = Path.Combine(root, ".config");
            Directory.CreateDirectory(configPath);
            await File.WriteAllTextAsync(Path.Combine(configPath, "perigon.config.toml"), "isAOT = true", TestContext.Current.CancellationToken);
        }

        foreach (var apiDirectory in new[] { "Controllers", "Endpoints" })
        {
            var apiPath = Path.Combine(servicesPath, "AdminService", apiDirectory, "CMSMod");
            Directory.CreateDirectory(apiPath);
            await File.WriteAllTextAsync(Path.Combine(apiPath, "Article.cs"), "public class Article { }", TestContext.Current.CancellationToken);
        }

        string? frontendPath = null;
        if (frontendPackageJson != null)
        {
            frontendPath = Path.Combine(root, "frontend", "features", "cms");
            Directory.CreateDirectory(frontendPath);
            await File.WriteAllTextAsync(
                Path.Combine(frontendPath, "cms.component.ts"),
                "export class CmsComponent {}",
                TestContext.Current.CancellationToken
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, "frontend", ConstVal.NodeProjectFile),
                frontendPackageJson,
                TestContext.Current.CancellationToken
            );
            var frontendSharePath = Path.Combine(root, "frontend", "features", "share");
            Directory.CreateDirectory(frontendSharePath);
            await File.WriteAllTextAsync(
                Path.Combine(frontendSharePath, "shared.component.ts"),
                "export class SharedComponent {}",
                TestContext.Current.CancellationToken
            );
        }

        await File.WriteAllTextAsync(
            Path.Combine(entityPath, "CMSMod", "ContentEntity.cs"),
            "public class ContentEntity { }",
            TestContext.Current.CancellationToken
        );

        var solutionContext = new SolutionContext()
        {
            SolutionPath = root,
            ModulesPath = modulesPath,
            EntityPath = entityPath,
            ServicesPath = servicesPath
        };

        var service = new ModulePackageService(
            solutionContext,
            CreateLocalizer(),
            NullLogger<ModulePackageService>.Instance
        );

        try
        {
            var packagePath = await service.PackageModuleAsync(
                "CMSMod",
                "AdminService",
                frontendPath,
                version
            );
            if (expectFailure)
            {
                Assert.Null(packagePath);
                return new PackageResult(null, []);
            }

            Assert.NotNull(packagePath);
            Assert.True(File.Exists(packagePath));

            using var archive = ZipFile.OpenRead(packagePath!);
            var metadataEntry = archive.GetEntry("metadata.json");
            Assert.NotNull(metadataEntry);

            using var reader = new StreamReader(metadataEntry!.Open());
            var metadataJson = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            var metadata = JsonSerializer.Deserialize<PackageMetadata>(
                metadataJson,
                ConstVal.DefaultJsonSerializerOptions
            );
            var entryNames = archive.Entries.Select(entry => entry.FullName).ToList();
            return new PackageResult(metadata, entryNames);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static Localizer CreateLocalizer()
    {
        var localizerMock = new Mock<IStringLocalizer<Localizer>>();
        localizerMock
            .Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()])
            .Returns((string name, object[] arguments) => new LocalizedString(name, string.Format(name, arguments)));
        localizerMock
            .Setup(x => x[It.IsAny<string>()])
            .Returns((string name) => new LocalizedString(name, name));
        return new Localizer(localizerMock.Object);
    }

    private static async Task<PackageMetadata?> ExtractPackageAsync(
        SolutionContext context,
        string packagePath,
        string frontendPath
    )
    {
        var service = new ModuleInstallService(
            context,
            CreateLocalizer(),
            NullLogger<ModuleInstallService>.Instance,
            null!,
            null!
        );
        var extractMethod = typeof(ModuleInstallService).GetMethod(
            "ExtractPackageAsync",
            BindingFlags.Instance | BindingFlags.NonPublic
        );
        Assert.NotNull(extractMethod);

        var task = (Task<PackageMetadata?>)extractMethod!.Invoke(
            service,
            [packagePath, "AdminService", frontendPath, false]
        )!;
        return await task;
    }

    private static string ReadArchiveEntry(ZipArchive archive, string entryName)
    {
        ZipArchiveEntry entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException(entryName);
        using StreamReader reader = new(entry.Open());
        return reader.ReadToEnd();
    }

    private static (string Name, string Value) ReadResourceValue(string path, string name)
    {
        XDocument document = XDocument.Load(path);
        XElement data = document.Root!
            .Elements("data")
            .Single(element => string.Equals(
                (string?)element.Attribute("name"),
                name,
                StringComparison.Ordinal
            ));
        return (name, data.Element("value")!.Value);
    }

    private static string ResourceFile(params (string Name, string Value)[] resources)
    {
        var root = new XElement(
            "root",
            resources.Select(resource => new XElement(
                "data",
                new XAttribute("name", resource.Name),
                new XElement("value", resource.Value)
            ))
        );
        return new XDocument(root).ToString();
    }

    private static async Task WriteArchiveEntryAsync(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        await using var stream = entry.Open();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content.AsMemory(), TestContext.Current.CancellationToken);
    }

    private sealed record PackageResult(PackageMetadata? Metadata, List<string> EntryNames);

    private sealed class LocalizationPackageFixture : IDisposable
    {
        private LocalizationPackageFixture(bool source)
        {
            Root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            FrontendRoot = Path.Combine(Root, "frontend");
            FrontendModulePath = Path.Combine(FrontendRoot, "features", "cms");
            Context = new SolutionContext
            {
                SolutionPath = Root,
                SharePath = Path.Combine(Root, PathConst.SharePath),
                EntityPath = Path.Combine(Root, PathConst.EntityPath),
                ModulesPath = Path.Combine(Root, PathConst.ModulesPath),
                ServicesPath = Path.Combine(Root, PathConst.ServicesPath)
            };

            if (source)
            {
                CreateSourceFiles();
            }
            else
            {
                CreateTargetFiles();
            }
        }

        public string Root
        {
            get;
        }

        public string FrontendRoot
        {
            get;
        }

        public string FrontendModulePath
        {
            get;
        }

        public SolutionContext Context
        {
            get;
        }

        public string SystemModuleFile => Path.Combine(
            FrontendRoot,
            PathConst.FrontendModulesPath,
            "system",
            "system.component.ts"
        );

        public static LocalizationPackageFixture CreateSource()
        {
            return new LocalizationPackageFixture(source: true);
        }

        public static LocalizationPackageFixture CreateTarget()
        {
            return new LocalizationPackageFixture(source: false);
        }

        public string GetBackendResource(string culture)
        {
            return Path.Combine(
                Context.SharePath!,
                $"Localizer.{culture}.resx"
            );
        }

        public string GetFrontendResource(string culture)
        {
            return Path.Combine(
                FrontendRoot,
                "src",
                "assets",
                "i18n",
                $"{culture}.json"
            );
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }

        private void CreateSourceFiles()
        {
            Directory.CreateDirectory(Path.Combine(Context.ModulesPath!, "CMSMod"));
            Directory.CreateDirectory(Path.Combine(Context.EntityPath!, "CMSMod"));
            Directory.CreateDirectory(Path.Combine(Context.ServicesPath!, "AdminService", ConstVal.ControllersDir, "CMSMod"));
            Directory.CreateDirectory(FrontendModulePath);
            Directory.CreateDirectory(Path.Combine(FrontendRoot, "features", "share"));
            Directory.CreateDirectory(Path.Combine(FrontendRoot, "src", "assets", "i18n"));
            Directory.CreateDirectory(Context.SharePath!);

            File.WriteAllText(
                Path.Combine(Context.ModulesPath!, "CMSMod", ConstVal.ModuleExtensionFile),
                "namespace CMSMod; [DisplayName(\"Perigon::CMSMod\")] public static class ModuleExtensions { }"
            );
            File.WriteAllText(
                Path.Combine(Context.EntityPath!, "CMSMod", "ContentEntity.cs"),
                "public class ContentEntity { }"
            );
            File.WriteAllText(
                Path.Combine(Context.ServicesPath!, "AdminService", ConstVal.ControllersDir, "CMSMod", "Article.cs"),
                "public class Article { }"
            );
            File.WriteAllText(
                Path.Combine(FrontendModulePath, "cms.component.ts"),
                "export class CmsComponent {}"
            );
            File.WriteAllText(
                Path.Combine(FrontendRoot, ConstVal.NodeProjectFile),
                "{\"dependencies\":{\"@angular/core\":\"20.0.0\"}}"
            );
            File.WriteAllText(
                GetBackendResource("en-US"),
                ResourceFile(
                    ("CMS_ArticleTitle", "CMS article"),
                    ("System_SourceOnly", "source system text"))
            );
            File.WriteAllText(
                GetBackendResource("zh-CN"),
                ResourceFile(
                    ("CMS_ArticleTitle", "内容标题"),
                    ("System_SourceOnly", "源系统文案"))
            );
            File.WriteAllText(
                GetFrontendResource("en-US"),
                "{\"cms\":{\"articleTitle\":\"CMS article\"},\"system\":{\"sourceOnly\":\"source system text\"}}"
            );
            File.WriteAllText(
                GetFrontendResource("zh-CN"),
                "{\"cms\":{\"articleTitle\":\"内容标题\"},\"system\":{\"sourceOnly\":\"源系统文案\"}}"
            );
        }

        private void CreateTargetFiles()
        {
            Directory.CreateDirectory(Path.Combine(Context.ServicesPath!, "AdminService"));
            Directory.CreateDirectory(Path.Combine(Context.EntityPath!, "CMSMod"));
            Directory.CreateDirectory(Path.Combine(Context.ModulesPath!, "CMSMod"));
            Directory.CreateDirectory(Path.Combine(FrontendRoot, PathConst.FrontendModulesPath, "system"));
            Directory.CreateDirectory(Path.Combine(FrontendRoot, "src", "assets", "i18n"));
            Directory.CreateDirectory(Context.SharePath!);
            File.WriteAllText(SystemModuleFile, "existing system module");
            File.WriteAllText(
                Path.Combine(FrontendRoot, ConstVal.NodeProjectFile),
                "{\"dependencies\":{\"@angular/core\":\"20.0.0\"}}"
            );
            File.WriteAllText(
                GetBackendResource("en-US"),
                ResourceFile(("System_HostTitle", "Host system text"))
            );
            File.WriteAllText(
                GetBackendResource("zh-CN"),
                ResourceFile(("System_HostTitle", "系统宿主文案"))
            );
            File.WriteAllText(
                GetFrontendResource("en-US"),
                "{\"system\":{\"title\":\"existing system module\"}}"
            );
            File.WriteAllText(
                GetFrontendResource("zh-CN"),
                "{\"system\":{\"title\":\"已有系统模块\"}}"
            );
        }
    }
}
