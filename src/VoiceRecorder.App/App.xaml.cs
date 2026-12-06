using System.IO;
using System.Windows;
using VoiceRecorder.App.Services;
using VoiceRecorder.App.ViewModels;
using VoiceRecorder.Audio;
using VoiceRecorder.Core;
using VoiceRecorder.Storage;
using VoiceRecorder.Transcription;
using WinForms = System.Windows.Forms;

namespace VoiceRecorder.App;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\VoiceRecorder-SingleInstance";
    private const string ActivateEventName = @"Local\VoiceRecorder-SingleInstance-Activate";

    private static WinForms.NotifyIcon? _trayIcon;
    private static WinForms.ToolStripMenuItem? _menuItemStart;
    private static WinForms.ToolStripMenuItem? _menuItemPause;
    private static WinForms.ToolStripMenuItem? _menuItemStop;
    private static MainWindow? _mainWindow;
    private static FileSessionStore? _store;
    private static BackupCoordinator? _backup;
    private static Mutex? _instanceMutex;
    private static EventWaitHandle? _activateEvent;
    private static System.Threading.RegisteredWaitHandle? _activateRegistration;
    private static bool _shutdownStarted;

    public static new App Current => (App)System.Windows.Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Instancia única: si ya hay otra, la despertamos y salimos.
        var smokeProfile = e.Args is ["--smoke-profile", var value] && Guid.TryParseExact(value, "N", out var profileId)
            ? profileId.ToString("N") : null;
        var instanceSuffix = smokeProfile is null ? string.Empty : "-" + smokeProfile;
        _instanceMutex = new Mutex(true, MutexName + instanceSuffix, out var createdNew);
        if (!createdNew)
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName + instanceSuffix, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }

            System.Windows.MessageBox.Show(
                "Voice Recorder ya está en ejecución.",
                "Voice Recorder",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName + instanceSuffix);
        _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => ShowMainWindow(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        var dataDir = smokeProfile is null
            ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceRecorder")
            : Path.Join(Path.GetTempPath(), "VoiceRecorder-smoke", smokeProfile);
        var models = new ModelManager(Path.Join(dataDir, "models"));
        var themes = new ThemeService(dataDir);
        themes.Initialize();
        var settings = new SettingsService(dataDir);
        if (!EnsureLegalNoticeAccepted(settings))
        {
            Shutdown();
            return;
        }

        // Sesiones en carpetas (Sesiones\AAAA\MM\...); la antigua sessions.db se migra una vez.
        _store = new FileSessionStore(Path.Join(dataDir, "Sesiones"));
        string? migrationError = null;
        try
        {
            SqliteMigration.MigrateIfNeeded(Path.Join(dataDir, "sessions.db"), _store);
        }
        catch (Exception ex)
        {
            migrationError = ex.Message;
        }

        var audioDirectory = Path.Join(dataDir, "audio");
        var recoveryStatus = RestoreRecordings(_store, audioDirectory);
        _backup = new BackupCoordinator(settings, _store);
        var viewModel = new MainViewModel(_store, models, new WasapiDeviceEnumerator(), themes, settings, new TranscriptionLog(dataDir), audioDirectory);
        _backup.SessionsDownloaded += () => Current.Dispatcher.BeginInvoke(() => viewModel.LoadHistory(viewModel.SearchText));
        if (migrationError is not null)
        {
            viewModel.StatusText = $"No se pudieron migrar las sesiones antiguas (sessions.db): {migrationError}";
        }
        else if (recoveryStatus is not null)
        {
            viewModel.StatusText = recoveryStatus;
        }

        _mainWindow = new MainWindow(viewModel, _store, settings, _backup);
        _mainWindow.DataContext = viewModel;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.StateText) or nameof(MainViewModel.PauseButtonText))
            {
                UpdateTrayState(viewModel.StateText);
            }
        };

        // Apagado de Windows / cierre de sesión: limpiar antes de salir.
        SessionEnding += (_, args) =>
        {
            args.Cancel = true;
            BeginCleanShutdown();
        };

        InitTray(viewModel);
        _mainWindow.Show();
        UpdateTrayState(viewModel.StateText);

        // Comprobación de actualizaciones en segundo plano (5s tras arrancar).
        _ = viewModel.CheckForUpdatesDelayedAsync();
    }

    private static string? RestoreRecordings(ISessionFileStore store, string audioDirectory)
    {
        try
        {
            return RecordingRecovery.Restore(store, audioDirectory) switch
            {
                (0, 0) => null,
                (var recovered, 0) => $"Grabaciones recuperadas en el historial: {recovered}.",
                (var recovered, var pending) =>
                    $"Grabaciones recuperadas: {recovered}. Pendientes de adjuntar: {pending}. Carpeta temporal: {audioDirectory}",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"No se pudo revisar la carpeta de grabaciones pendientes: {ex.Message}";
        }
    }

    /// <summary>
    /// Muestra el aviso legal la primera vez (o cuando cambia su versión) y
    /// guarda la aceptación. Devuelve false si el usuario no la acepta.
    /// </summary>
    private static bool EnsureLegalNoticeAccepted(SettingsService settings)
    {
        settings.Load();
        if (!LegalNotice.RequiresAcceptance(settings.AcceptedLegalNoticeVersion))
        {
            return true;
        }

        var answer = System.Windows.MessageBox.Show(
            LegalNotice.Summary,
            LegalNotice.Title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Information,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return false;
        }

        settings.AcceptedLegalNoticeVersion = LegalNotice.Version;
        settings.Save();
        return true;
    }

    private static void InitTray(MainViewModel viewModel)
    {
        var iconPath = Path.Join(AppContext.BaseDirectory, "Assets", "app.ico");
        var icon = File.Exists(iconPath) ? new System.Drawing.Icon(iconPath) : System.Drawing.SystemIcons.Application;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(new WinForms.ToolStripMenuItem($"Voice Recorder v{AppInfo.Version}") { Enabled = false });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Mostrar ventana", null, (_, _) => ShowMainWindow());
        menu.Items.Add("Historial", null, (_, _) => ShowMainWindow(window => window.ShowHistory()));
        menu.Items.Add("Configuración", null, (_, _) => ShowMainWindow(window => window.OpenSettings()));

        menu.Items.Add(new WinForms.ToolStripSeparator());
        _menuItemStart = (WinForms.ToolStripMenuItem)menu.Items.Add("▶ Iniciar", null, (_, _) => DispatcherInvoke(() => viewModel.StartCommand.Execute(null)));
        _menuItemPause = (WinForms.ToolStripMenuItem)menu.Items.Add("⏸ Pausar / Reanudar", null, (_, _) => DispatcherInvoke(() => viewModel.PauseResumeCommand.Execute(null)));
        _menuItemStop = (WinForms.ToolStripMenuItem)menu.Items.Add("■ Detener", null, (_, _) => DispatcherInvoke(() => viewModel.StopCommand.Execute(null)));

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Aviso legal", null, (_, _) => LegalNotice.OpenDocument("DISCLAIMER.md"));
        menu.Items.Add("Privacidad", null, (_, _) => LegalNotice.OpenDocument("PRIVACY.md"));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => Current.ExitApplication());

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "Voice Recorder · Transcriptor de llamadas",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
    }

    /// <summary>Brings the main window to the front and, optionally, runs an action on it (open history, settings).</summary>
    private static void ShowMainWindow(Action<MainWindow>? then = null)
    {
        DispatcherInvoke(() =>
        {
            if (_mainWindow is not { } window)
            {
                return;
            }

            window.Show();
            window.Activate();
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            then?.Invoke(window);
        });
    }

    public static void UpdateTrayState(string stateText)
    {
        if (_menuItemStart is null || _menuItemPause is null || _menuItemStop is null)
        {
            return;
        }

        DispatcherInvoke(() =>
        {
            var vm = _mainWindow?.ViewModel;
            _menuItemStart.Enabled = vm?.CanStart == true;
            var recording = vm is { State: Core.SessionState.Recording or Core.SessionState.Paused, IsFinalizing: false };
            _menuItemPause.Enabled = recording;
            _menuItemStop.Enabled = recording;
            if (_trayIcon is not null && vm is not null)
            {
                _trayIcon.Text = $"Voice Recorder {AppInfo.Version} · {stateText}";
            }
        });
    }

    public static void ShowBalloon(string title, string message)
    {
        _trayIcon?.ShowBalloonTip(3000, title, message, WinForms.ToolTipIcon.Info);
    }

    private void ExitApplication() => BeginCleanShutdown();

    /// <summary>
    /// Apaga la app de forma ordenada: cancela importaciones, detiene y guarda
    /// la sesión activa y libera los recursos antes de Shutdown.
    /// </summary>
    private static void BeginCleanShutdown()
    {
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        DispatcherInvoke(async () =>
        {
            if (_mainWindow?.ViewModel is { } viewModel)
            {
                viewModel.CancelImport();
                await viewModel.StopIfActiveAsync();
                viewModel.DisposeResources();
            }

            Current.Shutdown();
        });
    }

    private static void DispatcherInvoke(Action action)
    {
        Current.Dispatcher.Invoke(action);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        var viewModel = _mainWindow?.ViewModel;
        viewModel?.CancelImport();
        viewModel?.DisposeResources();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        _activateRegistration?.Unregister(null);
        _activateEvent?.Dispose();
        _backup?.Dispose();

        try
        {
            _instanceMutex?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // El hilo actual no es el propietario (arranque duplicado): nada que liberar.
        }

        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
