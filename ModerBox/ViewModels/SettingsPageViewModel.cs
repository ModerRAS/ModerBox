using ModerBox.Common;
using ModerBox.Services.Startup;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace ModerBox.ViewModels {
    public class SettingsPageViewModel : ViewModelBase {
#if MODERBOX_NATIVE_AOT
        private const string UpdateChannel = "nativeaot";
#else
        private const string UpdateChannel = "nightly";
#endif

        public ReactiveCommand<Unit, Unit> CheckUpdate { get; }
        public ReactiveCommand<Unit, Unit> CheckUpdateBackRoute { get; }

        private string _log = "点击下方按钮可以检查并更新";
        public string Log {
            get => _log;
            private set => this.RaiseAndSetIfChanged(ref _log, value);
        }

        public bool IsAutoStartSupported => AutoStartService.IsSupported;

        private bool _autoStartEnabled;
        public bool AutoStartEnabled {
            get => _autoStartEnabled;
            set {
                if (value == _autoStartEnabled) {
                    return;
                }

                if (!AutoStartService.IsSupported) {
                    AutoStartStatusText = "当前系统不支持开机自启";
                    this.RaisePropertyChanged(nameof(AutoStartEnabled));
                    return;
                }

                try {
                    AutoStartService.SetEnabled(value);
                    _autoStartEnabled = value;
                    AutoStartStatusText = value ? "开机自启已开启" : "开机自启已关闭";
                } catch (Exception ex) {
                    AutoStartStatusText = $"开机自启设置失败: {ex.Message}";
                }

                this.RaisePropertyChanged(nameof(AutoStartEnabled));
            }
        }

        private string _autoStartStatusText = string.Empty;
        public string AutoStartStatusText {
            get => _autoStartStatusText;
            private set => this.RaiseAndSetIfChanged(ref _autoStartStatusText, value);
        }

        public SettingsPageViewModel() {
            CheckUpdate = ReactiveCommand.CreateFromTask(CheckUpdateTask);
            CheckUpdateBackRoute = ReactiveCommand.CreateFromTask(CheckUpdateBackRouteTask);
            LoadAutoStartState();
        }

        private void LoadAutoStartState() {
            if (!AutoStartService.IsSupported) {
                _autoStartEnabled = false;
                AutoStartStatusText = "当前系统不支持开机自启";
                return;
            }

            try {
                _autoStartEnabled = AutoStartService.IsEnabled();
                AutoStartStatusText = _autoStartEnabled ? "开机自启已开启" : "开机自启已关闭";
            } catch (Exception ex) {
                _autoStartEnabled = false;
                AutoStartStatusText = $"读取开机自启状态失败: {ex.Message}";
            }
        }

        public async Task CheckUpdateTask() {
            try {
                await Util.UpdateMyApp((s) => {
                    Log = s;
                }, UpdateChannel);
            } catch {
                Log = "检查失败";
            }
        }

        public async Task CheckUpdateBackRouteTask() {
            try {
                await Util.UpdateMyAppBackRoute((s) => {
                    Log = s;
                }, UpdateChannel);
            } catch {
                Log = "检查失败";
            }
        }
    }
}
