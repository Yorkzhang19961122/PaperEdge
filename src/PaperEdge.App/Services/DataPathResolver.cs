using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PaperEdge.App.Services;

public sealed record DataPathResolution(string DataDirectory, string? FallbackNote);

public static class DataPathResolver
{
    /// <summary>
    /// Resolves a writable data directory.
    /// 1. An explicit --data-dir argument or PAPEREDGE_DATA_DIR environment variable is used as-is
    ///    (and an unwritable explicit path is an error rather than silently redirected).
    ///    The historical EDGETODO_DATA_DIR name is still accepted as a fallback.
    /// 2. Otherwise the candidates are tried in order until one passes a create-directory + write probe:
    ///    portable.flag's data folder, %LocalAppData%\PaperEdge, a "data" folder next to the executable,
    ///    %AppData%\PaperEdge, and finally a folder under %TEMP%.
    /// If a candidate that already contains data.json is not writable, resolution stops with an error
    /// instead of silently switching to a new empty store.
    /// </summary>
    public static DataPathResolution Resolve(string[] args)
    {
        var fromArgs = GetDataDirArgument(args);
        if (!string.IsNullOrWhiteSpace(fromArgs)) return ResolveExplicit("启动参数 --data-dir", fromArgs);

        var fromEnv = Environment.GetEnvironmentVariable("PAPEREDGE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return ResolveExplicit("环境变量 PAPEREDGE_DATA_DIR", fromEnv);

        // Backward compatibility with the pre-rename environment variable.
        var legacyEnv = Environment.GetEnvironmentVariable("EDGETODO_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(legacyEnv)) return ResolveExplicit("环境变量 EDGETODO_DATA_DIR（旧名）", legacyEnv);

        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<(string Label, string Path)>();
        if (File.Exists(Path.Combine(baseDir, "portable.flag")))
        {
            candidates.Add(("portable.flag", Path.Combine(baseDir, "data")));
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(("LocalAppData", Path.Combine(localAppData, "PaperEdge")));
        }

        candidates.Add(("程序目录 data", Path.Combine(baseDir, "data")));

        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(roamingAppData))
        {
            candidates.Add(("AppData", Path.Combine(roamingAppData, "PaperEdge")));
        }
        candidates.Add(("临时目录", Path.Combine(Path.GetTempPath(), "PaperEdgeData")));

        var failures = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? preferredPath = null;
        string? preferredFailure = null;

        foreach (var candidate in candidates)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(candidate.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                failures.Add($"{candidate.Label}: {candidate.Path}（{ex.Message}）");
                continue;
            }

            if (!seen.Add(fullPath)) continue;
            preferredPath ??= fullPath;

            var hasExistingData = File.Exists(Path.Combine(fullPath, "data.json"));
            if (TryPrepare(fullPath, out var error))
            {
                var note = preferredFailure is null
                    ? null
                    : $"默认数据位置不可写（{preferredPath}：{preferredFailure}），数据已改存到：{fullPath}（来源：{candidate.Label}）";
                return new DataPathResolution(fullPath, note);
            }

            failures.Add($"{candidate.Label}: {fullPath}（{error}）");
            preferredFailure ??= error;

            if (hasExistingData)
            {
                throw new InvalidOperationException(
                    "已有数据目录无法写入，为避免丢失或分裂数据，程序不会改用其它目录：\n" + fullPath +
                    "\n\n请检查该目录的写入权限；或先备份并移走该目录后重新启动。\n\n" + string.Join("\n", failures));
            }
        }

        throw new InvalidOperationException(
            "找不到可写的数据目录。尝试过：\n" + string.Join("\n", failures) +
            "\n\n你可以把程序放到可写目录，或用 --data-dir <可写目录> 指定数据位置。");
    }

    private static DataPathResolution ResolveExplicit(string source, string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException($"{source} 指定的数据目录无效：{path}（{ex.Message}）");
        }

        if (!TryPrepare(fullPath, out var error))
        {
            throw new InvalidOperationException($"{source} 指定的数据目录不可写：\n{fullPath}\n{error}\n\n请换一个可写目录，或修正该目录的权限后重试。");
        }
        return new DataPathResolution(fullPath, null);
    }

    private static bool TryPrepare(string directory, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".paperedge-write-test-" + Guid.NewGuid().ToString("N"));
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0x20);
                stream.Flush(flushToDisk: true);
            }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException or System.Security.SecurityException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? GetDataDirArgument(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i]["--data-dir=".Length..];
            }
            if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
        }
        return null;
    }
}
