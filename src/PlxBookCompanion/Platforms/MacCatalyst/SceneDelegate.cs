using Foundation;
using UIKit;

namespace PlxBookCompanion;

/// <summary>
/// The window's scene. Apps built with the iOS/Mac Catalyst 27 SDKs must use the UIKit scene
/// lifecycle or they crash at launch on macOS 27, so an opened .plxbookcompanion backup arrives here rather
/// than in the AppDelegate: in the connection options when it launched the app, through
/// openURLContexts when the app was already running.
/// </summary>
[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
	[Export("scene:willConnectToSession:options:")]
	public override void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
	{
		base.WillConnect(scene, session, connectionOptions);
		if (connectionOptions.UrlContexts is { } contexts)
			Open(contexts);
	}

	[Export("scene:openURLContexts:")]
	public void OpenUrlContexts(UIScene scene, NSSet<UIOpenUrlContext> urlContexts) => Open(urlContexts);

	private static void Open(NSSet<UIOpenUrlContext> contexts)
	{
		foreach (var context in contexts)
			if (context.Url is { } url)
				AppDelegate.OpenBackupFile(url);
	}
}
