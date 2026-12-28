#if MACCATALYST
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using ObjCRuntime;
#endif

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for picking folders using native dialogs.
/// Note: This app runs without sandbox, so no security-scoped bookmarks are needed.
/// </summary>
public class FolderPickerService
{
    /// <summary>
    /// Raised whenever the user grants access to a folder so that pages
    /// showing a stale "cannot access" state can re-run their checks.
    /// </summary>
    public event EventHandler<string>? AccessGranted;

    /// <summary>
    /// Lets other parts of the app (e.g., the startup access dialog) notify
    /// subscribers that access has changed without going through the picker.
    /// </summary>
    public void RaiseAccessGranted(string path) => AccessGranted?.Invoke(this, path);

    /// <summary>
    /// Check if a folder path is accessible
    /// </summary>
    public bool CanAccessFolder(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;

        try
        {
            if (!Directory.Exists(path)) return false;
            Directory.GetFileSystemEntries(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Open a folder picker dialog and return the selected path.
    /// </summary>
    public async Task<string?> PickFolderAsync(string? initialPath = null)
    {
        try
        {
#if MACCATALYST
            var picked = await PickFolderMacAsync(initialPath);
#elif WINDOWS
            var picked = await PickFolderWindowsAsync(initialPath);
#else
            string? picked = null;
#endif
            if (!string.IsNullOrEmpty(picked))
                AccessGranted?.Invoke(this, picked);
            return picked;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FolderPickerService] Error: {ex.Message}");
            return null;
        }
    }

#if MACCATALYST
    private Task<string?> PickFolderMacAsync(string? initialPath)
    {
        var tcs = new TaskCompletionSource<string?>();

        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var picker = new UIDocumentPickerViewController(new[] { UTTypes.Folder }, false);

                // Set initial directory if provided and exists
                if (!string.IsNullOrEmpty(initialPath) && Directory.Exists(initialPath))
                {
                    picker.DirectoryUrl = NSUrl.FromFilename(initialPath);
                    Console.WriteLine($"[FolderPickerService] Set initial directory: {initialPath}");
                }
                else if (!string.IsNullOrEmpty(initialPath))
                {
                    // Try parent directory if the exact path doesn't exist
                    var parentDir = Path.GetDirectoryName(initialPath);
                    if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
                    {
                        picker.DirectoryUrl = NSUrl.FromFilename(parentDir);
                        Console.WriteLine($"[FolderPickerService] Set initial directory to parent: {parentDir}");
                    }
                }

                var window = UIApplication.SharedApplication.ConnectedScenes
                    .OfType<UIWindowScene>()
                    .SelectMany(s => s.Windows)
                    .FirstOrDefault(w => w.IsKeyWindow);

                var viewController = window?.RootViewController;
                if (viewController == null)
                {
                    tcs.SetResult(null);
                    return;
                }

                while (viewController?.PresentedViewController != null)
                {
                    viewController = viewController.PresentedViewController;
                }

                var pickerDelegate = new FolderPickerDelegate(tcs);
                picker.Delegate = pickerDelegate;

                viewController!.PresentViewController(picker, true, null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FolderPickerService] Mac error: {ex.Message}");
                tcs.TrySetResult(null);
            }
        });

        return tcs.Task;
    }

    private class FolderPickerDelegate : UIDocumentPickerDelegate
    {
        private readonly TaskCompletionSource<string?> _tcs;

        public FolderPickerDelegate(TaskCompletionSource<string?> tcs)
        {
            _tcs = tcs;
        }

        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl url)
        {
            _tcs.TrySetResult(url?.Path);
        }

        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls)
        {
            _tcs.TrySetResult(urls?.FirstOrDefault()?.Path);
        }

        public override void WasCancelled(UIDocumentPickerViewController controller)
        {
            _tcs.TrySetResult(null);
        }
    }
#endif

#if WINDOWS
    private static Task<string?> PickFolderWindowsAsync(string? initialPath)
    {
        var tcs = new TaskCompletionSource<string?>();

        var thread = new Thread(() =>
        {
            try
            {
                using var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Select Folder",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = true
                };

                // Set initial directory if provided
                if (!string.IsNullOrEmpty(initialPath) && Directory.Exists(initialPath))
                {
                    dialog.InitialDirectory = initialPath;
                }

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    tcs.SetResult(dialog.SelectedPath);
                }
                else
                {
                    tcs.SetResult(null);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FolderPickerService] Windows error: {ex.Message}");
                tcs.SetResult(null);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }
#endif
}
