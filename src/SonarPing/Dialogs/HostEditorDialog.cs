using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonarPing.Models;

namespace SonarPing.Dialogs;

/// <summary>
/// Fluent ContentDialog for adding a new host or editing Host Properties across all 6 probe types.
/// </summary>
public static class HostEditorDialog
{
    public static async Task<HostConfig?> ShowAsync(
        XamlRoot xamlRoot,
        AppSettings defaults,
        HostConfig? existing = null)
    {
        var isEdit = existing is not null;
        var model = existing?.Clone() ?? new HostConfig
        {
            Id = Guid.NewGuid(),
            Address = string.Empty,
            DisplayName = string.Empty,
            ProbeType = ProbeType.Icmp,
            IntervalSeconds = defaults.DefaultIntervalSeconds,
            TimeoutMs = defaults.DefaultTimeoutMs,
            WarningThresholdMs = defaults.DefaultWarningThresholdMs,
            IsEnabled = true,
            IsCharted = true
        };

        var probeCombo = new ComboBox
        {
            Header = "Probe type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                new ProbeOption(ProbeType.Icmp, "ICMP — Classic echo ping"),
                new ProbeOption(ProbeType.Tcp, "TCP — Port handshake RTT"),
                new ProbeOption(ProbeType.Dns, "DNS — Direct UDP lookup RTT"),
                new ProbeOption(ProbeType.Ntp, "NTP — SNTP time query RTT"),
                new ProbeOption(ProbeType.SnmpV2c, "SNMPv2c — UDP GET OID RTT"),
                new ProbeOption(ProbeType.Http, "HTTP/S — Web TTFB & status"),
                new ProbeOption(ProbeType.Grpc, "gRPC — Starlink Dishy PoP / Health Check"),
                new ProbeOption(ProbeType.Ssh, "SSH — TCP connect port 22"),
                new ProbeOption(ProbeType.Telnet, "Telnet — TCP connect port 23")
            },
            DisplayMemberPath = nameof(ProbeOption.Label)
        };
        probeCombo.SelectedItem = ((ProbeOption[])probeCombo.ItemsSource).First(o => o.Type == model.ProbeType);

        var addressBox = new TextBox
        {
            Header = "Host / IP address",
            PlaceholderText = "e.g. 8.8.8.8, router.local, or https://example.com",
            Text = model.Address
        };

        var displayNameBox = new TextBox
        {
            Header = "Display name (optional)",
            PlaceholderText = "Defaults to address",
            Text = string.Equals(model.DisplayName, model.Address, StringComparison.Ordinal) ? string.Empty : model.DisplayName
        };

        string? lastAutoDisplayName = null;
        MenuFlyout CreatePresetFlyout() => new()
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight
        };
        void AddPresetGroup(MenuFlyout flyout, params (string Label, string Address, string SuggestedName)[] items)
        {
            if (flyout.Items.Count > 0)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            foreach (var (label, address, suggestedName) in items)
            {
                var item = new MenuFlyoutItem { Text = label };
                item.Click += (_, _) =>
                {
                    addressBox.Text = address;
                    if (string.IsNullOrWhiteSpace(displayNameBox.Text)
                        || string.Equals(displayNameBox.Text.Trim(), lastAutoDisplayName, StringComparison.Ordinal))
                    {
                        displayNameBox.Text = suggestedName;
                        lastAutoDisplayName = suggestedName;
                    }
                };
                flyout.Items.Add(item);
            }
        }

        var dnsPresetFlyout = CreatePresetFlyout();
        AddPresetGroup(
            dnsPresetFlyout,
            ("Google — 8.8.8.8", "8.8.8.8", "Google DNS"),
            ("Google — 8.8.4.4", "8.8.4.4", "Google DNS (secondary)"));
        AddPresetGroup(
            dnsPresetFlyout,
            ("Cloudflare — 1.1.1.1", "1.1.1.1", "Cloudflare DNS"),
            ("Cloudflare — 1.0.0.1", "1.0.0.1", "Cloudflare DNS (secondary)"));
        AddPresetGroup(
            dnsPresetFlyout,
            ("Quad9 — 9.9.9.9", "9.9.9.9", "Quad9 DNS"),
            ("Quad9 — 149.112.112.112", "149.112.112.112", "Quad9 DNS (secondary)"));
        AddPresetGroup(
            dnsPresetFlyout,
            ("OpenDNS — 208.67.222.222", "208.67.222.222", "OpenDNS"),
            ("OpenDNS — 208.67.220.220", "208.67.220.220", "OpenDNS (secondary)"));

        var httpPresetFlyout = CreatePresetFlyout();
        AddPresetGroup(
            httpPresetFlyout,
            ("Google (Android) — connectivitycheck.gstatic.com", "https://connectivitycheck.gstatic.com/generate_204", "Google Connectivity"),
            ("Google — www.google.com/generate_204", "https://www.google.com/generate_204", "Google HTTP 204"),
            ("Cloudflare — cp.cloudflare.com/generate_204", "https://cp.cloudflare.com/generate_204", "Cloudflare HTTP 204"),
            ("Apple — captive.apple.com", "https://captive.apple.com/hotspot-detect.html", "Apple Captive Check"),
            ("Mozilla (Firefox) — detectportal.firefox.com", "https://detectportal.firefox.com/success.txt", "Firefox Detect Portal"));
        AddPresetGroup(
            httpPresetFlyout,
            ("Microsoft (Windows, HTTP) — msftconnecttest.com", "http://www.msftconnecttest.com/connecttest.txt", "Microsoft Connect Test"));

        var ntpPresetFlyout = CreatePresetFlyout();
        AddPresetGroup(
            ntpPresetFlyout,
            ("Cloudflare — time.cloudflare.com", "time.cloudflare.com", "Cloudflare NTP"),
            ("Google — time.google.com", "time.google.com", "Google NTP"),
            ("Microsoft — time.windows.com", "time.windows.com", "Windows NTP"),
            ("Apple — time.apple.com", "time.apple.com", "Apple NTP"),
            ("AWS — time.aws.com", "time.aws.com", "AWS NTP"),
            ("NIST — time.nist.gov", "time.nist.gov", "NIST NTP"));
        AddPresetGroup(
            ntpPresetFlyout,
            ("NTP Pool (Global) — pool.ntp.org", "pool.ntp.org", "NTP Pool"),
            ("NTP Pool (Australia) — au.pool.ntp.org", "au.pool.ntp.org", "NTP Pool AU"));

        var addressPresetButton = new DropDownButton
        {
            Content = "Presets",
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6, 0, 0, 0)
        };

        var addressRow = new Grid();
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(addressBox, 0);
        Grid.SetColumn(addressPresetButton, 1);
        addressRow.Children.Add(addressBox);
        addressRow.Children.Add(addressPresetButton);

        // Probe-specific controls
        var portBox = new NumberBox
        {
            Header = "Port",
            Minimum = 1,
            Maximum = 65535,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = model.Port ?? ProbeTypeInfo.GetDefaultPort(model.ProbeType) ?? 443
        };

        var dnsQueryBox = new TextBox
        {
            Header = "DNS query domain",
            PlaceholderText = "e.g. google.com",
            Text = string.IsNullOrWhiteSpace(model.QueryName) ? string.Empty : model.QueryName
        };

        var dnsRecordCombo = new ComboBox
        {
            Header = "Record type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "A", "AAAA" },
            SelectedItem = string.Equals(model.DnsRecordType, "AAAA", StringComparison.OrdinalIgnoreCase) ? "AAAA" : "A"
        };

        var snmpCommunityBox = new TextBox
        {
            Header = "SNMPv2c community",
            PlaceholderText = "public",
            Text = string.IsNullOrWhiteSpace(model.SnmpCommunity) ? "public" : model.SnmpCommunity
        };

        var snmpOidBox = new TextBox
        {
            Header = "SNMP OID",
            PlaceholderText = "1.3.6.1.2.1.1.3.0 (sysUpTime.0)",
            Text = string.IsNullOrWhiteSpace(model.SnmpOid) ? "1.3.6.1.2.1.1.3.0" : model.SnmpOid
        };

        var httpMethodCombo = new ComboBox
        {
            Header = "HTTP method",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "HEAD", "GET" },
            SelectedItem = string.Equals(model.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) ? "GET" : "HEAD"
        };

        var httpMinBox = new NumberBox
        {
            Header = "Min status",
            Minimum = 100,
            Maximum = 599,
            Value = model.HttpExpectedStatusMin ?? 200
        };

        var httpMaxBox = new NumberBox
        {
            Header = "Max status",
            Minimum = 100,
            Maximum = 599,
            Value = model.HttpExpectedStatusMax ?? 399
        };

        var httpIgnoreTlsCheck = new CheckBox
        {
            Content = "Ignore TLS certificate errors (self-signed internal devices)",
            IsChecked = model.HttpIgnoreTlsErrors == true
        };

        var grpcModeCombo = new ComboBox
        {
            Header = "gRPC mode",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                new GrpcModeOption("StarlinkDishyPop", "Starlink Dishy PoP"),
                new GrpcModeOption("HealthCheck", "gRPC Health Check (grpc.health.v1)")
            },
            DisplayMemberPath = nameof(GrpcModeOption.Label),
            SelectedIndex = string.Equals(model.GrpcMode, "HealthCheck", StringComparison.OrdinalIgnoreCase) ? 1 : 0
        };

        var grpcMethodBox = new TextBox
        {
            Header = "gRPC method path",
            PlaceholderText = "/SpaceX.API.Device.Device/Handle",
            Text = string.IsNullOrWhiteSpace(model.GrpcMethod) ? "/SpaceX.API.Device.Device/Handle" : model.GrpcMethod
        };

        var grpcServiceBox = new TextBox
        {
            Header = "Health check service name (optional)",
            PlaceholderText = "Leave blank for overall server health",
            Text = model.GrpcServiceName ?? string.Empty
        };

        var grpcUseTlsCheck = new CheckBox
        {
            Content = "Use TLS (HTTPS) — leave unchecked for plaintext HTTP/2 (h2c)",
            IsChecked = model.GrpcUseTls == true
        };

        var grpcIgnoreTlsCheck = new CheckBox
        {
            Content = "Ignore TLS certificate errors",
            IsChecked = model.GrpcIgnoreTlsErrors == true
        };

        var httpStatusRow = new Grid { ColumnSpacing = 10 };
        httpStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        httpStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(httpMinBox, 0);
        Grid.SetColumn(httpMaxBox, 1);
        httpStatusRow.Children.Add(httpMinBox);
        httpStatusRow.Children.Add(httpMaxBox);

        var probeSpecificPanel = new StackPanel { Spacing = 10 };
        probeSpecificPanel.Children.Add(portBox);
        probeSpecificPanel.Children.Add(dnsQueryBox);
        probeSpecificPanel.Children.Add(dnsRecordCombo);
        probeSpecificPanel.Children.Add(snmpCommunityBox);
        probeSpecificPanel.Children.Add(snmpOidBox);
        probeSpecificPanel.Children.Add(httpMethodCombo);
        probeSpecificPanel.Children.Add(httpStatusRow);
        probeSpecificPanel.Children.Add(httpIgnoreTlsCheck);
        probeSpecificPanel.Children.Add(grpcModeCombo);
        probeSpecificPanel.Children.Add(grpcMethodBox);
        probeSpecificPanel.Children.Add(grpcServiceBox);
        probeSpecificPanel.Children.Add(grpcUseTlsCheck);
        probeSpecificPanel.Children.Add(grpcIgnoreTlsCheck);

        // Timing & thresholds row
        var intervalBox = new NumberBox
        {
            Header = "Interval (s)",
            Minimum = 1,
            Maximum = 3600,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = model.IntervalSeconds
        };

        var timeoutBox = new NumberBox
        {
            Header = "Timeout (ms)",
            Minimum = 250,
            Maximum = 30000,
            SmallChange = 250,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = model.TimeoutMs
        };

        var warnBox = new NumberBox
        {
            Header = "Warn > (ms)",
            Minimum = 1,
            Maximum = 60000,
            SmallChange = 25,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Value = model.WarningThresholdMs
        };

        var timingRow = new Grid { ColumnSpacing = 10 };
        timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(intervalBox, 0);
        Grid.SetColumn(timeoutBox, 1);
        Grid.SetColumn(warnBox, 2);
        timingRow.Children.Add(intervalBox);
        timingRow.Children.Add(timeoutBox);
        timingRow.Children.Add(warnBox);

        var enabledCheck = new CheckBox { Content = "Enabled for monitoring", IsChecked = model.IsEnabled };
        var chartedCheck = new CheckBox { Content = "Show in chart stack", IsChecked = model.IsCharted };
        var showThresholdCheck = new CheckBox { Content = "Show threshold line on chart", IsChecked = model.ShowWarningThresholdLine };
        var flagsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        flagsRow.Children.Add(enabledCheck);
        flagsRow.Children.Add(chartedCheck);

        var errorText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            FontSize = 12,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 217, 48, 37))
        };

        void UpdateVisibility(bool resetDefaultPort)
        {
            var selectedType = ((ProbeOption)probeCombo.SelectedItem).Type;
            var needsPort = selectedType is ProbeType.Tcp or ProbeType.Ssh or ProbeType.Telnet
                or ProbeType.Dns or ProbeType.Ntp or ProbeType.SnmpV2c or ProbeType.Grpc;
            portBox.Visibility = needsPort ? Visibility.Visible : Visibility.Collapsed;
            if (resetDefaultPort && needsPort)
            {
                portBox.Value = ProbeTypeInfo.GetDefaultPort(selectedType) ?? 443;
            }

            dnsQueryBox.Visibility = selectedType == ProbeType.Dns ? Visibility.Visible : Visibility.Collapsed;
            dnsRecordCombo.Visibility = selectedType == ProbeType.Dns ? Visibility.Visible : Visibility.Collapsed;

            snmpCommunityBox.Visibility = selectedType == ProbeType.SnmpV2c ? Visibility.Visible : Visibility.Collapsed;
            snmpOidBox.Visibility = selectedType == ProbeType.SnmpV2c ? Visibility.Visible : Visibility.Collapsed;

            var isHttp = selectedType == ProbeType.Http;
            httpMethodCombo.Visibility = isHttp ? Visibility.Visible : Visibility.Collapsed;
            httpStatusRow.Visibility = isHttp ? Visibility.Visible : Visibility.Collapsed;
            httpIgnoreTlsCheck.Visibility = isHttp ? Visibility.Visible : Visibility.Collapsed;

            var isGrpc = selectedType == ProbeType.Grpc;
            var isGrpcHealth = isGrpc && ((GrpcModeOption)grpcModeCombo.SelectedItem).Mode == "HealthCheck";
            grpcModeCombo.Visibility = isGrpc ? Visibility.Visible : Visibility.Collapsed;
            grpcMethodBox.Visibility = isGrpc ? Visibility.Visible : Visibility.Collapsed;
            grpcServiceBox.Visibility = isGrpcHealth ? Visibility.Visible : Visibility.Collapsed;
            grpcUseTlsCheck.Visibility = isGrpc ? Visibility.Visible : Visibility.Collapsed;
            grpcIgnoreTlsCheck.Visibility = isGrpc && grpcUseTlsCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (resetDefaultPort && isGrpc && !isGrpcHealth && !isEdit && string.IsNullOrWhiteSpace(addressBox.Text))
            {
                addressBox.Text = "192.168.100.1";
                if (string.IsNullOrWhiteSpace(displayNameBox.Text))
                {
                    displayNameBox.Text = "Starlink Dishy PoP";
                }
            }

            if (selectedType == ProbeType.Dns)
            {
                addressPresetButton.Flyout = dnsPresetFlyout;
                addressPresetButton.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(addressPresetButton, "Pick a common public DNS server");
            }
            else if (isHttp)
            {
                addressPresetButton.Flyout = httpPresetFlyout;
                addressPresetButton.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(addressPresetButton, "Pick a common HTTP/S connectivity-check endpoint");
            }
            else if (selectedType == ProbeType.Ntp)
            {
                addressPresetButton.Flyout = ntpPresetFlyout;
                addressPresetButton.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(addressPresetButton, "Pick a common public NTP server");
            }
            else
            {
                addressPresetButton.Visibility = Visibility.Collapsed;
            }
            addressBox.Header = isHttp ? "Target URL" : "Host / IP address";
            addressBox.PlaceholderText = selectedType switch
            {
                ProbeType.Http => "https://example.com/health",
                ProbeType.Dns => "DNS server IP (e.g. 1.1.1.1)",
                ProbeType.Ntp => "NTP server (e.g. time.windows.com)",
                ProbeType.SnmpV2c => "Device IP (e.g. 192.168.1.1)",
                ProbeType.Grpc when isGrpcHealth => "gRPC server host or IP",
                ProbeType.Grpc => "Starlink Dishy PoP IP (default 192.168.100.1)",
                _ => "Hostname or IP (e.g. 8.8.8.8)"
            };
        }

        UpdateVisibility(resetDefaultPort: false);
        probeCombo.SelectionChanged += (_, _) => UpdateVisibility(resetDefaultPort: true);
        grpcModeCombo.SelectionChanged += (_, _) =>
        {
            var mode = ((GrpcModeOption)grpcModeCombo.SelectedItem).Mode;
            grpcMethodBox.Text = mode == "HealthCheck"
                ? "/grpc.health.v1.Health/Check"
                : "/SpaceX.API.Device.Device/Handle";
            UpdateVisibility(resetDefaultPort: false);
        };
        grpcUseTlsCheck.Checked += (_, _) => UpdateVisibility(resetDefaultPort: false);
        grpcUseTlsCheck.Unchecked += (_, _) => UpdateVisibility(resetDefaultPort: false);

        var rootPanel = new StackPanel
        {
            Spacing = 10,
            MinWidth = 420,
            Padding = new Thickness(0, 0, 16, 0)
        };
        rootPanel.Children.Add(probeCombo);
        rootPanel.Children.Add(addressRow);
        rootPanel.Children.Add(displayNameBox);
        rootPanel.Children.Add(probeSpecificPanel);
        rootPanel.Children.Add(timingRow);
        rootPanel.Children.Add(flagsRow);
        rootPanel.Children.Add(showThresholdCheck);
        rootPanel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = isEdit ? "Host Properties" : "Add Host",
            Content = new ScrollViewer
            {
                Content = rootPanel,
                MaxHeight = 520,
                Margin = new Thickness(0, 0, -16, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = isEdit ? "Save" : "Add Host",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(addressBox.Text))
            {
                args.Cancel = true;
                errorText.Text = "Please enter a hostname, IP address, or URL.";
                errorText.Visibility = Visibility.Visible;
                return;
            }

            errorText.Visibility = Visibility.Collapsed;
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var chosenType = ((ProbeOption)probeCombo.SelectedItem).Type;
        var addr = addressBox.Text.Trim();
        var display = string.IsNullOrWhiteSpace(displayNameBox.Text) ? addr : displayNameBox.Text.Trim();

        model.ProbeType = chosenType;
        model.Address = addr;
        model.DisplayName = display;
        model.Port = chosenType is ProbeType.Tcp or ProbeType.Ssh or ProbeType.Telnet
            or ProbeType.Dns or ProbeType.Ntp or ProbeType.SnmpV2c or ProbeType.Grpc
            ? (int)Math.Clamp(double.IsNaN(portBox.Value) ? (ProbeTypeInfo.GetDefaultPort(chosenType) ?? 443) : portBox.Value, 1, 65535)
            : null;
        model.QueryName = chosenType == ProbeType.Dns
            ? (string.IsNullOrWhiteSpace(dnsQueryBox.Text) ? "google.com" : dnsQueryBox.Text.Trim())
            : null;
        model.DnsRecordType = chosenType == ProbeType.Dns
            ? (dnsRecordCombo.SelectedItem as string ?? "A")
            : null;
        model.SnmpCommunity = chosenType == ProbeType.SnmpV2c
            ? (string.IsNullOrWhiteSpace(snmpCommunityBox.Text) ? "public" : snmpCommunityBox.Text.Trim())
            : null;
        model.SnmpOid = chosenType == ProbeType.SnmpV2c
            ? (string.IsNullOrWhiteSpace(snmpOidBox.Text) ? "1.3.6.1.2.1.1.3.0" : snmpOidBox.Text.Trim())
            : null;
        model.HttpMethod = chosenType == ProbeType.Http
            ? (httpMethodCombo.SelectedItem as string ?? "HEAD")
            : null;
        model.HttpExpectedStatusMin = chosenType == ProbeType.Http
            ? (int)Math.Clamp(double.IsNaN(httpMinBox.Value) ? 200 : httpMinBox.Value, 100, 599)
            : null;
        model.HttpExpectedStatusMax = chosenType == ProbeType.Http
            ? (int)Math.Clamp(double.IsNaN(httpMaxBox.Value) ? 399 : httpMaxBox.Value, 100, 599)
            : null;
        model.HttpIgnoreTlsErrors = chosenType == ProbeType.Http ? httpIgnoreTlsCheck.IsChecked == true : null;
        if (chosenType == ProbeType.Grpc)
        {
            model.GrpcMode = ((GrpcModeOption)grpcModeCombo.SelectedItem).Mode;
            model.GrpcMethod = string.IsNullOrWhiteSpace(grpcMethodBox.Text)
                ? (model.GrpcMode == "HealthCheck" ? "/grpc.health.v1.Health/Check" : "/SpaceX.API.Device.Device/Handle")
                : grpcMethodBox.Text.Trim();
            model.GrpcServiceName = string.IsNullOrWhiteSpace(grpcServiceBox.Text) ? null : grpcServiceBox.Text.Trim();
            model.GrpcUseTls = grpcUseTlsCheck.IsChecked == true;
            model.GrpcIgnoreTlsErrors = model.GrpcUseTls == true && grpcIgnoreTlsCheck.IsChecked == true;
        }
        else
        {
            model.GrpcMode = null;
            model.GrpcMethod = null;
            model.GrpcServiceName = null;
            model.GrpcUseTls = null;
            model.GrpcIgnoreTlsErrors = null;
        }

        model.NormalizeProbeSettings();
        model.IntervalSeconds = (int)Math.Clamp(double.IsNaN(intervalBox.Value) ? defaults.DefaultIntervalSeconds : intervalBox.Value, 1, 3600);
        model.TimeoutMs = (int)Math.Clamp(double.IsNaN(timeoutBox.Value) ? defaults.DefaultTimeoutMs : timeoutBox.Value, 250, 30000);
        model.WarningThresholdMs = (int)Math.Clamp(double.IsNaN(warnBox.Value) ? defaults.DefaultWarningThresholdMs : warnBox.Value, 1, 60000);
        model.ShowWarningThresholdLine = showThresholdCheck.IsChecked == true;
        model.IsEnabled = enabledCheck.IsChecked == true;
        model.IsCharted = chartedCheck.IsChecked == true;

        return model;
    }

    private sealed record ProbeOption(ProbeType Type, string Label);
    private sealed record GrpcModeOption(string Mode, string Label);
}
