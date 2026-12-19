using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using SonarPing.Services.Network;
using SonarPing.ViewModels;
using Windows.UI;
using WinRT.Interop;

namespace SonarPing.Views;

public sealed class SubnetScanWindow : Window
{
    private const int GwlpHwndParent = -8;
    private const double IpColumnWidth = 176;
    private const double ProbeColumnWidth = 92;
    private const string MonoFont = "Cascadia Mono, Consolas";

    private static readonly SolidColorBrush SuccessBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush IdleBrush = new(Color.FromArgb(255, 138, 138, 138));

    private readonly SubnetScanViewModel _vm;
    private readonly MainViewModel _main;
    private readonly Window? _owner;
    private readonly Grid _root;
    private readonly TitleBar _titleBar;
    private readonly ComboBox _adapterCombo;
    private readonly TextBox _subnetBox;
    private readonly Button _startStopButton;
    private readonly TextBlock _statusStrip;
    private readonly TextBlock _footerHint;
    private readonly Grid _headerGrid;
    private readonly StackPanel _resultsPanel;
    private readonly ScrollViewer _bodyScroll;
    private readonly Border _gridCard;
    private bool _buildingUi;

    public SubnetScanWindow(SubnetScanViewModel viewModel, MainViewModel main, Window? owner)
    {
        _vm = viewModel;
        _main = main;
        _owner = owner;

        Title = "SonarPing — Scan for hosts";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Title = Title;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 740));

        ExtendsContentIntoTitleBar = true;
        _titleBar = new TitleBar
        {
            Title = "SonarPing — Scan for hosts"
        };
        ApplyWindowIcon();
        SetTitleBar(_titleBar);

        _adapterCombo = new ComboBox
        {
            Header = "Adapter",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            DisplayMemberPath = nameof(NetworkAdapterInfo.DisplayLabel),
            MinWidth = 280,
            MinHeight = 32,
            FontSize = 14
        };
        _subnetBox = new TextBox
        {
            Header = "Subnet / host",
            PlaceholderText = "192.168.1.0/24",
            VerticalAlignment = VerticalAlignment.Bottom,
            MinHeight = 32,
            FontSize = 14
        };
        _startStopButton = new Button
        {
            Content = "Start Scan",
            MinWidth = 120,
            MinHeight = 32,
            Height = 32,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Bottom,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        _statusStrip = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        _footerHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        _headerGrid = CreateRowGrid();
        _resultsPanel = new StackPanel { Spacing = 0 };
        _bodyScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _resultsPanel
        };

        var commandRow = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 8, 16, 0) };
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_adapterCombo, 0);
        Grid.SetColumn(_subnetBox, 1);
        Grid.SetColumn(_startStopButton, 2);
        commandRow.Children.Add(_adapterCombo);
        commandRow.Children.Add(_subnetBox);
        commandRow.Children.Add(_startStopButton);

        var statusStripBorder = new Border
        {
            Padding = new Thickness(16, 8, 16, 4),
            Child = _statusStrip
        };

        var gridInner = new Grid { MinWidth = IpColumnWidth + (ProbeColumnWidth * ScanColumnInfo.All.Count) };
        gridInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        gridInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_headerGrid, 0);
        Grid.SetRow(_bodyScroll, 1);
        gridInner.Children.Add(_headerGrid);
        gridInner.Children.Add(_bodyScroll);

        _gridCard = new Border
        {
            Margin = new Thickness(16, 4, 16, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = gridInner
            }
        };

        var footer = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 0, 16, 16) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var closeButton = new Button
        {
            Content = "Close",
            MinWidth = 100,
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_footerHint, 0);
        Grid.SetColumn(closeButton, 1);
        footer.Children.Add(_footerHint);
        footer.Children.Add(closeButton);

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_titleBar, 0);
        Grid.SetRow(commandRow, 1);
        Grid.SetRow(statusStripBorder, 2);
        Grid.SetRow(_gridCard, 3);
        Grid.SetRow(footer, 4);
        _root.Children.Add(_titleBar);
        _root.Children.Add(commandRow);
        _root.Children.Add(statusStripBorder);
        _root.Children.Add(_gridCard);
        _root.Children.Add(footer);
        Content = _root;

        ApplyTheme(_main.AppTheme);
        _main.ThemeRequested += OnThemeRequested;
        _root.ActualThemeChanged += (_, _) => RefreshThemeChrome();
        Activated += OnActivated;

        _vm.ConfirmAsync = ShowConfirmAsync;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.Rows.CollectionChanged += (_, _) => RebuildResults();
        Closed += OnClosed;

        _adapterCombo.SelectionChanged += OnAdapterSelectionChanged;
        _subnetBox.TextChanged += OnSubnetTextChanged;
        _startStopButton.Click += async (_, _) => await _vm.ToggleScanCommand.ExecuteAsync(null);
        closeButton.Click += (_, _) =>
        {
            _vm.CancelIfNeeded();
            Close();
        };

        _buildingUi = true;
        _adapterCombo.ItemsSource = _vm.Adapters;
        if (_vm.SelectedAdapter is not null)
        {
            _adapterCombo.SelectedItem = _vm.SelectedAdapter;
        }

        _subnetBox.Text = _vm.SubnetText;
        _footerHint.Text = _vm.FooterHint;
        _buildingUi = false;

        ApplyStartStopChrome();
        RefreshStatusStrip();
        RefreshFooterChrome();
        BuildHeaderRow();
        RebuildResults();

        if (_owner is not null)
        {
            AttachOwner(_owner);
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        ApplyCaptionButtonColors();
        if (_owner is not null)
        {
            CenterOnOwner(_owner);
            Activated -= OnActivated;
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _vm.CancelIfNeeded();
        _main.ThemeRequested -= OnThemeRequested;
    }

    private void OnThemeRequested(object? sender, string theme) => ApplyTheme(theme);

    public void ApplyTheme(string theme)
    {
        _root.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        RefreshThemeChrome();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SubnetScanViewModel.ProgressText)
            or nameof(SubnetScanViewModel.StatusText)
            or nameof(SubnetScanViewModel.ModeText))
        {
            RefreshStatusStrip();
        }
        else if (e.PropertyName is nameof(SubnetScanViewModel.FooterHint))
        {
            _footerHint.Text = _vm.FooterHint;
        }
        else if (e.PropertyName is nameof(SubnetScanViewModel.StartStopLabel)
                 or nameof(SubnetScanViewModel.IsScanning))
        {
            ApplyStartStopChrome();
            _adapterCombo.IsEnabled = !_vm.IsScanning;
            _subnetBox.IsEnabled = !_vm.IsScanning;
            RebuildResults();
        }
        else if (e.PropertyName is nameof(SubnetScanViewModel.CanAddFromGrid))
        {
            RebuildResults();
        }
    }

    private void RefreshStatusStrip()
    {
        if (_vm.IsScanning || !string.IsNullOrWhiteSpace(_vm.ProgressText))
        {
            var strip = string.IsNullOrWhiteSpace(_vm.ProgressText) ? _vm.StatusText : _vm.ProgressText;
            if (!string.IsNullOrWhiteSpace(_vm.StatusText)
                && !_vm.IsScanning
                && !strip.Contains(_vm.StatusText, StringComparison.Ordinal))
            {
                strip = string.IsNullOrWhiteSpace(strip) ? _vm.StatusText : $"{strip}  ·  {_vm.StatusText}";
            }

            _statusStrip.Text = strip;
        }
        else
        {
            _statusStrip.Text = string.IsNullOrWhiteSpace(_vm.ModeText)
                ? _vm.StatusText
                : $"{_vm.StatusText}  ·  {_vm.ModeText}";
        }
    }

    private void RefreshThemeChrome()
    {
        _gridCard.Background = ThemeBrush(
            "CardBackgroundFillColorDefaultBrush",
            IsDarkTheme() ? Color.FromArgb(13, 255, 255, 255) : Color.FromArgb(179, 255, 255, 255));
        _gridCard.BorderBrush = ThemeBrush(
            "CardStrokeColorDefaultBrush",
            IsDarkTheme() ? Color.FromArgb(25, 255, 255, 255) : Color.FromArgb(15, 0, 0, 0));
        RefreshFooterChrome();
        BuildHeaderRow();
        RebuildResults();
        ApplyCaptionButtonColors();
    }

    private void RefreshFooterChrome()
    {
        _footerHint.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 96, 96, 96));
        _statusStrip.Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 96, 96, 96));
    }

    private void ApplyStartStopChrome()
    {
        _startStopButton.Content = _vm.StartStopLabel;
        _startStopButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
    }

    private void BuildHeaderRow()
    {
        _headerGrid.Children.Clear();
        _headerGrid.Background = ThemeBrush(
            "CardBackgroundFillColorSecondaryBrush",
            IsDarkTheme() ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
        _headerGrid.BorderBrush = ThemeBrush(
            "DividerStrokeColorDefaultBrush",
            IsDarkTheme() ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0));
        _headerGrid.BorderThickness = new Thickness(0, 0, 0, 1);
        AddHeaderCell(_headerGrid, 0, "IP");
        var col = 1;
        foreach (var kind in _vm.Columns)
        {
            AddHeaderCell(_headerGrid, col++, ScanColumnInfo.Header(kind));
        }
    }

    private void RebuildResults()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _resultsPanel.Children.Clear();
            var index = 0;
            foreach (var row in _vm.Rows)
            {
                _resultsPanel.Children.Add(CreateDataRow(row, index++));
            }
        });
    }

    private Grid CreateDataRow(ScanHostRowViewModel row, int index)
    {
        var grid = CreateRowGrid();
        grid.Background = index % 2 == 1
            ? ThemeBrush(
                "SubtleFillColorTertiaryBrush",
                IsDarkTheme() ? Color.FromArgb(12, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        if (row.IsKnownHost)
        {
            grid.Background = ThemeBrush(
                "SubtleFillColorSecondaryBrush",
                IsDarkTheme() ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));
        }

        var ipPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 4, 0)
        };
        var star = new TextBlock
        {
            Text = "★",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush", IdleBrush.Color),
            Visibility = row.IsKnownHost ? Visibility.Visible : Visibility.Collapsed
        };
        var ipBlock = new TextBlock
        {
            Text = row.AddressText,
            FontFamily = new FontFamily(MonoFont),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrush(
                "TextFillColorPrimaryBrush",
                IsDarkTheme() ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0)),
            RenderTransform = new TranslateTransform { Y = 1 }
        };
        ipPanel.Children.Add(star);
        ipPanel.Children.Add(ipBlock);
        Grid.SetColumn(ipPanel, 0);
        grid.Children.Add(ipPanel);

        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ScanHostRowViewModel.IsKnownHost))
            {
                star.Visibility = row.IsKnownHost ? Visibility.Visible : Visibility.Collapsed;
            }
        };

        var col = 1;
        foreach (var kind in _vm.Columns)
        {
            var cellVm = row.Cell(kind);
            var cell = CreateResultCell(row, kind, cellVm);
            Grid.SetColumn(cell, col++);
            grid.Children.Add(cell);
        }

        return grid;
    }

    private FrameworkElement CreateResultCell(ScanHostRowViewModel row, ScanColumnKind kind, ScanCellViewModel cellVm)
    {
        var hover = new ScanHoverCell
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(2, 2, 2, 2)
        };
        ToolTipService.SetPlacement(hover, PlacementMode.Bottom);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = SuccessBrush
        };
        var rtt = new TextBlock
        {
            FontFamily = new FontFamily(MonoFont),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = SuccessBrush,
            RenderTransform = new TranslateTransform { Y = 1 }
        };
        var dash = new TextBlock
        {
            Text = "—",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrush("TextFillColorTertiaryBrush", IdleBrush.Color)
        };
        content.Children.Add(dot);
        content.Children.Add(rtt);
        var inner = new Border
        {
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(4),
            Child = new Grid()
        };
        ((Grid)inner.Child).Children.Add(content);
        ((Grid)inner.Child).Children.Add(dash);
        hover.Children.Add(inner);

        void Sync()
        {
            var clickable = _vm.CanAddFromGrid && !_vm.IsScanning && cellVm.Success;
            hover.IsHitTestVisible = true;
            hover.CanHighlight = clickable;
            ToolTipService.SetToolTip(
                hover,
                clickable
                    ? $"Click to add {row.AddressText} as {ScanColumnInfo.Header(kind)}"
                    : null);
            if (!clickable)
            {
                hover.ClearHighlight();
            }

            if (cellVm.Success)
            {
                content.Visibility = Visibility.Visible;
                dash.Visibility = Visibility.Collapsed;
                rtt.Text = cellVm.Display;
            }
            else
            {
                content.Visibility = Visibility.Collapsed;
                dash.Visibility = Visibility.Visible;
            }
        }

        Sync();
        cellVm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Sync);
        hover.Tapped += async (_, _) =>
        {
            if (!_vm.CanAddFromGrid || _vm.IsScanning || !cellVm.Success)
            {
                return;
            }

            await _vm.AddFromCellAsync(row, kind);
        };

        return hover;
    }

    private static Grid CreateRowGrid()
    {
        var grid = new Grid { MinHeight = 32, Padding = new Thickness(4, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IpColumnWidth) });
        for (var i = 0; i < ScanColumnInfo.All.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ProbeColumnWidth) });
        }

        return grid;
    }

    private void AddHeaderCell(Grid grid, int column, string text)
    {
        var tb = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 40,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush", IdleBrush.Color),
            Padding = new Thickness(column == 0 ? 8 : 4, 8, 4, 8),
            HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center
        };
        Grid.SetColumn(tb, column);
        grid.Children.Add(tb);
    }

    private void OnAdapterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingUi)
        {
            return;
        }

        if (_adapterCombo.SelectedItem is NetworkAdapterInfo adapter)
        {
            _vm.SelectedAdapter = adapter;
            _buildingUi = true;
            _subnetBox.Text = _vm.SubnetText;
            _buildingUi = false;
            RefreshStatusStrip();
        }
    }

    private void OnSubnetTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_buildingUi)
        {
            return;
        }

        _vm.SubnetText = _subnetBox.Text ?? string.Empty;
        RefreshStatusStrip();
    }

    private async Task<bool> ShowConfirmAsync(string message, string title)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private bool IsDarkTheme()
    {
        if (_root.RequestedTheme == ElementTheme.Dark)
        {
            return true;
        }

        if (_root.RequestedTheme == ElementTheme.Light)
        {
            return false;
        }

        if (_root.ActualTheme == ElementTheme.Dark)
        {
            return true;
        }

        if (_root.ActualTheme == ElementTheme.Light)
        {
            return false;
        }

        return Application.Current.RequestedTheme == ApplicationTheme.Dark;
    }

    private Brush ThemeBrush(string key, Color fallback)
    {
        if (IsDarkTheme())
        {
            if (TryGetThemeBrush(Application.Current.Resources, "Dark", key, out var darkBrush))
            {
                return darkBrush;
            }
        }
        else if (TryGetThemeBrush(Application.Current.Resources, "Light", key, out var lightBrush)
                 || TryGetThemeBrush(Application.Current.Resources, "Default", key, out lightBrush))
        {
            return lightBrush;
        }

        return new SolidColorBrush(fallback);
    }

    private static bool TryGetThemeBrush(ResourceDictionary dictionary, string themeName, string key, out Brush brush)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(themeName, out var themeObj)
            && themeObj is ResourceDictionary themeDict
            && TryGetBrushFromDictionary(themeDict, key, out brush))
        {
            return true;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (TryGetThemeBrush(merged, themeName, key, out brush))
            {
                return true;
            }
        }

        brush = null!;
        return false;
    }

    private static bool TryGetBrushFromDictionary(ResourceDictionary dictionary, string key, out Brush brush)
    {
        if (dictionary.TryGetValue(key, out var value) && value is Brush directBrush)
        {
            brush = directBrush;
            return true;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (TryGetBrushFromDictionary(merged, key, out brush))
            {
                return true;
            }
        }

        brush = null!;
        return false;
    }

    private void AttachOwner(Window owner)
    {
        var ownerHwnd = WindowNative.GetWindowHandle(owner);
        var hwnd = WindowNative.GetWindowHandle(this);
        SetWindowLongPtr(hwnd, GwlpHwndParent, ownerHwnd);
    }

    private void CenterOnOwner(Window owner)
    {
        var ownerPos = owner.AppWindow.Position;
        var ownerSize = owner.AppWindow.Size;
        var size = AppWindow.Size;
        var x = ownerPos.X + Math.Max(0, (ownerSize.Width - size.Width) / 2);
        var y = ownerPos.Y + Math.Max(0, (ownerSize.Height - size.Height) / 2);
        AppWindow.Move(new Windows.Graphics.PointInt32(x, y));
    }

    private void ApplyCaptionButtonColors()
    {
        var titleBar = AppWindow.TitleBar;
        if (!ExtendsContentIntoTitleBar)
        {
            return;
        }

        var isDark = IsDarkTheme();
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        if (isDark)
        {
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

    private void ApplyWindowIcon()
    {
        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (System.IO.File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
            _titleBar.IconSource = new ImageIconSource
            {
                ImageSource = new BitmapImage(new Uri(iconPath))
            };
        }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
}

internal sealed class ScanHoverCell : Grid
{
    private static readonly SolidColorBrush HoverBrushLight = new(Color.FromArgb(36, 0, 0, 0));
    private static readonly SolidColorBrush HoverBrushDark = new(Color.FromArgb(36, 255, 255, 255));
    private bool _hovering;

    public bool CanHighlight { get; set; }

    public ScanHoverCell()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerCanceled += OnPointerExited;
    }

    public void ClearHighlight()
    {
        _hovering = false;
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!CanHighlight)
        {
            return;
        }

        _hovering = true;
        Background = ActualTheme == ElementTheme.Dark ? HoverBrushDark : HoverBrushLight;
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_hovering && !CanHighlight)
        {
            return;
        }

        ClearHighlight();
    }
}
