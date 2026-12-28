namespace PlxBookCompanion;

public partial class MainPage : ContentPage
{
	public MainPage()
	{
		InitializeComponent();
#if WINDOWS
		// The default is a folder next to the program, which may be write protected.
		blazorWebView.BlazorWebViewInitializing += (_, e) => e.UserDataFolder = Services.AppPaths.WebView;
#endif
	}
}
