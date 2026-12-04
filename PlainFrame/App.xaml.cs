using Microsoft.UI.Xaml;
using PlainFrame.Services;
using PlainFrame.Views;

namespace PlainFrame;

public partial class App : Application
{
    public static MainWindow? MainWin { get; private set; }
    private readonly SingleInstanceService _singleInstance = new();

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] cliFiles = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith('-') && (File.Exists(a) || Directory.Exists(a)))
            .ToArray();

        if (!_singleInstance.TryAcquirePrimary())
        {
            SingleInstanceService.SendFilesToPrimary(cliFiles);
            Exit();
            return;
        }

        MainWin = new MainWindow(cliFiles);
        MainWin.BeforeProcessExit = () => _singleInstance.Dispose();
        MainWin.Closed += (_, _) => _singleInstance.Dispose();
        _singleInstance.FilesReceived += files =>
        {
            MainWin?.DispatcherQueue.TryEnqueue(() => MainWin.HandleExternalFiles(files));
        };
        MainWin.Activate();
    }
}
