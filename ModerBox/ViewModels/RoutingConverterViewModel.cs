using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using ModerBox.RoutingConverter;
using ReactiveUI;

namespace ModerBox.ViewModels;

/// <summary>界面上一条带时刻与级别的消息。</summary>
public sealed class RoutingMessageItem
{
    public RoutingMessageItem(DateTime timestamp, ConversionLogLevel level, string message)
    {
        Timestamp = timestamp;
        Level = level;
        Message = message ?? string.Empty;
    }

    public DateTime Timestamp { get; }
    public ConversionLogLevel Level { get; }
    public string Message { get; }
    public string TimeText => Timestamp.ToString("HH:mm:ss");
    public string LevelText => Level switch
    {
        ConversionLogLevel.Info => "信息",
        ConversionLogLevel.Warning => "警告",
        ConversionLogLevel.Error => "错误",
        _ => Level.ToString()
    };
    public string DisplayText => $"[{TimeText}] {LevelText}  {Message}";
}

/// <summary>“巡检路线转换”页面 ViewModel：选择 ZIP / 巡检目录，后台执行两个阶段，显示进度与消息，执行期间锁定操作。</summary>
public class RoutingConverterViewModel : ViewModelBase
{
    private readonly RoutingConverterService _service;
    private string _planZipPath = string.Empty;
    private string _workingDirectoryPath = string.Empty;
    private bool _isBusy;
    private string _statusMessage = "请选择巡检计划 ZIP 或巡检目录。";
    private int _progress;
    private bool _isProgressIndeterminate;
    private string _lastOutputPath = string.Empty;
    private string _lastError = string.Empty;

    public RoutingConverterViewModel() : this(new RoutingConverterService())
    {
    }

    public RoutingConverterViewModel(RoutingConverterService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        Messages = new ObservableCollection<RoutingMessageItem>();

        IObservable<bool> notBusy = this.WhenAnyValue(x => x.IsBusy).Select(busy => !busy);
        IObservable<bool> canGenerateRoute = this.WhenAnyValue(x => x.IsBusy, x => x.PlanZipPath)
            .Select(state => !state.Item1 && !string.IsNullOrWhiteSpace(state.Item2));
        IObservable<bool> canGenerateDat = this.WhenAnyValue(x => x.IsBusy, x => x.WorkingDirectoryPath)
            .Select(state => !state.Item1 && !string.IsNullOrWhiteSpace(state.Item2));

        SelectPlanZipCommand = ReactiveCommand.CreateFromTask(SelectPlanZipAsync, notBusy);
        SelectWorkingDirectoryCommand = ReactiveCommand.CreateFromTask(SelectWorkingDirectoryAsync, notBusy);
        GenerateRouteXmlCommand = ReactiveCommand.CreateFromTask(GenerateRouteXmlAsync, canGenerateRoute);
        GenerateDatFilesCommand = ReactiveCommand.CreateFromTask(GenerateDatFilesAsync, canGenerateDat);
        ClearMessagesCommand = ReactiveCommand.Create(ClearMessages, notBusy);
    }

    public ObservableCollection<RoutingMessageItem> Messages { get; }

    public ReactiveCommand<Unit, Unit> SelectPlanZipCommand { get; }
    public ReactiveCommand<Unit, Unit> SelectWorkingDirectoryCommand { get; }
    public ReactiveCommand<Unit, Unit> GenerateRouteXmlCommand { get; }
    public ReactiveCommand<Unit, Unit> GenerateDatFilesCommand { get; }
    public ReactiveCommand<Unit, Unit> ClearMessagesCommand { get; }

    public string PlanZipPath
    {
        get => _planZipPath;
        set => this.RaiseAndSetIfChanged(ref _planZipPath, value ?? string.Empty);
    }

    public string WorkingDirectoryPath
    {
        get => _workingDirectoryPath;
        set => this.RaiseAndSetIfChanged(ref _workingDirectoryPath, value ?? string.Empty);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
    }

    public int Progress
    {
        get => _progress;
        private set => this.RaiseAndSetIfChanged(ref _progress, value);
    }

    public int ProgressMaximum => 100;

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => this.RaiseAndSetIfChanged(ref _isProgressIndeterminate, value);
    }

    public string LastOutputPath
    {
        get => _lastOutputPath;
        private set => this.RaiseAndSetIfChanged(ref _lastOutputPath, value);
    }

    public string LastError
    {
        get => _lastError;
        private set => this.RaiseAndSetIfChanged(ref _lastError, value);
    }

    private async Task SelectPlanZipAsync()
    {
        try
        {
            IStorageProvider? storage = GetStorageProvider();
            if (storage == null)
            {
                AddMessage(ConversionLogLevel.Warning, "窗口尚未就绪，无法打开文件选择器。");
                return;
            }
            var options = new FilePickerOpenOptions
            {
                Title = "选择巡检计划 ZIP",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("ZIP 压缩包") { Patterns = new[] { "*.zip" } }
                }
            };
            IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(options);
            if (files.Count == 0) return;
            IStorageFile file = files[0];
            string path = file.TryGetLocalPath() ?? file.Path.ToString();
            if (string.IsNullOrWhiteSpace(path)) return;
            PlanZipPath = path;
            StatusMessage = $"已选择巡检计划：{path}";
            AddMessage(ConversionLogLevel.Info, $"已选择巡检计划 ZIP：{path}");
        }
        catch (Exception ex)
        {
            AddMessage(ConversionLogLevel.Error, $"选择巡检计划 ZIP 失败：{ex.Message}");
        }
    }

    private async Task SelectWorkingDirectoryAsync()
    {
        try
        {
            IStorageProvider? storage = GetStorageProvider();
            if (storage == null)
            {
                AddMessage(ConversionLogLevel.Warning, "窗口尚未就绪，无法打开目录选择器。");
                return;
            }
            var options = new FolderPickerOpenOptions
            {
                Title = "选择巡检目录（需含 route.xml 与原始计划 ZIP）",
                AllowMultiple = false
            };
            IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(options);
            if (folders.Count == 0) return;
            IStorageFolder folder = folders[0];
            string path = folder.TryGetLocalPath() ?? folder.Path.ToString();
            if (string.IsNullOrWhiteSpace(path)) return;
            WorkingDirectoryPath = path;
            StatusMessage = $"已选择巡检目录：{path}";
            AddMessage(ConversionLogLevel.Info, $"已选择巡检目录：{path}");
        }
        catch (Exception ex)
        {
            AddMessage(ConversionLogLevel.Error, $"选择巡检目录失败：{ex.Message}");
        }
    }

    private async Task GenerateRouteXmlAsync()
    {
        string zipPath = PlanZipPath;
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            AddMessage(ConversionLogLevel.Error, "请先选择巡检计划 ZIP 文件。");
            return;
        }
        IsBusy = true;
        LastError = string.Empty;
        Progress = 0;
        IsProgressIndeterminate = true;
        StatusMessage = "正在生成 route.xml…";
        try
        {
            RouteGenerationResult result = await Task.Run(() => _service.GenerateRouteXml(zipPath));
            AppendCoreMessages(result.Messages);
            Progress = 100;
            IsProgressIndeterminate = false;
            if (result.Success)
            {
                LastOutputPath = result.RouteXmlPath ?? string.Empty;
                StatusMessage = $"route.xml 生成成功：{LastOutputPath}";
                AddMessage(ConversionLogLevel.Info, $"操作完成，生成 route.xml：{LastOutputPath}");
            }
            else
            {
                LastError = result.ErrorMessage ?? "生成 route.xml 失败。";
                StatusMessage = LastError;
                if (result.Messages.Count == 0) AddMessage(ConversionLogLevel.Error, LastError);
            }
        }
        catch (Exception ex)
        {
            LastError = $"生成 route.xml 失败：{ex.Message}";
            StatusMessage = LastError;
            AddMessage(ConversionLogLevel.Error, LastError);
        }
        finally
        {
            IsProgressIndeterminate = false;
            IsBusy = false;
        }
    }

    private async Task GenerateDatFilesAsync()
    {
        string directory = WorkingDirectoryPath;
        if (string.IsNullOrWhiteSpace(directory))
        {
            AddMessage(ConversionLogLevel.Error, "请先选择巡检目录。");
            return;
        }
        IsBusy = true;
        LastError = string.Empty;
        Progress = 0;
        IsProgressIndeterminate = true;
        StatusMessage = "正在生成 .dat、回填工作簿并打包…";
        try
        {
            DatGenerationResult result = await Task.Run(() => _service.GenerateDatFiles(directory));
            AppendCoreMessages(result.Messages);
            Progress = 100;
            IsProgressIndeterminate = false;
            if (result.Success)
            {
                LastOutputPath = result.OutputZipPath ?? string.Empty;
                StatusMessage = $"生成 .dat 并打包成功：{LastOutputPath}";
                AddMessage(ConversionLogLevel.Info, $"操作完成，结果 ZIP：{LastOutputPath}");
                if (OperatingSystem.IsWindows())
                {
                    RevealInExplorer(LastOutputPath);
                }
                else
                {
                    AddMessage(ConversionLogLevel.Warning, "当前平台不是 Windows：结果 ZIP 已生成，但无法用资源管理器选中它，请手动打开输出目录。");
                }
            }
            else
            {
                LastError = result.ErrorMessage ?? "生成 .dat 文件失败。";
                StatusMessage = LastError;
                if (result.Messages.Count == 0) AddMessage(ConversionLogLevel.Error, LastError);
            }
        }
        catch (Exception ex)
        {
            LastError = $"生成 .dat 文件失败：{ex.Message}";
            StatusMessage = LastError;
            AddMessage(ConversionLogLevel.Error, LastError);
        }
        finally
        {
            IsProgressIndeterminate = false;
            IsBusy = false;
        }
    }

    private void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + path + "\"",
                UseShellExecute = true
            };
            Process? process = Process.Start(startInfo);
            process?.Dispose();
        }
        catch (Exception ex)
        {
            AddMessage(ConversionLogLevel.Warning, $"无法在资源管理器中选中结果 ZIP：{ex.Message}");
        }
    }

    private void AppendCoreMessages(IReadOnlyList<ConversionLogEntry> messages)
    {
        foreach (ConversionLogEntry entry in messages)
            Messages.Add(new RoutingMessageItem(entry.Timestamp, entry.Level, entry.Message));
    }

    private void AddMessage(ConversionLogLevel level, string message)
        => Messages.Add(new RoutingMessageItem(DateTime.Now, level, message));

    private void ClearMessages()
    {
        if (IsBusy) return;
        Messages.Clear();
    }

    private static IStorageProvider? GetStorageProvider()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow?.StorageProvider;
        return null;
    }
}
