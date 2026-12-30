using System.Collections.ObjectModel;
using System.Diagnostics;
using FasCertManager.Core;
using FasCertManager.Protocol;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FasCertManager.App;

public sealed partial class MainWindow : Window
{
    private const int TrayOpen = 1, TrayRefresh = 2, TraySettings = 3, TrayExit = 4;

    private readonly AppPaths _paths = new();
    private readonly AppSettings _settings;
    private readonly ServerHistory _history;
    private readonly HistoryStore _ops;
    private readonly ObservableCollection<HistoryEntry> _opRows = new();
    private readonly HelperBackend _backend;
    private readonly FasController _fas;
    private readonly ObservableCollection<CertRow> _rows = new();
    private readonly string? _fasModuleArg;
    private readonly string? _serverArg;
    private readonly IntPtr _hwnd;
    private readonly TrayIcon _tray;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private CancellationTokenSource? _refreshCts;
    private bool _busy, _reallyExit, _started, _loadingSettings;
    private string? _releaseUrl;

    public static Version CurrentVersion => typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);

    public MainWindow(string[] args)
    {
        InitializeComponent();
        _serverArg = ArgValue(args, "--server");
        _fasModuleArg = ArgValue(args, "--fas-module");

        _settings = AppSettings.Load(_paths);
        _history = new ServerHistory(_paths);
        _ops = new HistoryStore(_paths);
        _backend = new HelperBackend(HelperBackend.DefaultHelperPath());
        _fas = new FasController(_backend);

        CertList.ItemsSource = _rows;
        HistoryList.ItemsSource = _opRows;
        Title = AppInfo.Name;
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);
        Root.ActualThemeChanged += (_, _) => UpdateCaptionButtons();

        _hwnd = WindowNative.GetWindowHandle(this);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "FasCertManager.ico");
        try { AppWindow.SetIcon(iconPath); } catch { }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 720));
        RestoreWindowState();
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        _sortColumn = _settings.SortColumn; _sortAscending = _settings.SortAscending;
        UpdateSortArrows();

        _tray = new TrayIcon(_hwnd, iconPath, AppInfo.Name);
        _tray.SetMenu(new[] {
            new TrayIcon.MenuItem(TrayOpen, "Open FAS Certificate Manager"), new TrayIcon.MenuItem(TrayRefresh, "Refresh"),
            new TrayIcon.MenuItem(TraySettings, "Settings"), new TrayIcon.MenuItem(0, ""), new TrayIcon.MenuItem(TrayExit, "Exit") });
        _tray.Open += () => DispatcherQueue.TryEnqueue(ShowWindow);
        _tray.MenuCommand += id => DispatcherQueue.TryEnqueue(() => OnTrayCommand(id));
        _tray.Show();

        ApplyTheme();
        LoadSettingsUi();
        Activated += OnFirstActivated;
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private FrameworkElement Root => (FrameworkElement)Content;

    // ------------------------------------------------------------------ startup
    private async void OnFirstActivated(object sender, WindowActivatedEventArgs e)
    {
        if (_started) return;
        _started = true;
        Activated -= OnFirstActivated;

        SetStatus("Loading the Citrix FAS module...", "", "#2563EB");
        SetBusy(true);
        bool ok = await _fas.InitializeAsync(_fasModuleArg);
        SetBusy(false);          // RefreshAsync below ignores calls while busy
        UpdateAdminBanner();

        if (!ok)
        {
            SetBusy(false);
            SetStatus("Citrix FAS module not available", "", "#DC2626");
            ServerText.Text = _fas.ResolveServer(_serverArg);
            UpdateCounts();
            await ShowMessageAsync("Citrix FAS module not found",
                $"{_fas.InitError}\n\nThe app looks in C:\\Program Files\\Citrix\\Federated Authentication Service first, then in its own folder (or a 'FasModule' folder next to it).",
                MsgKind.Error);
            return;
        }

        // default server: the one passed on the command line, else the first configured FAS server (never "localhost")
        SetStatus("Looking up FAS servers...", "\uE895", "#2563EB");
        SetBusy(true);
        var found = await _fas.DiscoverServersAsync();
        SetBusy(false);
        string server = !string.IsNullOrWhiteSpace(_serverArg) ? _serverArg!
            : found.Count > 0 ? found[0] : _fas.HostName;
        _fas.Connect(server);
        ServerText.Text = _fas.Current!.Address;
        await RefreshAsync();

        if (_settings.CheckUpdatesOnStart) _ = CheckForUpdateAsync(silent: true);
    }

    private void UpdateAdminBanner() => AdminBar.IsOpen = _fas.Init != null && !_fas.IsAdmin;

    // ------------------------------------------------------------------ refresh
    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_busy || _fas.Current == null) return;
        var console = _fas.Current;
        ClearChecks();                  // a refresh unticks everything
        _rows.Clear();
        SetBusy(true);
        SetStatus($"Contacting {console.Address}...", "", "#2563EB");
        UpdateCounts();
        _refreshCts = new CancellationTokenSource();
        try
        {
            await _fas.RefreshAsync(console, _refreshCts.Token);
            if (console.State == ConsoleState.Error)
            {
                SetStatus(FasController.FriendlyError(console.ErrorCode, console.Error, _fas.IsAdmin, console.Conn.HasCredentials), "", "#DC2626");
                StatusText.SetValue(ToolTipService.ToolTipProperty, console.Error);
                LogOps(HistoryEntry.ForRefresh(console.Address, 0, FasController.FriendlyError(console.ErrorCode, console.Error, _fas.IsAdmin, console.Conn.HasCredentials)));
            }
            else
            {
                StatusText.SetValue(ToolTipService.ToolTipProperty, null);
                ApplyFilter();
                string note = console.Rows.Count >= console.MaxRecords ? $" (limit of {console.MaxRecords} reached)" : "";
                SetStatus($"Loaded {console.Rows.Count} certificate(s) from {console.Address}{note}", "", "#059669");
                LogOps(HistoryEntry.ForRefresh(console.Address, console.Rows.Count, null));
            }
        }
        catch (OperationCanceledException) { SetStatus("Refresh cancelled", "", "#6B7280"); }
        finally { SetBusy(false); UpdateCounts(); }
    }

    private void ApplyFilter()
    {
        var all = _fas.Current?.Rows ?? new List<CertRow>();
        var shown = CertSort.Apply(all.Where(r => r.Matches(SearchBox.Text)), _sortColumn, _sortAscending);
        _rows.Clear();
        foreach (var r in shown) _rows.Add(r);
        UpdateCounts();
    }

    // ------------------------------------------------------------------ sorting (click a header: ascending, descending, off)
    private SortColumn _sortColumn = SortColumn.None;
    private bool _sortAscending = true;

    private void OnSortHeader(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !Enum.TryParse<SortColumn>(b.Tag as string, out var col)) return;
        if (_sortColumn != col) { _sortColumn = col; _sortAscending = true; }
        else if (_sortAscending) _sortAscending = false;
        else _sortColumn = SortColumn.None;
        _settings.SortColumn = _sortColumn; _settings.SortAscending = _sortAscending; _settings.Save(_paths);
        UpdateSortArrows();
        ApplyFilter();
    }

    private void UpdateSortArrows()
    {
        foreach (var (col, arrow) in new[] { (SortColumn.User, SortArrowUser), (SortColumn.Rule, SortArrowRule), (SortColumn.Definition, SortArrowDefinition),
                                              (SortColumn.SecurityContext, SortArrowSecurityContext), (SortColumn.Expiry, SortArrowExpiry), (SortColumn.Serial, SortArrowSerial) })
        {
            bool on = _sortColumn == col;
            arrow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            arrow.Glyph = _sortAscending ? "\uE70E" : "\uE70D";   // chevron up / down
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        ClearChecks();                  // searching unticks everything; sorting keeps the ticks
        ApplyFilter();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
        BtnRefresh.IsEnabled = !busy;
        BtnConnect.IsEnabled = !busy;
        BarExport.IsEnabled = BarDelete.IsEnabled = !busy;
    }

    private void UpdateCounts()
    {
        int total = _fas.Current?.Rows.Count ?? 0;
        CountText.Text = _rows.Count != total ? $"{_rows.Count} of {total} certificates" : $"{total} certificate(s)";
        EmptyState.Visibility = !_busy && _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = total > 0 ? "No certificates match your search" : "No certificates found";
        UpdateBar();
    }

    private void SetStatus(string text, string glyph, string colorHex)
    {
        StatusText.Text = text;
        StatusIcon.Glyph = glyph;
        var brush = new SolidColorBrush(ParseColor(colorHex));
        StatusIcon.Foreground = brush;
        StatusText.Foreground = text.Length > 0 && colorHex != "#6B7280" ? brush : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
    }

    private static Windows.UI.Color ParseColor(string hex)
        => Windows.UI.Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    // ------------------------------------------------------------------ connect
    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (_fas.KnownServers.Count == 0 && !_busy)
        {
            SetBusy(true);
            await _fas.DiscoverServersAsync();
            SetBusy(false);
        }
        var combo = new ComboBox { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 220, Header = "Server address (FQDN)" };
        foreach (var s in _history.Combined(_fas.KnownServers)) combo.Items.Add(s);
        string current = _fas.Current?.Address ?? "";
        // Text on an editable ComboBox is dropped if set before it is loaded, so set it once the dialog shows it.
        combo.Loaded += (_, _) =>
        {
            int idx = combo.Items.ToList().FindIndex(i => string.Equals(i as string, current, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) combo.SelectedIndex = idx;
            else if (current.Length > 0) combo.Text = current;
            else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        };
        var useCreds = new CheckBox { Content = "Use alternate credentials" };
        var user = new TextBox { Header = "User name", PlaceholderText = "DOMAIN\\user or user@domain", Visibility = Visibility.Collapsed };
        var pass = new PasswordBox { Header = "Password", Visibility = Visibility.Collapsed };
        var max = new NumberBox { Header = "Maximum records", Value = _fas.Current?.MaxRecords ?? 5000, Minimum = 1, Maximum = 100000, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        // the credential boxes only show while "Use alternate credentials" is ticked
        useCreds.Checked += (_, _) => { user.Visibility = pass.Visibility = Visibility.Visible; user.Focus(FocusState.Programmatic); };
        useCreds.Unchecked += (_, _) => { user.Visibility = pass.Visibility = Visibility.Collapsed; user.Text = ""; pass.Password = ""; };

        var panel = new StackPanel { Spacing = 12, MinWidth = 420 };
        string hint = _fas.KnownServers.Count > 0 ? "Pick a server from the list or type its name."
            : "No FAS servers were found automatically" + (string.IsNullOrEmpty(_fas.DiscoverError) ? "." : ": " + _fas.DiscoverError.TrimEnd().TrimEnd('.') + ".") + " Type the server name.";
        panel.Children.Add(new TextBlock { Text = hint, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(combo); panel.Children.Add(useCreds); panel.Children.Add(user); panel.Children.Add(pass); panel.Children.Add(max);
        panel.Children.Add(new TextBlock { Text = "Credentials are only kept in memory while the app runs and are never saved.", Opacity = 0.6, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextWrapping = TextWrapping.Wrap });

        var dlg = NewDialog("Connect to FAS server", panel, "Connect", "Cancel");
        if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;

        string name = (combo.Text ?? "").Trim();
        if (name.Length == 0) return;
        bool creds = useCreds.IsChecked == true && !string.IsNullOrWhiteSpace(user.Text);
        var console = _fas.Connect(name, creds ? user.Text.Trim() : null, creds ? pass.Password : null, (int)Math.Max(1, max.Value));
        _history.Add(console.Address);
        LogOps(HistoryEntry.ForConnect(console.Address, creds ? user.Text.Trim() : null));
        ServerText.Text = console.Address;
        await RefreshAsync();
    }

    // ------------------------------------------------------------------ check boxes and the bulk action bar
    // Ticking check boxes is separate from the list highlight: right-click (context menu) never ticks a box and never shows the bar.
    private List<CertRow> CheckedRows() => _rows.Where(r => r.Checked).ToList();

    private void ClearChecks()
    {
        CertChecks.SetAll(_fas.Current?.Rows ?? new List<CertRow>(), false);
        CertChecks.SetAll(_rows, false);
    }

    private void UpdateBar()
    {
        int n = CertChecks.Count(_rows);
        SelectionBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BarCount.Text = n.ToString();
        HeaderCheck.IsChecked = CertChecks.AllChecked(_rows);
        BarExport.IsEnabled = BarDelete.IsEnabled = !_busy;
    }

    private void OnRowCheck(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.DataContext is CertRow row) row.Checked = cb.IsChecked == true;
        UpdateBar();
    }

    private void OnHeaderCheck(object sender, RoutedEventArgs e)
    {
        CertChecks.SetAll(_rows, HeaderCheck.IsChecked == true);   // only the rows that are shown
        UpdateBar();
    }

    private void OnBarClear(object sender, RoutedEventArgs e) { ClearChecks(); UpdateBar(); }
    private async void OnBarExport(object sender, RoutedEventArgs e) { var rows = CheckedRows(); if (rows.Count > 0) await ExportAsync(rows); }
    private async void OnBarDelete(object sender, RoutedEventArgs e) { var rows = CheckedRows(); if (rows.Count > 0) await DeleteAsync(rows); }

    // ------------------------------------------------------------------ list: selection, context menu, keys
    private List<CertRow> Selected() => CertList.SelectedItems.OfType<CertRow>().ToList();

    /// <summary>Context menu icon in the same colour as the matching button in the bulk action bar (blue = view/export, red = delete).</summary>
    private static FontIcon MenuIcon(string glyph, string colorHex) => new() { Glyph = glyph, Foreground = new SolidColorBrush(ParseColor(colorHex)) };

    private void OnListRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var row = (e.OriginalSource as FrameworkElement)?.DataContext as CertRow;
        if (row == null) return;
        if (!CertList.SelectedItems.Contains(row)) { CertList.SelectedItems.Clear(); CertList.SelectedItems.Add(row); }

        var flyout = new MenuFlyout();
        var show = new MenuFlyoutItem { Text = "Show certificate", Icon = MenuIcon("", "#2563EB") };
        show.Click += async (_, _) => await ShowDetailsAsync(Selected().FirstOrDefault());
        var export = new MenuFlyoutItem { Text = "Export certificate...", Icon = MenuIcon("", "#2563EB") };
        export.Click += async (_, _) => await ExportAsync();
        var del = new MenuFlyoutItem { Text = "Delete", Icon = MenuIcon("", "#DC2626") };
        del.Click += async (_, _) => await DeleteAsync();
        flyout.Items.Add(show); flyout.Items.Add(export); flyout.Items.Add(new MenuFlyoutSeparator()); flyout.Items.Add(del);
        flyout.ShowAt((FrameworkElement)sender, e.GetPosition((UIElement)sender));
        e.Handled = true;
    }

    private async void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is CertRow row) await ShowDetailsAsync(row);
    }

    private async void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete) { e.Handled = true; await DeleteAsync(); }
        else if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await ShowDetailsAsync(Selected().FirstOrDefault()); }
    }

    // ------------------------------------------------------------------ show
    private async Task ShowDetailsAsync(CertRow? row)
    {
        if (row == null) return;
        try
        {
            var items = new List<(string Name, string Value)>();
            foreach (var p in row.Cert.Props) items.Add((p.Name, p.Value));
            if (items.Count == 0)
                foreach (var (n, v) in new[] { ("UserPrincipalName", row.Upn), ("Rule", row.Rule), ("CertificateDefinition", row.Definition), ("SecurityContext", row.SecurityContext), ("Expiry", row.Expiry), ("Serial", row.Serial) })
                    items.Add((n, v));
            if (row.Cert.HasBody)
            {
                items.Add(("--- X.509 ---", ""));
                items.Add(("Subject", row.Cert.Subject)); items.Add(("Issuer", row.Cert.Issuer));
                items.Add(("Valid from", row.Cert.ValidFrom)); items.Add(("Valid to", row.Cert.ValidTo));
                items.Add(("Serial number", row.Cert.Serial)); items.Add(("Thumbprint", row.Cert.Thumbprint));
                items.Add(("Signature alg.", row.Cert.SigAlg));
            }

            var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6, MinWidth = 640 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < items.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var n = new TextBlock { Text = items[i].Name, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, FontWeight = items[i].Value.Length == 0 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
                var v = new TextBlock { Text = items[i].Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                Grid.SetRow(n, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                grid.Children.Add(n); grid.Children.Add(v);
            }
            var scroll = new ScrollViewer { Content = grid, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var dlg = NewDialog(string.IsNullOrEmpty(row.Upn) ? "User certificate" : row.Upn, scroll, "Copy", "Close");
            dlg.Content = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = $"Rule: {row.Rule}    |    Server: {row.Server}", Opacity = 0.7 }, scroll } };
            if (await ShowDialogAsync(dlg) == ContentDialogResult.Primary)
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(string.Join("\r\n", items.Select(i => $"{i.Name}: {i.Value}")));
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                SetStatus("Certificate details copied to the clipboard", "", "#059669");
            }
        }
        catch (Exception ex) { await ShowMessageAsync("Show certificate", $"Could not show the certificate:\n\n{ex.Message}", MsgKind.Error); }
    }

    // ------------------------------------------------------------------ export
    private static string Describe(Exception ex)
        => !string.IsNullOrWhiteSpace(ex.Message) ? ex.Message : $"{ex.GetType().Name} (0x{ex.HResult:X8})";

    private async Task ExportAsync(IReadOnlyList<CertRow>? rows = null)
    {
        foreach (var row in rows ?? Selected())
        {
            try
            {
                string suggested = CertExport.SafeFileName(row.Upn, row.Serial);
                string? path = row.Cert.HasBody
                    ? NativeSaveDialog.Show(_hwnd, "Export certificate", suggested,
                        ("Base-64 encoded X.509", "cer"), ("DER encoded binary X.509", "der"))
                    : NativeSaveDialog.Show(_hwnd, "Export certificate", suggested, ("Text file", "txt"));
                if (path == null) continue;   // cancelled

                if (row.Cert.HasBody)
                {
                    byte[] der = Convert.FromBase64String(row.Cert.CertB64);
                    bool binary = string.Equals(Path.GetExtension(path), ".der", StringComparison.OrdinalIgnoreCase);   // .cer = Base-64 (default), .der = binary
                    CertExport.Write(path, der, base64: !binary);
                    SetStatus($"Exported certificate to {path}", "", "#059669");
                    LogOps(HistoryEntry.ForExport(row, path, null));
                }
                else
                {
                    File.WriteAllText(path, CertExport.PropsAsText(row.Cert.Props), System.Text.Encoding.UTF8);
                    await ShowMessageAsync("Export", "FAS did not return the certificate body for this entry, so its properties were exported as text instead.", MsgKind.Info);
                    SetStatus($"Exported properties to {path}", "", "#059669");
                    LogOps(HistoryEntry.ForExport(row, path, null));
                }
            }
            catch (Exception ex) { LogOps(HistoryEntry.ForExport(row, null, Describe(ex))); await ShowMessageAsync("Export failed", Describe(ex), MsgKind.Error); }
        }
    }

    // ------------------------------------------------------------------ delete (connected server + failover server)
    private async Task DeleteAsync(List<CertRow>? rows = null)
    {
        var sel = rows ?? Selected();
        if (sel.Count == 0 || _busy) return;

        SetBusy(true);
        SetStatus("Looking up failover servers...", "", "#2563EB");
        var failoverMap = new Dictionary<CertRow, List<string>>();
        string? lookupError = null;
        try
        {
            foreach (var row in sel)
            {
                var f = await _fas.GetFailoverServersAsync(row);
                failoverMap[row] = f.Servers;
                if (f.Error != null) lookupError = f.Error;
            }
        }
        finally { SetBusy(false); }

        var allFail = failoverMap.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string failText = allFail.Count > 0 ? string.Join(", ", allFail) : lookupError != null ? $"none found (lookup failed: {lookupError})" : "none found";

        string heading, who;
        if (sel.Count == 1) { heading = "Delete this certificate?"; who = sel[0].Upn; }
        else
        {
            heading = $"Delete {sel.Count} certificates?";
            who = string.Join(", ", sel.Take(5).Select(r => r.Upn)) + (sel.Count > 5 ? $", +{sel.Count - 5} more" : "");
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        panel.Children.Add(new TextBlock { Text = "The certificate and its private key are removed from FAS immediately. Users currently signed in with a virtual smart card may be affected, and a new certificate can be issued the next time the user logs on. The certificate is not revoked at the CA.", TextWrapping = TextWrapping.Wrap });
        var details = new Grid { ColumnSpacing = 16, RowSpacing = 4 };
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lines = new List<(string, string)> { (sel.Count == 1 ? "User" : "Users", who) };
        if (sel.Count == 1) lines.Add(("Rule", sel[0].Rule));
        lines.Add(("Server", _fas.Current?.Address ?? "")); lines.Add(("Failover server", failText));
        for (int i = 0; i < lines.Count; i++)
        {
            details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = lines[i].Item1, Opacity = 0.7 };
            var v = new TextBlock { Text = lines[i].Item2, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(l, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
            details.Children.Add(l); details.Children.Add(v);
        }
        panel.Children.Add(details);

        // bulk delete: the Delete button stays disabled until the number of certificates is typed
        TextBox? confirmBox = null;
        if (DeleteGuard.RequiresTypedConfirmation(sel.Count))
        {
            confirmBox = new TextBox { Header = $"You are about to delete {sel.Count} certificates. Type {sel.Count} to confirm.", PlaceholderText = sel.Count.ToString(), MaxLength = 6 };
            panel.Children.Add(confirmBox);
        }

        var dlg = NewDialog(heading, panel, "Delete", "Cancel");
        dlg.DefaultButton = ContentDialogButton.Close;
        if (confirmBox != null)
        {
            dlg.IsPrimaryButtonEnabled = false;
            confirmBox.TextChanged += (_, _) => dlg.IsPrimaryButtonEnabled = DeleteGuard.IsConfirmed(sel.Count, confirmBox.Text);
        }
        var red = new SolidColorBrush(ParseColor("#DC2626"));
        dlg.Resources["AccentButtonBackground"] = red;
        dlg.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(ParseColor("#B91C1C"));
        dlg.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(ParseColor("#991B1B"));
        if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;

        SetBusy(true);
        SetStatus("Deleting...", "", "#DC2626");
        DeleteOutcome outcome;
        try { outcome = await _fas.DeleteAsync(sel, failoverMap); }
        finally { SetBusy(false); }
        LogOps(HistoryEntry.ForDelete(outcome).ToArray());

        string summary = $"Deleted {outcome.Deleted} certificate(s)" + (outcome.DeletedOnFailover > 0 ? $" and {outcome.DeletedOnFailover} on failover server(s)" : "");
        if (outcome.Failures.Count > 0) await ShowMessageAsync("Delete", $"{summary}. Failed:\n\n" + string.Join("\n", outcome.Failures), MsgKind.Warning);
        else SetStatus(summary, "", "#059669");
        await RefreshAsync();
    }

    // ------------------------------------------------------------------ dialogs
    private enum MsgKind { Info, Warning, Error }

    private ContentDialog NewDialog(string title, object content, string primary, string? close)
    {
        var d = new ContentDialog
        {
            Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = close ?? "",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
        };
        return d;
    }

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dlg)
    {
        await _dialogGate.WaitAsync();      // WinUI allows only one open ContentDialog at a time
        try { dlg.XamlRoot = Root.XamlRoot; return await dlg.ShowAsync(); }
        finally { _dialogGate.Release(); }
    }

    private async Task ShowMessageAsync(string title, string message, MsgKind kind)
    {
        string glyph = kind switch { MsgKind.Error => "", MsgKind.Warning => "", _ => "" };
        string color = kind switch { MsgKind.Error => "#DC2626", MsgKind.Warning => "#D97706", _ => "#2563EB" };
        var body = new Grid { ColumnSpacing = 12, MinWidth = 420 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new FontIcon { Glyph = glyph, FontSize = 22, Foreground = new SolidColorBrush(ParseColor(color)), VerticalAlignment = VerticalAlignment.Top };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        Grid.SetColumn(text, 1);
        body.Children.Add(icon); body.Children.Add(text);
        var dlg = NewDialog(title, new ScrollViewer { Content = body, MaxHeight = 420 }, "OK", null);
        await ShowDialogAsync(dlg);
    }

    // ------------------------------------------------------------------ restart as administrator
    private void OnRestartAsAdmin(object sender, RoutedEventArgs e)
    {
        try
        {
            var args = new List<string>();
            if (_fas.Current != null) { args.Add("--server"); args.Add($"\"{_fas.Current.Address}\""); }
            if (!string.IsNullOrEmpty(_fasModuleArg)) { args.Add("--fas-module"); args.Add($"\"{_fasModuleArg}\""); }
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args)) { UseShellExecute = true, Verb = "runas" });
            ExitApp();
        }
        catch (System.ComponentModel.Win32Exception) { SetStatus("Administrator restart was cancelled", "", "#D97706"); }   // UAC declined
        catch (Exception ex) { SetStatus("Could not restart as administrator: " + ex.Message, "", "#DC2626"); }
    }

    // ------------------------------------------------------------------ tray + closing
    private void OnTrayCommand(int id)
    {
        switch (id)
        {
            case TrayOpen: ShowWindow(); break;
            case TrayRefresh: ShowWindow(); _ = RefreshAsync(); break;
            case TraySettings: ShowWindow(); OnOpenSettings(this, new RoutedEventArgs()); break;
            case TrayExit: ExitApp(); break;
        }
    }

    private void ShowWindow()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
        Activate();
    }

    // ------------------------------------------------------------------ remembered window position and size
    private Windows.Graphics.RectInt32 _normalBounds;

    private OverlappedPresenter? Presenter => AppWindow.Presenter as OverlappedPresenter;

    private void RestoreWindowState()
    {
        try
        {
            _normalBounds = new Windows.Graphics.RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            if (!_settings.HasWindowBounds) return;
            var areas = DisplayArea.FindAll();
            var work = new List<WinRect>();
            for (int i = 0; i < areas.Count; i++) { var w = areas[i].WorkArea; work.Add(new WinRect(w.X, w.Y, w.Width, w.Height)); }
            var r = WindowPlacement.Fit(new WinRect(_settings.WindowX, _settings.WindowY, _settings.WindowWidth, _settings.WindowHeight), work);
            _normalBounds = new Windows.Graphics.RectInt32(r.X, r.Y, r.Width, r.Height);
            AppWindow.MoveAndResize(_normalBounds);
            if (_settings.WindowMaximized) Presenter?.Maximize();
        }
        catch { /* keep the default size */ }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        // remember the normal (restored) bounds only; maximized/minimized windows report other numbers
        if ((args.DidPositionChange || args.DidSizeChange) && Presenter?.State == OverlappedPresenterState.Restored)
            _normalBounds = new Windows.Graphics.RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
    }

    private void SaveWindowState()
    {
        try
        {
            if (_normalBounds.Width <= 0 || _normalBounds.Height <= 0) return;
            _settings.HasWindowBounds = true;
            _settings.WindowX = _normalBounds.X; _settings.WindowY = _normalBounds.Y;
            _settings.WindowWidth = _normalBounds.Width; _settings.WindowHeight = _normalBounds.Height;
            _settings.WindowMaximized = Presenter?.State == OverlappedPresenterState.Maximized;
            _settings.Save(_paths);
        }
        catch { }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveWindowState();
        if (_settings.KeepRunningAfterClose && !_reallyExit)
        {
            args.Cancel = true;       // keep running: hide to the tray
            sender.Hide();
            return;
        }
        Cleanup();
    }

    private void ExitApp()
    {
        _reallyExit = true;
        SaveWindowState();
        Cleanup();
        Application.Current.Exit();
    }

    private bool _cleaned;
    private void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        try { _refreshCts?.Cancel(); } catch { }
        try { _tray.Dispose(); } catch { }
        try { _backend.DisposeAsync().AsTask().Wait(2000); } catch { }
    }

    // ------------------------------------------------------------------ theme
    private void ApplyTheme()
    {
        Root.RequestedTheme = _settings.Theme switch { ThemeMode.Light => ElementTheme.Light, ThemeMode.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        UpdateCaptionButtons();
    }

    /// <summary>Minimize/maximize/close buttons must match the app theme, not the Windows theme.</summary>
    private void UpdateCaptionButtons()
    {
        try
        {
            bool dark = Root.ActualTheme == ElementTheme.Dark;
            var tb = AppWindow.TitleBar;
            var fg = dark ? Colors.White : Colors.Black;
            var hover = dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(30, 0, 0, 0);
            var pressed = dark ? Windows.UI.Color.FromArgb(25, 255, 255, 255) : Windows.UI.Color.FromArgb(20, 0, 0, 0);
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = fg;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonPressedForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(255, 150, 150, 150) : Windows.UI.Color.FromArgb(255, 130, 130, 130);
            tb.ButtonHoverBackgroundColor = hover;
            tb.ButtonPressedBackgroundColor = pressed;
        }
        catch { }
    }

    // ------------------------------------------------------------------ settings view
    private void LoadSettingsUi()
    {
        _loadingSettings = true;
        AutoUpdateSwitch.IsOn = _settings.CheckUpdatesOnStart;
        KeepRunningSwitch.IsOn = _settings.KeepRunningAfterClose;
        RefreshSettingsText();
        ShowSettingsPage(SettingsPage.General);
        _loadingSettings = false;
    }

    private static string WhoAmI()
    {
        try { return System.Security.Principal.WindowsIdentity.GetCurrent().Name; } catch { return Environment.UserName; }
    }

    private string ThemeLabel => _settings.Theme switch { ThemeMode.Light => "Always light", ThemeMode.Dark => "Always dark", _ => "Follows Windows" };

    private void RefreshSettingsText()
    {
        string who = WhoAmI() + (_fas.IsAdmin ? "  -  running as administrator" : "  -  not running as administrator");
        SignedInText.Text = who;
        ThemeHint.Text = ThemeLabel;
        ThemeSystemBtn.IsChecked = _settings.Theme == ThemeMode.System;
        ThemeLightBtn.IsChecked = _settings.Theme == ThemeMode.Light;
        ThemeDarkBtn.IsChecked = _settings.Theme == ThemeMode.Dark;
        HistoryHint.Text = _history.Items.Count == 0 ? "No servers remembered" : $"{_history.Items.Count} server(s) remembered for the Connect drop-down";
        BtnClearHistory.IsEnabled = _history.Items.Count > 0;
        if (string.IsNullOrEmpty(UpdateText.Text)) UpdateText.Text = $"You are on version {CurrentVersion.ToString(3)}";

        AboutVersion.Text = $"Version {CurrentVersion.ToString(3)}";
        AboutVersion2.Text = CurrentVersion.ToString(3);
        var init = _fas.Init;
        AboutModule.Text = init == null ? "Not loaded"
            : init.Source == "bundled" ? $"{init.Version} (bundled DLLs: {init.DllPath})"
            : $"{init.Version} ({init.Source} install)";
        AboutServer.Text = _fas.Current?.Address ?? "(not connected)";
        AboutUser.Text = WhoAmI() + (_fas.IsAdmin ? " (administrator)" : "");
        AboutTheme.Text = ThemeLabel;
        AboutData.Text = _paths.DataDir;
    }

    private enum SettingsPage { General, History, About }

    public static Visibility VisWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void ShowSettingsPage(SettingsPage page)
    {
        PageGeneral.Visibility = page == SettingsPage.General ? Visibility.Visible : Visibility.Collapsed;
        PageHistory.Visibility = page == SettingsPage.History ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = page == SettingsPage.About ? Visibility.Visible : Visibility.Collapsed;
        var sel = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0x25, 0x63, 0xEB));
        var none = new SolidColorBrush(Colors.Transparent);
        NavGeneral.Background = page == SettingsPage.General ? sel : none;
        NavHistory.Background = page == SettingsPage.History ? sel : none;
        NavAbout.Background = page == SettingsPage.About ? sel : none;
        if (page == SettingsPage.History) LoadHistoryRows();
    }

    // history table: sort (click a header: ascending, descending, off = newest first) and "failed only"
    private HistoryColumn _hSort = HistoryColumn.None;
    private bool _hAsc = true;

    private void LoadHistoryRows()
    {
        var shown = HistorySort.Apply(_ops.Items, _hSort, _hAsc, BtnFailedOnly.IsChecked == true);
        _opRows.Clear();
        foreach (var e in shown) _opRows.Add(e);
        int total = _ops.Items.Count;
        HistoryEmpty.Visibility = _opRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmptyText.Text = total == 0 ? "No operations yet. Deletes, exports, refreshes and connections show up here." : "No failed operations. Everything succeeded.";
        HistoryCount.Text = _opRows.Count != total ? $"{_opRows.Count} of {total} operations" : $"{total} operation(s)";
        BtnClearOps.IsEnabled = total > 0;
        foreach (var (col, arrow) in new[] { (HistoryColumn.Operation, HSortOperation), (HistoryColumn.User, HSortUser), (HistoryColumn.Details, HSortDetails),
                                              (HistoryColumn.Server, HSortServer), (HistoryColumn.Status, HSortStatus), (HistoryColumn.Date, HSortDate) })
        {
            arrow.Visibility = _hSort == col ? Visibility.Visible : Visibility.Collapsed;
            arrow.Glyph = _hAsc ? "\uE70E" : "\uE70D";
        }
    }

    private void OnHistorySort(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !Enum.TryParse<HistoryColumn>(b.Tag as string, out var col)) return;
        if (_hSort != col) { _hSort = col; _hAsc = true; }
        else if (_hAsc) _hAsc = false;
        else _hSort = HistoryColumn.None;
        LoadHistoryRows();
    }

    private void OnFailedOnly(object sender, RoutedEventArgs e) => LoadHistoryRows();

    private void LogOps(params HistoryEntry[] entries)
    {
        try { _ops.AddRange(entries); if (PageHistory.Visibility == Visibility.Visible) LoadHistoryRows(); } catch { }
    }

    private async void OnClearOps(object sender, RoutedEventArgs e)
    {
        var dlg = NewDialog("Clear history?", new TextBlock { Text = "This removes the list of operations shown here. It does not change anything on the FAS servers.", TextWrapping = TextWrapping.Wrap, MinWidth = 380 }, "Clear history", "Cancel");
        dlg.DefaultButton = ContentDialogButton.Close;
        if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;
        _ops.Clear();
        LoadHistoryRows();
    }

    private void OnNavHistory(object sender, RoutedEventArgs e) => ShowSettingsPage(SettingsPage.History);

    /// <summary>Fit the page content to the visible width (left-aligned, max 900) so nothing runs off the right edge.</summary>
    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(320, Math.Min(900, e.NewSize.Width - 20));   // 20 = scrollbar room
        GeneralPanel.Width = w;
        AboutPanel.Width = w;
    }

    private void OnNavGeneral(object sender, RoutedEventArgs e) => ShowSettingsPage(SettingsPage.General);
    private void OnNavAbout(object sender, RoutedEventArgs e) { RefreshSettingsText(); ShowSettingsPage(SettingsPage.About); }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        RefreshSettingsText();
        ShowSettingsPage(SettingsPage.General);
        MainView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
    }

    private void OnCloseSettings(object sender, RoutedEventArgs e)
    {
        SettingsView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
    }

    private void OnThemeButton(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not ToggleButton btn) return;
        _settings.Theme = AppSettings.ThemeFromString(btn.Tag as string);
        _settings.Save(_paths);
        ApplyTheme();
        RefreshSettingsText();   // also re-syncs the three buttons so exactly one stays checked
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine, new[]
        {
            $"{AppInfo.Name} {CurrentVersion.ToString(3)}",
            "Citrix FAS API: " + AboutModule.Text,
            "Connected server: " + AboutServer.Text,
            "Running as: " + AboutUser.Text,
            "Theme: " + AboutTheme.Text,
            "Settings folder: " + AboutData.Text,
        });
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        SetStatus("Details copied to the clipboard", "", "#16A34A");
    }

    private void OnAutoUpdateToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.CheckUpdatesOnStart = AutoUpdateSwitch.IsOn;
        _settings.Save(_paths);
    }

    private void OnKeepRunningToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.KeepRunningAfterClose = KeepRunningSwitch.IsOn;
        _settings.Save(_paths);
    }

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        RefreshSettingsText();
    }

    private async void OnCreateShortcut(object sender, RoutedEventArgs e)
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppInfo.Name + ".lnk");
            Type t = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = Environment.ProcessPath;
            sc.WorkingDirectory = AppContext.BaseDirectory;
            sc.IconLocation = Path.Combine(AppContext.BaseDirectory, "Assets", "FasCertManager.ico");
            sc.Description = AppInfo.Name;
            sc.Save();
            await ShowMessageAsync("Desktop shortcut", "Shortcut created on your desktop.", MsgKind.Info);
        }
        catch (Exception ex) { await ShowMessageAsync("Desktop shortcut", "Could not create the shortcut: " + ex.Message, MsgKind.Error); }
    }

    // ------------------------------------------------------------------ updates
    private async void OnCheckUpdate(object sender, RoutedEventArgs e) => await CheckForUpdateAsync(silent: false);

    private async Task CheckForUpdateAsync(bool silent)
    {
        if (!AppInfo.IsUpdateRepoConfigured())
        {
            if (!silent) UpdateText.Text = "Update source is not configured. Set AppInfo.UpdateRepo (owner/repo) in the source and rebuild.";
            return;
        }
        if (!silent) { BtnCheckUpdate.IsEnabled = false; UpdateText.Text = "Checking..."; }
        try
        {
            var info = await new UpdateChecker().CheckAsync(AppInfo.UpdateRepo, CurrentVersion);
            _releaseUrl = info.Url;
            if (info.IsNewer)
            {
                UpdateText.Text = $"Version {info.Tag} is available (you have {CurrentVersion.ToString(3)}).";
                BtnOpenRelease.Visibility = Visibility.Visible;
                ToastText.Text = $"Version {info.Tag} is available. You are running {CurrentVersion.ToString(3)}.";
                if (silent) Toast.Visibility = Visibility.Visible;
            }
            else if (!silent) { UpdateText.Text = $"You are up to date (version {CurrentVersion.ToString(3)})."; BtnOpenRelease.Visibility = Visibility.Collapsed; }
        }
        catch (Exception ex) { if (!silent) UpdateText.Text = "Could not check for updates: " + ex.Message; }
        finally { BtnCheckUpdate.IsEnabled = true; }
    }

    private async void OnToastLink(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_releaseUrl)) await Windows.System.Launcher.LaunchUriAsync(new Uri(_releaseUrl));
        Toast.Visibility = Visibility.Collapsed;
    }

    private void OnToastClose(object sender, RoutedEventArgs e) => Toast.Visibility = Visibility.Collapsed;

    private async void OnLicenseLink(object sender, RoutedEventArgs e)
    {
        if (AppInfo.IsUpdateRepoConfigured())
            await Windows.System.Launcher.LaunchUriAsync(new Uri($"https://github.com/{AppInfo.UpdateRepo}/blob/main/LICENSE"));
    }
}
