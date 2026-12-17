using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace GitDiffTool.Vsix;

internal static class WebAssets
{
    public static string EnsureExtracted(string appFolder)
    {
        using var resource = typeof(WebAssets).Assembly.GetManifestResourceStream("GitDiffTool.Vsix.Assets.web.zip")
            ?? throw new InvalidOperationException("缺少内嵌网页资源");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();
        string hash;
        using (var sha = SHA256.Create())
        {
            var h = sha.ComputeHash(bytes);
            hash = BitConverter.ToString(h, 0, 8).Replace("-", "");
        }
        var dir = Path.Combine(appFolder, "web", hash);
        if (File.Exists(Path.Combine(dir, ".ok"))) return dir;
        Directory.CreateDirectory(dir);
        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            zip.ExtractToDirectory(dir);
        }
        File.WriteAllText(Path.Combine(dir, ".ok"), hash);
        return dir;
    }
}
