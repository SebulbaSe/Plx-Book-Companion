namespace PlxBookCompanion;

public partial class MainPage : ContentPage
{
	private const string HostPage = "wwwroot/index.html";

	public MainPage()
	{
		InitializeComponent();
#if WINDOWS
		blazorWebView.HandlerChanged += StartBrowser;
#else
		blazorWebView.HostPage = HostPage;
#endif
	}

#if WINDOWS
	/// <summary>
	/// Starts the browser with its files in AppData, then loads the page. MAUI ignores
	/// BlazorWebViewInitializingEventArgs.UserDataFolder and would put them next to the program, which may
	/// be write protected. The first start decides, and nothing starts before HostPage is set.
	/// </summary>
	private async void StartBrowser(object? sender, EventArgs e)
	{
		if (blazorWebView.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.WebView2 browser) return;
		blazorWebView.HandlerChanged -= StartBrowser;
		try
		{
			var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(
				null, Services.AppPaths.WebView, null);
			await browser.EnsureCoreWebView2Async(environment);
		}
		catch (Exception ex)
		{
			// Without the WebView2 runtime MAUI shows where to get it.
			System.Diagnostics.Debug.WriteLine(ex);
		}
		blazorWebView.HostPage = HostPage;
	}
#endif
}
