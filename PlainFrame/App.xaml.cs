using Microsoft.UI.Xaml;
using PlainFrame.Services;
using PlainFrame.Views;

namespace PlainFrame;

public partial class App : Application
{
    public static MainWindow? MainWin { get; private set; }
#if !REVIEW_UI
    private readonly SingleInstanceService _singleInstance = new();
#endif

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if REVIEW_UI
        UnhandledException += (_, err) => MainWindow.ReportFailure(err.Exception);
        try
        {
            MainWin = new MainWindow([]);
            MainWin.StartReview();
        }
        catch (Exception ex) { MainWindow.ReportFailure(ex); }
#else
        string[] cliFiles = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith('-') && (File.Exists(a) || Directory.Exists(a)))
            .ToArray();

        bool acquired = _singleInstance.TryAcquirePrimary();
        if (!acquired)
        {
            if (SingleInstanceService.SendFilesToPrimary(cliFiles))
            {
                Exit();
                return;
            }

            // Previous instance was mid-shutdown when we raced its mutex; wait briefly and take over cleanly
            for (int attempt = 0; attempt < 12 && !acquired; attempt++)
            {
                Thread.Sleep(50);
                acquired = _singleInstance.TryAcquirePrimary();
            }
            if (!acquired)
            {
                SingleInstanceService.SendFilesToPrimary(cliFiles);
                Exit();
                return;
            }
        }

        MainWin = new MainWindow(cliFiles);
        MainWin.BeforeProcessExit = () => _singleInstance.Dispose();
        MainWin.Closed += (_, _) => _singleInstance.Dispose();
        _singleInstance.FilesReceived += files =>
        {
            MainWin?.DispatcherQueue.TryEnqueue(() => MainWin.HandleExternalFiles(files));
        };
        MainWin.Activate();
        MainWin.EnsureForegroundOnLaunch();
#endif
    }
}
