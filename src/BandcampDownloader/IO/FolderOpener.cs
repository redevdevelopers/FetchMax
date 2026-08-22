using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BandcampDownloader.IO;

internal static class FolderOpener
{
    private const int SW_RESTORE = 9;

    /// <summary>
    /// Opens the specified folder in Windows Explorer. If an Explorer window already displays
    /// that folder, the existing window is brought to the front instead of opening a duplicate.
    /// </summary>
    public static void OpenOrFocus(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        if (!TryFocusExistingWindow(folderPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true });
        }
    }

    private static bool TryFocusExistingWindow(string folderPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null)
            {
                return false;
            }

            var targetUrl = ToFileUrl(folderPath);

            dynamic shell = Activator.CreateInstance(shellType);
            dynamic windows = shell.Windows();
            var count = (int)windows.Count;

            for (var i = 0; i < count; i++)
            {
                try
                {
                    dynamic window = windows.Item(i);
                    var locationUrl = ToFileUrl((string)window.LocationURL);

                    if (string.Equals(targetUrl, locationUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        var hwnd = new IntPtr((int)window.HWND);
                        ShowWindow(hwnd, SW_RESTORE);
                        SetForegroundWindow(hwnd);
                        return true;
                    }
                }
                catch
                {
                    // Ignore windows that are not File Explorer windows.
                }
            }
        }
        catch
        {
            // Fall through to opening a new window.
        }

        return false;
    }

    private static string ToFileUrl(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        try
        {
            return new Uri(path.TrimEnd('\\', '/')).AbsoluteUri.TrimEnd('/');
        }
        catch (UriFormatException)
        {
            return path.TrimEnd('\\', '/');
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
