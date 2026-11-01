namespace StoryGameTools
{
    public partial class MainPage : ContentPage
    {
        public MainPage()
        {
            InitializeComponent();
        }

#if WINDOWS
        private static void OnBlazorWebViewInitialized(
            object? sender,
            Microsoft.AspNetCore.Components.WebView.BlazorWebViewInitializedEventArgs e)
        {
            e.WebView.AllowDrop = true;
        }
#endif
    }
}
