using System.Windows;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using DesktopHub.Models;
using DesktopHub.Services;
using DesktopShell;

namespace DesktopHub;

public partial class App : Application
{
    public AppearanceSettingsStore SettingsStore { get; } = new();
    public HubSettingsStore HubSettingsStore { get; } = new();
    public DesktopGroupStore DesktopGroupStore { get; } = new();
    public WallpaperLibraryStore WallpaperLibraryStore { get; } = new();
    public AppearanceSettings Appearance { get; private set; } = new();
    public HubSettings HubSettings { get; private set; } = new();
    public bool ExitRequested { get; private set; }
    public bool IsBackgroundLaunch { get; private set; }
    private Forms.NotifyIcon? _trayIcon;
    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) => WriteCrashLog(args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception) WriteCrashLog(exception);
        };
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _singleInstanceMutex = new Mutex(true, $"Local\\AwesomeWallpaperDesktopHub-{Environment.UserName}", out var createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }
        IsBackgroundLaunch = e.Args.Any(argument => argument.Equals("--background", StringComparison.OrdinalIgnoreCase));
        SessionEnding += (_, _) =>
        {
            ExitRequested = true;
            if (MainWindow is DesktopHub.MainWindow mainWindow)
                mainWindow.RestoreDesktopIconsForSessionEnding();
        };
        if (DesktopIconRecoveryWatchdog.TryRunWorker(e.Args, out var recoveryExitCode))
        {
            Shutdown(recoveryExitCode);
            return;
        }

        try
        {
            DesktopIconRecoveryWatchdog.RecoverAbandonedSessions();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"이전 실행에서 남은 바탕화면 아이콘 복구 정보를 처리하지 못했습니다. Windows 바탕화면 아이콘 표시 상태를 확인해 주세요.\n\n{ex.Message}",
                "바탕화면 복구 확인",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        try
        {
            Appearance = SettingsStore.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(
                $"저장된 테마 설정을 불러오지 못했습니다. 이번 실행에서는 기본 설정을 사용합니다.\n\n{ex.Message}",
                "데스크톱 허브 설정",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        ThemeService.Apply(Resources, Appearance);
        try
        {
            HubSettings = HubSettingsStore.Load();
            HubSettings.StartWithWindows = WindowsStartupRegistration.IsEnabled();
            // Upgrade older registrations that may contain a relative DLL path
            // or launch through the terminal's dotnet command.
            if (HubSettings.StartWithWindows)
                WindowsStartupRegistration.SetEnabled(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.SecurityException)
        {
            HubSettings = new HubSettings();
            WriteCrashLog(ex);
        }
        MainWindow = new MainWindow();
        InitializeTrayIcon();
        MainWindow.Show();
        if (IsBackgroundLaunch)
            MainWindow.Hide();
    }

    public void SaveHubSettings()
    {
        try { HubSettingsStore.Save(HubSettings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteCrashLog(ex);
            throw;
        }
    }

    public void RequestExit()
    {
        if (ExitRequested) return;
        ExitRequested = true;
        if (MainWindow is DesktopHub.MainWindow mainWindow)
            mainWindow.RequestApplicationExit();
        else
            Shutdown();
    }

    public void ShowHubWindow()
    {
        if (MainWindow is not DesktopHub.MainWindow mainWindow) return;
        if (!mainWindow.Dispatcher.CheckAccess())
        {
            mainWindow.Dispatcher.BeginInvoke(new Action(ShowHubWindow));
            return;
        }
        if (!mainWindow.IsVisible) mainWindow.Show();
        if (mainWindow.WindowState == WindowState.Minimized) mainWindow.WindowState = WindowState.Normal;
        mainWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        if (_singleInstanceMutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); }
                catch (ApplicationException) { }
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("허브 열기", null, (_, _) => ShowHubWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => RequestExit());
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
            Text = "Awesome Wallpaper Desktop Hub",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowHubWindow();
    }

    private static void WriteCrashLog(Exception exception)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwesomeWallPaper", "Logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "DesktopHub-crash.log");
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] Unhandled exception{Environment.NewLine}{exception}{Environment.NewLine}{new string('-', 80)}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
            // Crash logging must never replace or mask the original exception.
        }
    }

    public bool SaveAppearance()
    {
        try
        {
            SettingsStore.Save(Appearance);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"테마 변경은 적용됐지만 저장하지 못했습니다.\n\n{ex.Message}",
                "데스크톱 허브 설정",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }
}
