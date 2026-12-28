using System;
using System.IO;
using Microsoft.Win32;

namespace PaperEdge.App.Services;

public static class AutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PaperEdge";

    public static bool TrySet(bool enabled, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                error = "无法打开当前用户的启动项注册表位置。";
                return false;
            }

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    error = "无法定位当前程序文件，不能设置开机自启动。";
                    return false;
                }

                // Under `dotnet PaperEdge.dll` (if ever launched that way) use the apphost next to the dll when present.
                if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(AppContext.BaseDirectory, "PaperEdge.exe");
                    if (File.Exists(candidate)) exe = candidate;
                }

                key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            error = "写入开机启动项失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>When autostart is enabled, keep the registry entry pointing at the current executable.</summary>
    public static void EnsureCurrentExecutable()
    {
        TrySet(true, out _);
    }
}
