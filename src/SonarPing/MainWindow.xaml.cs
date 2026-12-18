using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SonarPing.Services;
using SonarPing.ViewModels;
using Windows.UI;
using WinRT.Interop;

namespace SonarPing;

public sealed partial class MainWindow : Window
{
    private const uint WmSetIcon = 0x0080;
    private const nint IconSmall = 0;
    private const nint IconBig = 1;

    private MainViewModel? _viewModel;
    private WindowPlacementTracker? _placement;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Title = "SonarPing";
        AppWindow.Title = "SonarPing";
        ApplyWindowIcon();
        // Default size; RestoreAndTrackPlacement overrides from settings when available.
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 840));

        // Keep caption button glyphs in sync with Light/Dark/System theme changes.
        RootGrid.ActualThemeChanged += (_, _) => ApplyCaptionButtonColors();
        Activated += (_, _) => ApplyCaptionButtonColors();
        Closed += (_, _) =>
        {
            _placement?.Dispose();
            _placement = null;
        };
        ApplyCaptionButtonColors();
    }

    public void RestoreAndTrackPlacement(SettingsService settings)
    {
        _placement?.Dispose();
        _placement = new WindowPlacementTracker(this, settings);
        // Restore runs on first Activated so WinUI does not overwrite it with the default place.
    }

    public void NavigateToMain(MainViewModel viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.ThemeRequested -= OnThemeRequested;
        }

        _viewModel = viewModel;
        _viewModel.ThemeRequested += OnThemeRequested;
        ApplyTheme(viewModel.AppTheme);
        RootFrame.Navigate(typeof(MainPage), viewModel);
    }

    private void OnThemeRequested(object? sender, string theme) => ApplyTheme(theme);

    public void ApplyTheme(string theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        ApplyCaptionButtonColors();
    }

    /// <summary>
    /// Win32 caption buttons (min / max / close) don't inherit XAML RequestedTheme.
    /// Set AppWindow.TitleBar foreground colors explicitly for Dark mode visibility.
    /// </summary>
    private void ApplyCaptionButtonColors()
    {
        var titleBar = AppWindow.TitleBar;
        if (!titleBar.ExtendsContentIntoTitleBar && !ExtendsContentIntoTitleBar)
        {
            return;
        }

        var isDark = IsEffectivelyDark();
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            // Whitish glyphs on dark mica / dark content.
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 242, 242, 242);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 160, 160, 160);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(40, 255, 255, 255);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(60, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 28, 28, 28);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 128, 128, 128);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(30, 0, 0, 0);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(50, 0, 0, 0);
        }
    }

    private bool IsEffectivelyDark()
    {
        var theme = RootGrid.ActualTheme;
        if (theme == ElementTheme.Default)
        {
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }

        return theme == ElementTheme.Dark;
    }

    private void ApplyWindowIcon()
    {
        // Resolve against AppContext.BaseDirectory so single-file self-extracted EXEs
        // find Assets\AppIcon.ico regardless of current working directory.
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
            AppTitleBar.IconSource = new ImageIconSource
            {
                ImageSource = new BitmapImage(new Uri(iconPath))
            };
        }

        // Belt-and-suspenders Win32 WM_SETICON so taskbar & Alt+Tab always show the icon.
        var hwnd = WindowNative.GetWindowHandle(this);
        var hIconBig = LoadBestIcon(iconPath, 48);
        var hIconSmall = LoadBestIcon(iconPath, 16);
        if (hIconBig != nint.Zero)
        {
            SendMessage(hwnd, WmSetIcon, IconBig, hIconBig);
        }

        if (hIconSmall != nint.Zero)
        {
            SendMessage(hwnd, WmSetIcon, IconSmall, hIconSmall);
        }
    }

    private static nint LoadBestIcon(string iconPath, int size)
    {
        if (File.Exists(iconPath))
        {
            var loaded = LoadImage(nint.Zero, iconPath, 1 /*IMAGE_ICON*/, size, size, 0x00000010 /*LR_LOADFROMFILE*/);
            if (loaded != nint.Zero)
            {
                return loaded;
            }
        }

        if (!string.IsNullOrEmpty(Environment.ProcessPath))
        {
            return ExtractIcon(nint.Zero, Environment.ProcessPath, 0);
        }

        return nint.Zero;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string name, int type, int cx, int cy, int fuLoad);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ExtractIcon(nint hInst, string lpszExeFileName, int nIconIndex);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}
