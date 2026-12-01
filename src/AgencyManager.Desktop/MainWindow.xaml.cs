using System.IO;
using System.Windows;
using System.Windows.Input;

namespace AgencyManager.Desktop;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        if (blazorWebView.Services == null && Application.Current.Resources.Contains("services"))
        {
            blazorWebView.Services = (IServiceProvider)Application.Current.Resources["services"];
        }

        blazorWebView.BlazorWebViewInitializing += (_, e) =>
        {
            var udf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VividPulse", "WebView2");
            Directory.CreateDirectory(udf);
            e.UserDataFolder = udf;
        };

        blazorWebView.BlazorWebViewInitialized += (_, e) =>
        {
            e.WebView.CoreWebView2.ProcessFailed += (_, pfArgs) =>
            {
                if (pfArgs.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                    pfArgs.ProcessFailedKind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        try { e.WebView.Reload(); } catch { }
                    });
                }
            };
        };

        Closing += async (_, _) =>
        {
            try { await blazorWebView.DisposeAsync(); } catch { }
        };

        Loaded += (_, _) =>
        {
            Activate();
            blazorWebView.Focus();
            Keyboard.Focus(blazorWebView);
        };
    }
}