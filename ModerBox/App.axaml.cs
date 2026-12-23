using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ModerBox.Services.Startup;
using ModerBox.ViewModels;
using ModerBox.Views;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ModerBox {
    public partial class App : Application {
        private MainWindow? _mainWindow;
        private IClassicDesktopStyleApplicationLifetime? _desktop;
        private bool _isExplicitExit;

        public override void Initialize() {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted() {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
                _desktop = desktop;

                var mainWindow = new MainWindow {
                    DataContext = new MainWindowViewModel(),
                };
                mainWindow.Closing += OnMainWindowClosing;
                _mainWindow = mainWindow;

                // 开机自启时带 --minimized 参数，此时不显示主窗口，只保留托盘图标。
                if (!ContainsMinimizedArgument(desktop.Args) && !ContainsMinimizedArgument(Environment.GetCommandLineArgs())) {
                    desktop.MainWindow = mainWindow;
                }
            }

            base.OnFrameworkInitializationCompleted();
        }

        private static bool ContainsMinimizedArgument(IEnumerable<string>? args) {
            return args?.Any(arg => string.Equals(arg, AutoStartService.StartupArgument, StringComparison.OrdinalIgnoreCase)) == true;
        }

        private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e) {
            if (_isExplicitExit || e.CloseReason != WindowCloseReason.WindowClosing) {
                return;
            }

            if (!OperatingSystem.IsWindows() || sender is not Window window) {
                return;
            }

            // 关闭主窗口时隐藏到系统托盘，通过托盘菜单退出程序。
            e.Cancel = true;
            window.Hide();
        }

        private void ShowMainWindow() {
            if (_mainWindow is null) {
                return;
            }

            if (_desktop is not null && _desktop.MainWindow is null) {
                _desktop.MainWindow = _mainWindow;
            }

            if (!_mainWindow.IsVisible) {
                _mainWindow.Show();
            }

            if (_mainWindow.WindowState == WindowState.Minimized) {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Activate();
        }

        private void OnTrayIconClicked(object? sender, EventArgs e) {
            ShowMainWindow();
        }

        private void OnTrayShowMainWindowClick(object? sender, EventArgs e) {
            ShowMainWindow();
        }

        private void OnTrayExitClick(object? sender, EventArgs e) {
            _isExplicitExit = true;
            if (_desktop is not null) {
                _desktop.Shutdown();
            } else {
                _mainWindow?.Close();
            }
        }
    }
}
