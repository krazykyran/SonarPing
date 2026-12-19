using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SonarPing.Services.Network;
using SonarPing.ViewModels;
using Windows.UI;

namespace SonarPing.Views;

public sealed class SubnetScanWindow : Window
{
    private readonly SubnetScanViewModel _vm;
    private readonly Grid _root;
    private readonly ComboBox _adapterCombo;
    private readonly TextBox _subnetBox;
    private readonly Button _startStopButton;
    private readonly TextBlock _progressText;
    private readonly TextBlock _modeText;
    private readonly TextBlock _statusText;
    private readonly TextBlock _footerHint;
    private readonly StackPanel _resultsPanel;
    private bool _buildingUi;

    public SubnetScanWindow(SubnetScanViewModel viewModel)
    {
        _vm = viewModel;
        Title = "Scan for hosts";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 720));

        _adapterCombo = new ComboBox
        {
            Header = "Adapter",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = nameof(NetworkAdapterInfo.DisplayLabel)
        };
        _subnetBox = new TextBox
        {
            Header = "Subnet / host",
            PlaceholderText = "192.168.1.0/24"
        };
        _startStopButton = new Button
        {
            Content = "Start Scan",
            MinWidth = 120
        };
        _progressText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        _modeText = new TextBlock { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
        _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _footerHint = new TextBlock { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
        _resultsPanel = new StackPanel { Spacing = 0, MinWidth = 980 };

        var topFields = new Grid { ColumnSpacing = 12 };
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_adapterCombo, 0);
        Grid.SetColumn(_subnetBox, 1);
        topFields.Children.Add(_adapterCombo);
        topFields.Children.Add(_subnetBox);

        var controls = new Grid { ColumnSpacing = 12 };
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var progressStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        progressStack.Children.Add(_progressText);
        progressStack.Children.Add(_modeText);
        Grid.SetColumn(_startStopButton, 0);
        Grid.SetColumn(progressStack, 1);
        controls.Children.Add(_startStopButton);
        controls.Children.Add(progressStack);

        var resultsBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _resultsPanel
            }
        };

        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var footerText = new StackPanel { Spacing = 2 };
        footerText.Children.Add(_statusText);
        footerText.Children.Add(_footerHint);
        var closeButton = new Button { Content = "Close", MinWidth = 100, VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(footerText, 0);
        Grid.SetColumn(closeButton, 1);
        footer.Children.Add(footerText);
        footer.Children.Add(closeButton);

        _root = new Grid { Padding = new Thickness(16), RowSpacing = 12 };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "Scan for hosts",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        };

        Grid.SetRow(title, 0);
        Grid.SetRow(topFields, 1);
        Grid.SetRow(controls, 2);
        Grid.SetRow(resultsBorder, 3);
        Grid.SetRow(footer, 4);
        _root.Children.Add(title);
        _root.Children.Add(topFields);
        _root.Children.Add(controls);
        _root.Children.Add(resultsBorder);
        _root.Children.Add(footer);
        Content = _root;

        _vm.ConfirmAsync = ShowConfirmAsync;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SubnetScanViewModel.ProgressText))
            {
                _progressText.Text = _vm.ProgressText;
            }
            else if (e.PropertyName is nameof(SubnetScanViewModel.StatusText))
            {
                _statusText.Text = _vm.StatusText;
            }
            else if (e.PropertyName is nameof(SubnetScanViewModel.ModeText))
            {
                _modeText.Text = _vm.ModeText;
            }
            else if (e.PropertyName is nameof(SubnetScanViewModel.FooterHint))
            {
                _footerHint.Text = _vm.FooterHint;
            }
            else if (e.PropertyName is nameof(SubnetScanViewModel.StartStopLabel))
            {
                _startStopButton.Content = _vm.StartStopLabel;
            }
            else if (e.PropertyName is nameof(SubnetScanViewModel.IsScanning))
            {
                _adapterCombo.IsEnabled = !_vm.IsScanning;
                _subnetBox.IsEnabled = !_vm.IsScanning;
            }
        };

        _vm.Rows.CollectionChanged += (_, _) => RebuildResults();
        Closed += (_, _) => _vm.CancelIfNeeded();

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
        _progressText.Text = _vm.ProgressText;
        _modeText.Text = _vm.ModeText;
        _statusText.Text = _vm.StatusText;
        _footerHint.Text = _vm.FooterHint;
        _buildingUi = false;

        RebuildResults();
    }

    private void RebuildResults()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _resultsPanel.Children.Clear();
            _resultsPanel.Children.Add(CreateHeaderRow());
            foreach (var row in _vm.Rows)
            {
                _resultsPanel.Children.Add(CreateDataRow(row));
            }
        });
    }

    private Grid CreateHeaderRow()
    {
        var grid = CreateRowGrid();
        AddCell(grid, 0, "IP", bold: true);
        var col = 1;
        foreach (var kind in _vm.Columns)
        {
            AddCell(grid, col++, ScanColumnInfo.Header(kind), bold: true);
        }

        return grid;
    }

    private Grid CreateDataRow(ScanHostRowViewModel row)
    {
        var grid = CreateRowGrid();
        var ipBlock = AddCell(grid, 0, string.IsNullOrEmpty(row.IpDisplay) ? row.AddressText : row.IpDisplay, bold: false);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ScanHostRowViewModel.IpDisplay))
            {
                ipBlock.Text = row.IpDisplay;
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
        var btn = new Button
        {
            Content = cellVm.Display,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 4, 2),
            FontSize = 12
        };

        void Sync()
        {
            btn.Content = cellVm.Display;
            btn.Foreground = cellVm.Success
                ? new SolidColorBrush(Color.FromArgb(255, 16, 124, 16))
                : new SolidColorBrush(Color.FromArgb(255, 128, 128, 128));
        }

        Sync();
        cellVm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Sync);
        btn.Click += async (_, _) =>
        {
            if (!_vm.CanAddFromGrid || !cellVm.Success)
            {
                return;
            }

            await _vm.AddFromCellAsync(row, kind);
        };

        return btn;
    }

    private static Grid CreateRowGrid()
    {
        var grid = new Grid { MinHeight = 32, Padding = new Thickness(4, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        for (var i = 0; i < ScanColumnInfo.All.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        }

        return grid;
    }

    private static TextBlock AddCell(Grid grid, int column, string text, bool bold)
    {
        var tb = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Padding = new Thickness(4, 0, 4, 0)
        };
        Grid.SetColumn(tb, column);
        grid.Children.Add(tb);
        return tb;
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
        }
    }

    private void OnSubnetTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_buildingUi)
        {
            return;
        }

        _vm.SubnetText = _subnetBox.Text ?? string.Empty;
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
}
