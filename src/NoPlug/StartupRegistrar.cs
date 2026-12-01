using System.IO;
using Microsoft.Win32;

namespace NoPlug;

/// <summary>开机自启：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run，不需要管理员权限。</summary>
public static class StartupRegistrar
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NoPlugGuard";

    public static string ExePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path)) return path;
            return Path.Combine(AppPaths.ExeDir, "NoPlug.exe");
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null) return false;

            if (enabled)
            {
                key.SetValue(ValueName, $"\"{ExePath}\" --background", RegistryValueKind.String);
                Log.Info("已写入开机自启：" + ExePath);
            }
            else
            {
                if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("已移除开机自启。");
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("设置开机自启失败：" + ex.Message);
            return false;
        }
    }
}
