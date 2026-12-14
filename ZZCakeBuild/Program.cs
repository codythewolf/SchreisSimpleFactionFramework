using Cake.Common;
using Cake.Common.IO;
using Cake.Common.Tools.DotNet;
using Cake.Common.Tools.DotNet.Clean;
using Cake.Common.Tools.DotNet.MSBuild;
using Cake.Common.Tools.DotNet.Publish;
using Cake.Core;
using Cake.Frosting;
using Cake.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Vintagestory.API.Common;

namespace CakeBuild
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            return new CakeHost()
                .UseContext<BuildContext>()
                .Run(args);
        }
    }

    public class BuildContext : FrostingContext
    {
        public const string ProjectName = "SchreisSimpleFactionFramework";
        public string BuildConfiguration { get; }
        public string Version { get; }
        public string Name { get; }
        public bool SkipJsonValidation { get; }

        public BuildContext(ICakeContext context)
            : base(context)
        {
            BuildConfiguration = context.Argument("configuration", "Release");
            SkipJsonValidation = context.Argument("skipJsonValidation", false);
            var modInfo = context.DeserializeJsonFromFile<ModInfo>($"../{ProjectName}/modinfo.json");
            Version = modInfo.Version;
            Name = modInfo.ModID;
        }
    }

    [TaskName("ValidateJson")]
    public sealed class ValidateJsonTask : FrostingTask<BuildContext>
    {
        public override void Run(BuildContext context)
        {
            if (context.SkipJsonValidation)
            {
                return;
            }
            var jsonFiles = context.GetFiles($"../{BuildContext.ProjectName}/assets/**/*.json")
                .Concat(context.GetFiles($"../{BuildContext.ProjectName}/Configuration/Defaults/*.json"))
                .Concat(context.GetFiles($"../{BuildContext.ProjectName}/modinfo.json"));
            foreach (var file in jsonFiles)
            {
                try
                {
                    var json = File.ReadAllText(file.FullPath);
                    JToken.Parse(json);
                }
                catch (JsonException ex)
                {
                    throw new Exception($"Validation failed for JSON file: {file.FullPath}{Environment.NewLine}{ex.Message}", ex);
                }
            }
        }
    }

    [TaskName("Build")]
    [IsDependentOn(typeof(ValidateJsonTask))]
    public sealed class BuildTask : FrostingTask<BuildContext>
    {
        public override void Run(BuildContext context)
        {
            context.DotNetClean($"../{BuildContext.ProjectName}/{BuildContext.ProjectName}.csproj",
                new DotNetCleanSettings
                {
                    Configuration = context.BuildConfiguration,
                    MSBuildSettings = new DotNetMSBuildSettings().WithProperty("EnableDeveloperDiagnostics", "false")
                });


            context.DotNetPublish($"../{BuildContext.ProjectName}/{BuildContext.ProjectName}.csproj",
                new DotNetPublishSettings
                {
                    Configuration = context.BuildConfiguration,
                    MSBuildSettings = new DotNetMSBuildSettings().WithProperty("EnableDeveloperDiagnostics", "false")
                });
        }
    }

    [TaskName("Package")]
    [IsDependentOn(typeof(BuildTask))]
    public sealed class PackageTask : FrostingTask<BuildContext>
    {
        public override void Run(BuildContext context)
        {
            string releases = Path.GetFullPath("../Releases");
            string packageName = $"{context.Name}_{context.Version}.zip";
            if (Path.GetFileName(packageName) != packageName || packageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException("Mod ID and version must produce a valid package filename.");

            Directory.CreateDirectory(releases);
            var staging = Directory.CreateTempSubdirectory("ssff-package-");
            string pendingArchive = Path.Combine(releases, $".ssff-{Guid.NewGuid():N}.zip");
            try
            {
                string source = $"../{BuildContext.ProjectName}";
                string published = $"{source}/bin/{context.BuildConfiguration}/Mods/mod/publish";
                using (var assembly = new PEReader(File.OpenRead(Path.Combine(published, BuildContext.ProjectName + ".dll"))))
                {
                    var metadata = assembly.GetMetadataReader();
                    if (metadata.MethodDefinitions.Any(handle => metadata.StringComparer.Equals(
                            metadata.GetMethodDefinition(handle).Name, "RegisterFactionDiagnostics")))
                        throw new InvalidOperationException("The public package cannot contain developer diagnostics.");
                }
                // Portable PDBs can contain embedded source, including development-only code.
                var releaseFiles = context.GetFiles($"{published}/*")
                    .Where(file => !string.Equals(Path.GetExtension(file.FullPath), ".pdb", StringComparison.OrdinalIgnoreCase));
                context.CopyFiles(releaseFiles, staging.FullName);
                if (context.DirectoryExists($"{source}/assets"))
                    context.CopyDirectory($"{source}/assets", Path.Combine(staging.FullName, "assets"));
                context.CopyFile($"{source}/modinfo.json", Path.Combine(staging.FullName, "modinfo.json"));
                context.CopyFile("../LICENSE", Path.Combine(staging.FullName, "LICENSE"));
                if (context.FileExists($"{source}/modicon.png"))
                    context.CopyFile($"{source}/modicon.png", Path.Combine(staging.FullName, "modicon.png"));

                // Cake expands the staging path as a glob. A literal temp path with
                // special characters can silently produce an empty ZIP.
                System.IO.Compression.ZipFile.CreateFromDirectory(staging.FullName, pendingArchive);
                using (var archive = System.IO.Compression.ZipFile.OpenRead(pendingArchive))
                {
                    foreach (string required in new[] { BuildContext.ProjectName + ".dll", "modinfo.json", "LICENSE" })
                        if (archive.GetEntry(required) is not { Length: > 0 })
                            throw new InvalidDataException($"Package is missing {required}.");
                    if (!archive.Entries.Any(e => e.FullName.StartsWith("assets/", StringComparison.Ordinal) && e.Length > 0))
                        throw new InvalidDataException("Package has no game assets.");
                }
                File.Move(pendingArchive, Path.Combine(releases, packageName), overwrite: true);
            }
            finally
            {
                File.Delete(pendingArchive);
                staging.Delete(recursive: true);
            }
        }
    }

    [TaskName("Default")]
    [IsDependentOn(typeof(PackageTask))]
    public class DefaultTask : FrostingTask
    {
    }
}