using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SeewoAutoLogin
{
    public partial class ManagementWindow
    {
        private readonly App _app;
        private readonly DispatcherTimer _qrCountdownTimer;
        private readonly QrLoginCoordinator _qrLoginCoordinator;
        private readonly SeewoAuthService _authService;
        private CancellationTokenSource _passwordLoginCancellation;
        private CancellationTokenSource _qrLoginCancellation;
        private DateTimeOffset _qrExpiresAt;
        private bool _webViewReady;
        private bool _unlocked;
        private bool _webViewInitialized;
        private bool _autoInstallAttempted;

        public ManagementWindow()
        {
            InitializeComponent();
            // 显式指定窗口图标：只用 exe 图标时，任务栏会沿用 Windows 的旧图标缓存，
            // 换图标后用户看到的仍是旧的。从嵌入资源直接加载可确保与安装包一致。
            try { Icon = App.LoadWindowIcon(); } catch { }
            _app = (App)Application.Current;
            _qrLoginCoordinator = _app?.QrLoginCoordinator;
            _authService = _app?.AuthService;

            if (_qrLoginCoordinator != null)
                _qrLoginCoordinator.StateChanged += QrLoginCoordinator_StateChanged;
            _qrCountdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _qrCountdownTimer.Tick += QrCountdownTimer_Tick;

            Loaded += OnLoaded;
            Closed += (s, e) =>
            {
                StopSeewoMonitor();
                // 必须退订：QrLoginCoordinator 挂在 App 上，不退订就把每个关掉的窗口连同它的
                // WebView2 一起钉在内存里，之后每次扫码状态变化还会往已关闭窗口发消息。
                if (_qrLoginCoordinator != null)
                    _qrLoginCoordinator.StateChanged -= QrLoginCoordinator_StateChanged;
            };
        }

        /// <summary>密码保护启用且尚未解锁时，除 unlock 外的 WebView 消息一律忽略</summary>
        private bool IsLocked =>
            _app.Config.UsePluginPassword &&
            !string.IsNullOrEmpty(_app.Config.PluginPasswordHash) &&
            !_unlocked;

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded; // 窗口重新显示时不重复初始化

            try
            {
                await InitializeWebViewAsync();
            }
            catch (Exception ex)
            {
                _app?.WriteDiagnosticLog($"[WebView2] 初始化失败: {ex}");

                // Win7 上老显卡驱动会让 WebView2 的 GPU 进程起不来，症状和"初始化失败"混在一起。
                // 关掉 GPU 用软件渲染重建环境再试一次：成了就静默继续，别让用户以为程序坏了。
                if (WebView2Runtime.IsLegacyWindows && !WebView2Runtime.ForceSoftwareRendering)
                {
                    _app?.WriteDiagnosticLog("[WebView2] 改用软件渲染重试一次（--disable-gpu）");
                    WebView2Runtime.ForceSoftwareRendering = true;
                    WebView2Runtime.ResetEnvironment();
                    try
                    {
                        await InitializeWebViewAsync();
                        return;
                    }
                    catch (Exception retryEx)
                    {
                        _app?.WriteDiagnosticLog($"[WebView2] 软件渲染重试仍失败: {retryEx}");
                        ShowStatusPanel("界面初始化失败", FailingPanelText(retryEx),
                            showRetry: true, showInstall: !WebView2Runtime.IsInstalled, showDownload: true);
                        return;
                    }
                }

                ShowStatusPanel("界面初始化失败", FailingPanelText(ex),
                    showRetry: true, showInstall: !WebView2Runtime.IsInstalled, showDownload: true);
            }
        }

        private static string FailingPanelText(Exception ex)
            => $"WebView2 初始化失败：{ex.Message}\n\n可点击「重新检测」重试，或「查看日志」了解详情。";




        private async void OnDomContentLoaded(object sender, object e)
        {
            if (_webViewReady) return;
            _webViewReady = true;
            HideStatusPanel();

            await SendToJs(new
            {
                type = "init",
                version = AppVersion,
                // 构建时间：关于页在版本号后面跟一句「今天 / 3 天前 / 9月14日」，
                // 报障时不用再问用户「你装的哪个包」
                buildDate = BuildInfo.DescribeBuildAge(),
                buildDateExact = BuildInfo.DescribeBuildDate(),
                // 整份语言包随 init 下发：前端按 data-i18n 标注的静态文案与 t() 动态文案共用这一份
                i18n = I18n.Current,
                locale = I18n.Locale,
                accounts = GetAccountList(),
                needsPassword = _app.Config.UsePluginPassword && !string.IsNullOrEmpty(_app.Config.PluginPasswordHash),
                config = new
                {
                    maxVisibleAccounts = PluginConfig.MaxVisibleAccounts,
                    autoStartText = AutoStartService.DescribeState(),
                    updateSource = _app.Config.UpdateSource ?? ""
                }
            });
            // 同时推送设置状态、自检状态和希沃状态
            await SendSettings();
            await SendStatus();
            await SendSeewoStatus();
            UpdateGatewayStatus();
            StartSeewoMonitor();

            // 双击 .swalcfg 启动：等界面和数据都到位再弹导入向导，否则差异列表是空的
            var pendingImport = _app?.PendingImportPath;
            if (!string.IsNullOrWhiteSpace(pendingImport))
            {
                _app.PendingImportPath = null;
                _ = HandleImportPackageAsync(pendingImport);
            }

            // 希沃客户端版本变化提示（仅在检测到变化的那一次启动推送一次）
            var seewoVersionChange = _app?.SeewoVersionChange;
            if (seewoVersionChange != null && seewoVersionChange.Changed)
            {
                await SendToJs(new
                {
                    type = "seewo-version-changed",
                    from = seewoVersionChange.Previous ?? "",
                    to = seewoVersionChange.Current ?? ""
                });
            }

            // 首次使用引导：欢迎界面选择了「查看教程」时自动播放（等界面渲染稳定再开始）
            if (_app.Config.PendingTour)
            {
                await Task.Delay(700);
                await SendToJs(new { type = "start-tour" });
                _app.WriteDiagnosticLog("[Tour] 已自动播放使用教程");
            }

            // 启动时自动检查更新（仅一次，失败静默）
            if (_app.Config.AutoCheckUpdate) await HandleCheckUpdateAsync(manual: false);

            // 后台自动更新完成后的第一次打开界面：右下角提示一次「升级完成」
            _ = SendUpgradeNoticeIfNeededAsync();
        }

        internal static string AppVersion
        {
            get
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                if (version == null) return "0.0.0";
                return version.Revision > 0
                    ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"
                    : $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }










    }
}
