using Foundation;
using PlxBookCompanion.Services;
using UIKit;

namespace PlxBookCompanion;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	private NSObject? _keyWindowObserver;
	private Timer? _firstMouseTimer;

	/// <summary>
	/// The window's own views are built after launch, and each of them answers the first click itself -
	/// patching only on activation reached NSView alone after a restart, so the first click was lost
	/// again until the Mac next slept. So: every second while the window settles, and whenever a window
	/// becomes key from then on.
	/// </summary>
	public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
	{
		var result = base.FinishedLaunching(application, launchOptions);
		var ticks = 0;
		_firstMouseTimer = new Timer(_ =>
		{
			MainThread.BeginInvokeOnMainThread(EnableFirstMouse);
			if (++ticks >= 30) _firstMouseTimer?.Dispose();
		}, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
		_keyWindowObserver = NSNotificationCenter.DefaultCenter.AddObserver(
			new NSString("NSWindowDidBecomeKeyNotification"), _ => EnableFirstMouse());
		return result;
	}

	/// <summary>Called on every activation: the window's views exist by then, and new ones get patched too.</summary>
	internal static void EnableFirstMouse()
	{
		try
		{
			var patched = FirstMouse.Apply();
			if (patched > 0)
				IPlatformApplication.Current?.Services.GetService<LogService>()?.Info("App", $"First click accepted in {patched} more view class(es)");
		}
		catch (Exception ex)
		{
			IPlatformApplication.Current?.Services.GetService<LogService>()?.Error("App", "Accepting the first click", ex);
		}
	}

	/// <summary>
	/// A double-clicked .plxbookcompanion backup, handed over by the SceneDelegate: under the scene lifecycle
	/// the 27 SDKs require, application:openURL:options: is no longer called. The file sits outside the
	/// sandbox, so the security scope is held only while its bytes are read; the restore and its alert
	/// then run without blocking the main thread the alert needs.
	/// </summary>
	internal static void OpenBackupFile(NSUrl url)
	{
		var backup = IPlatformApplication.Current?.Services.GetService<SettingsBackupService>();
		if (backup == null || url.Path is not { } path)
			return;

		MemoryStream content;
		var scoped = url.StartAccessingSecurityScopedResource();
		try
		{
			content = new MemoryStream(File.ReadAllBytes(path));
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[AppDelegate] Opening {path} failed: {ex.Message}");
			return;
		}
		finally
		{
			if (scoped) url.StopAccessingSecurityScopedResource();
		}

		_ = backup.HandleOpenedFileAsync(content, Path.GetFileName(path));
	}
}
