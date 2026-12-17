using System.IO.Compression;
using System.Security.Cryptography;

namespace GitDiffTool;

internal static class WebAssets
{
    public static string EnsureExtracted(string appFolder)
    {
        using var resource = typeof(WebAssets).Assembly.GetManifestResourceStream("GitDiffTool.Assets.web.zip")
            ?? throw new InvalidOperationException("缺少内嵌网页资源");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        var dir = Path.Combine(appFolder, "web", hash);
        if (File.Exists(Path.Combine(dir, ".ok"))) return dir;
        Directory.CreateDirectory(dir);
        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            zip.ExtractToDirectory(dir, overwriteFiles: true);
        }
        File.WriteAllText(Path.Combine(dir, ".ok"), hash);
        return dir;
    }
}
