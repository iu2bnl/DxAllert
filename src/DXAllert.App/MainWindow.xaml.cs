using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using DXAllert.App.ViewModels;
using DXAllert.Core;
using DXAllert.Data;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DXAllert.App;

public partial class MainWindow : Window
{
    private const string MapHost = "dxallert.map";
    private readonly MainViewModel _vm;
    private bool _mapStarted;
    private bool _mapReady;

    /// <summary>Minimappa a destra di una scheda: mostra il QTH, la DXpedition selezionata e il percorso corto.</summary>
    private sealed class MiniMap
    {
        public MiniMap(WebView2 view, string dataDir, Func<MiniTarget?> current)
        {
            View = view;
            DataDir = dataDir;
            Current = current;
        }

        public WebView2 View { get; }
        public string DataDir { get; }
        public Func<MiniTarget?> Current { get; }
        public bool Started { get; set; }
        public bool Ready { get; set; }
    }

    private sealed record MiniTarget(double Lat, double Lon, string Call, string Entity);

    private readonly MiniMap[] _miniMaps;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        RestorePlacement();
        _vm = vm;
        DataContext = vm;
        vm.MapDataChanged += json => { if (_mapReady) _ = RunMapScript($"dxUpdate({json})"); };
        vm.QrzPasswordSaved += () => QrzPassword.Clear();
        vm.CountyDataChanged += () => Dispatcher.BeginInvoke(() => { PushCounties(); PushRegions(); });
        vm.ThemeChanged += dark =>
        {
            DarkTitleBar(dark);
            PushCounties();
            PushRegions();
            foreach (var m in _miniMaps!.Where(m => m.Ready)) SendHome(m);
        };
        SourceInitialized += (_, _) => DarkTitleBar(vm.Settings.DarkTheme);
        Tabs.SelectedItem = vm.NeedsSetup ? SettingsTab : OnAirTab;
        SyncMenu();

        _miniMaps = new[]
        {
            new MiniMap(ActiveMiniMap, "WebView2MiniActive", () => Target(_vm.SelectedActive)),
            new MiniMap(SpotMiniMap, "WebView2MiniSpot", () => _vm.SelectedSpot is { EntityLat: { } lat, EntityLon: { } lon } s
                ? new MiniTarget(lat, lon, s.DxCall, s.Entity) : null),
        };
        vm.PropertyChanged += (_, args) =>
        {
            var view = args.PropertyName switch
            {
                nameof(MainViewModel.SelectedActive) => ActiveMiniMap,
                nameof(MainViewModel.SelectedSpot) => SpotMiniMap,
                _ => null,
            };
            if (view is not null) ShowOnMini(_miniMaps.First(m => m.View == view));
        };
        vm.HomeChanged += () =>
        {
            foreach (var m in _miniMaps.Where(m => m.Ready)) { SendHome(m); ShowOnMini(m); }
        };
    }

    // ---------------------------------------------------------------- menu a sinistra

    private IEnumerable<System.Windows.Controls.Expander> MenuGroups => NavGroups.Children.OfType<System.Windows.Controls.Expander>();

    private static IEnumerable<System.Windows.Controls.RadioButton> MenuItems(System.Windows.Controls.Expander group) =>
        ((System.Windows.Controls.Panel)group.Content).Children.OfType<System.Windows.Controls.RadioButton>();

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && FindName(name) is System.Windows.Controls.TabItem tab) Tabs.SelectedItem = tab;
    }

    private void Tabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Anche le tabelle e gli elenchi dentro le schede fanno arrivare qui questo evento.
        if (ReferenceEquals(e.OriginalSource, Tabs)) SyncMenu();
    }

    /// <summary>Evidenzia nel menu la scheda aperta, anche quando la apre il programma (es. «Mostra sulla mappa»).</summary>
    private void SyncMenu()
    {
        if (Tabs.SelectedItem is not FrameworkElement tab) return;
        foreach (var group in MenuGroups)
            if (MenuItems(group).FirstOrDefault(i => (string)i.Tag == tab.Name) is { } item)
            {
                item.IsChecked = true;
                group.IsExpanded = true;
            }
    }

    private void NavSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var text = NavSearch.Text.Trim();
        foreach (var group in MenuGroups)
        {
            var any = false;
            foreach (var item in MenuItems(group))
            {
                var show = text.Length == 0 || (item.Content?.ToString() ?? "").Contains(text, StringComparison.CurrentCultureIgnoreCase);
                item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                any |= show;
            }
            group.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (text.Length > 0 && any) group.IsExpanded = true;
        }
    }

    private void NavSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) NavSearch.Clear();
        if (e.Key != Key.Enter) return;
        if (MenuGroups.SelectMany(MenuItems).FirstOrDefault(i => i.Visibility == Visibility.Visible) is not { } first) return;
        first.IsChecked = true;
        NavSearch.Clear();
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e) =>
        Sidebar.Visibility = Sidebar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = SettingsTab;

    private void OpenProject_Click(object sender, RoutedEventArgs e) =>
        MainViewModel.Shell($"https://github.com/{ReleaseParser.Owner}/{ReleaseParser.Repo}");

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Barra del titolo di Windows scura o chiara come il tema (dove Windows lo permette).</summary>
    private void DarkTitleBar(bool dark)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
    }

    private static MiniTarget? Target(DxRow? row) =>
        row?.Dx.Entity is { } e ? new MiniTarget(e.Latitude, e.Longitude, row.Callsign, row.Entity) : null;

    private void QrzPassword_Changed(object sender, RoutedEventArgs e) => _vm.EditQrzPassword = QrzPassword.Password;

    private async void ImportAdif_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Scegli il file ADIF del tuo log",
            Filter = "Log ADIF (*.adi;*.adif)|*.adi;*.adif|Tutti i file (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true) await _vm.ImportAdifAsync(dialog.FileName);
    }

    private void QrzCall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string call && call.Length > 0)
            MainViewModel.Shell($"https://www.qrz.com/db/{Uri.EscapeDataString(call)}");
    }

    private void HamQthCall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string call && call.Length > 0)
            MainViewModel.Shell($"https://www.hamqth.com/{Uri.EscapeDataString(call)}");
    }

    private void OpenContestRules_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ContestRow { HasUrl: true } row) MainViewModel.Shell(row.Url);
    }

    private void OpenQrz_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Qrz.HasCall) MainViewModel.Shell($"https://www.qrz.com/db/{Uri.EscapeDataString(_vm.Qrz.Call)}");
    }

    /// <summary>
    /// I file delle mappe (html, Leaflet, dati) sono serviti dal programma stesso: così funziona
    /// anche se la cartella d'installazione non è leggibile dal processo di WebView2.
    /// </summary>
    private static void ServeMapAssets(CoreWebView2 core)
    {
        var mapDir = Path.Combine(AppContext.BaseDirectory, "Assets", "map");
        core.AddWebResourceRequestedFilter($"https://{MapHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            var name = Path.GetFileName(new Uri(args.Request.Uri).AbsolutePath);
            var file = Path.Combine(mapDir, name);
            if (name.Length == 0 || !File.Exists(file))
            {
                args.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            var type = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".png" => "image/png",
                _ => "application/octet-stream",
            };
            args.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(File.ReadAllBytes(file)), 200, "OK", $"Content-Type: {type}");
        };
    }

    // ---------------------------------------------------------------- contee USA

    private bool _countyStarted, _countyReady;

    // Come le altre mappe, si inizializza la prima volta che la scheda viene aperta.
    private async void CountyMap_Loaded(object sender, RoutedEventArgs e)
    {
        if (_countyStarted) return;
        _countyStarted = true;
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, "WebView2Counties"));
            await CountyMap.EnsureCoreWebView2Async(env);
            var core = CountyMap.CoreWebView2;
            ServeMapAssets(core);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, args) => { args.Handled = true; MainViewModel.Shell(args.Uri); };
            core.NavigationStarting += (_, args) =>
            {
                if (new Uri(args.Uri).Host == MapHost) return;
                args.Cancel = true;
                MainViewModel.Shell(args.Uri);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) return;
                _countyReady = true;
                CountyMessage.Visibility = Visibility.Collapsed;
                PushCounties();
            };
            core.Navigate($"https://{MapHost}/counties.html");
        }
        catch (Exception ex)
        {
            Log.Error("Mappa delle contee non disponibile", ex);
            CountyMap.Visibility = Visibility.Collapsed;
            CountyMessage.Text = "La mappa non è disponibile: manca il componente Microsoft Edge WebView2 Runtime.";
        }
    }

    // ---------------------------------------------------------------- prefetture giapponesi e province cinesi

    private bool _japanStarted, _chinaStarted, _japanReady, _chinaReady, _italyStarted, _italyReady, _refsStarted, _refsReady;

    private void RefsMap_Loaded(object sender, RoutedEventArgs e)
    {
        if (_refsStarted) return;
        _refsStarted = true;
        StartRegionMap(RefsMap, RefsMessage, "WebView2Refs", "refs", () => _refsReady = true, "refs.html");
    }

    private void ItalyMap_Loaded(object sender, RoutedEventArgs e)
    {
        if (_italyStarted) return;
        _italyStarted = true;
        StartRegionMap(ItalyMap, ItalyMessage, "WebView2Italy", "it", () => _italyReady = true);
    }

    private void JapanMap_Loaded(object sender, RoutedEventArgs e)
    {
        if (_japanStarted) return;
        _japanStarted = true;
        StartRegionMap(JapanMap, JapanMessage, "WebView2Japan", "jp", () => _japanReady = true);
    }

    private void ChinaMap_Loaded(object sender, RoutedEventArgs e)
    {
        if (_chinaStarted) return;
        _chinaStarted = true;
        StartRegionMap(ChinaMap, ChinaMessage, "WebView2China", "cn", () => _chinaReady = true);
    }

    // Come la mappa delle contee: si inizializza la prima volta che la scheda viene aperta.
    private async void StartRegionMap(WebView2 view, System.Windows.Controls.TextBlock message, string profile, string set, Action ready,
        string page = "")
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, profile));
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            ServeMapAssets(core);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, args) => { args.Handled = true; MainViewModel.Shell(args.Uri); };
            core.NavigationStarting += (_, args) =>
            {
                if (new Uri(args.Uri).Host == MapHost) return;
                args.Cancel = true;
                MainViewModel.Shell(args.Uri);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) return;
                ready();
                message.Visibility = Visibility.Collapsed;
                PushRegions();
            };
            core.Navigate(page.Length > 0 ? $"https://{MapHost}/{page}" : $"https://{MapHost}/regions.html?set={set}");
        }
        catch (Exception ex)
        {
            Log.Error($"Mappa {set} non disponibile", ex);
            view.Visibility = Visibility.Collapsed;
            message.Text = "La mappa non è disponibile: manca il componente Microsoft Edge WebView2 Runtime.";
        }
    }

    private async void PushRegions()
    {
        try
        {
            if (_japanReady) await JapanMap.ExecuteScriptAsync($"regionUpdate({_vm.BuildRegionJson("jp")})");
            if (_chinaReady) await ChinaMap.ExecuteScriptAsync($"regionUpdate({_vm.BuildRegionJson("cn")})");
            if (_italyReady) await ItalyMap.ExecuteScriptAsync($"regionUpdate({_vm.BuildRegionJson("it")})");
            if (_refsReady) await RefsMap.ExecuteScriptAsync($"refsUpdate({_vm.BuildRefsJson()})");
        }
        catch (Exception ex) { Log.Warn($"Mappa prefetture/province: {ex.Message}"); }
    }

    // ---------------------------------------------------------------- dimensione e posizione della finestra

    private sealed record Placement(double Left, double Top, double Width, double Height, bool Maximized);
    private static string PlacementFile => Path.Combine(AppPaths.DataDir, "window.json");

    /// <summary>Riapre la finestra dove l'utente l'aveva lasciata; la prima volta, su uno schermo grande
    /// (almeno 1600×900 utili, es. 1920×1080), la apre a schermo intero.</summary>
    private void RestorePlacement()
    {
        try
        {
            if (File.Exists(PlacementFile) && JsonSerializer.Deserialize<Placement>(File.ReadAllText(PlacementFile)) is { } p &&
                p.Width >= MinWidth && p.Height >= MinHeight &&
                p.Left + 100 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
                p.Top + 50 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight &&
                p.Left + p.Width > SystemParameters.VirtualScreenLeft + 100 && p.Top >= SystemParameters.VirtualScreenTop - 10)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                (Left, Top, Width, Height) = (p.Left, p.Top, p.Width, p.Height);
                if (p.Maximized) WindowState = WindowState.Maximized;
                return;
            }
        }
        catch (Exception ex) { Log.Warn($"Posizione della finestra non letta: {ex.Message}"); }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 40);
        Height = Math.Min(Height, area.Height - 40);
        if (area.Width >= 1600 && area.Height >= 900) WindowState = WindowState.Maximized;
    }

    /// <summary>Salva dimensione e posizione (quelle "normali" anche se la finestra è a schermo intero).</summary>
    public void SavePlacement()
    {
        try
        {
            var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (b.IsEmpty || b.Width < 100) return;
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(PlacementFile, JsonSerializer.Serialize(
                new Placement(b.Left, b.Top, b.Width, b.Height, WindowState == WindowState.Maximized)));
        }
        catch (Exception ex) { Log.Warn($"Posizione della finestra non salvata: {ex.Message}"); }
    }

    private async void PushCounties()
    {
        if (!_countyReady) return;
        try { await CountyMap.ExecuteScriptAsync($"countyUpdate({_vm.BuildCountyJson()})"); }
        catch (Exception ex) { Log.Warn($"Mappa contee: {ex.Message}"); }
    }

    // La mappa si inizializza la prima volta che la scheda viene aperta.
    private async void Map_Loaded(object sender, RoutedEventArgs e)
    {
        if (_mapStarted) return;
        _mapStarted = true;
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, "WebView2"));
            await Map.EnsureCoreWebView2Async(env);
            var core = Map.CoreWebView2;
            ServeMapAssets(core);

            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            // I link (es. crediti OpenStreetMap) si aprono nel browser predefinito.
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                MainViewModel.Shell(args.Uri);
            };
            core.NavigationStarting += (_, args) =>
            {
                if (new Uri(args.Uri).Host == MapHost) return;
                args.Cancel = true;
                MainViewModel.Shell(args.Uri);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) return;
                _mapReady = true;
                MapMessage.Visibility = Visibility.Collapsed;
                _ = RunMapScript($"dxUpdate({_vm.BuildMapJson()})");
            };
            core.Navigate($"https://{MapHost}/map.html");
        }
        catch (Exception ex)
        {
            Log.Error("Mappa non disponibile", ex);
            Map.Visibility = Visibility.Collapsed;
            MapMessage.Text = "La mappa non è disponibile: manca il componente Microsoft Edge WebView2 Runtime. " +
                              "Si scarica gratis da developer.microsoft.com/microsoft-edge/webview2 (Evergreen Bootstrapper).";
        }
    }

    // Ogni minimappa si inizializza la prima volta che la sua scheda viene aperta.
    private async void MiniMap_Loaded(object sender, RoutedEventArgs e)
    {
        var m = _miniMaps.First(x => x.View == sender);
        if (m.Started) return;
        m.Started = true;
        await InitMiniMapAsync(m);
    }

    private async Task InitMiniMapAsync(MiniMap m)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, m.DataDir));
            await m.View.EnsureCoreWebView2Async(env);
            var core = m.View.CoreWebView2;
            ServeMapAssets(core);

            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, args) => { args.Handled = true; };
            core.NavigationStarting += (_, args) =>
            {
                if (new Uri(args.Uri).Host != MapHost) args.Cancel = true;
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) return;
                m.Ready = true;
                SendHome(m);
                ShowOnMini(m);
            };
            core.Navigate($"https://{MapHost}/minimap.html");
        }
        catch (Exception ex) { Log.Warn($"Minimappa non disponibile: {ex.Message}"); }
    }

    private void SendHome(MiniMap m) => _ = RunMiniScript(m.View,
        $"setTheme({(_vm.Settings.DarkTheme ? "true" : "false")});setHome({_vm.HomeJson()})");

    private void ShowOnMini(MiniMap m)
    {
        if (!m.Ready) return;
        var t = m.Current();
        var script = t is null
            ? "clearDx()"
            : $"showDx({JsonSerializer.Serialize(new { lat = t.Lat, lon = t.Lon, call = t.Call, entity = t.Entity })})";
        _ = RunMiniScript(m.View, script);
    }

    private static async Task RunMiniScript(WebView2 miniMap, string script)
    {
        try { await miniMap.ExecuteScriptAsync(script); }
        catch (Exception ex) { Log.Warn($"Minimappa script: {ex.Message}"); }
    }

    private async Task RunMapScript(string script)
    {
        try { await Map.ExecuteScriptAsync(script); }
        catch (Exception ex) { Log.Warn($"Mappa: {ex.Message}"); }
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf((sender as FrameworkElement)?.DataContext) is { } row) MainViewModel.Shell(row.Url);
    }

    private void ShowOnMap_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf((sender as FrameworkElement)?.DataContext) is { } row) FocusOnMap(row);
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf((e.OriginalSource as FrameworkElement)?.DataContext) is { } row) FocusOnMap(row);
    }

    /// <summary>La DXpedition di una riga: direttamente, o quella a cui appartiene uno spot.</summary>
    private static DxRow? RowOf(object? item) => item switch
    {
        DxRow row => row,
        SpotRow spot => spot.Dx,
        _ => null,
    };

    private void DayList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is CalendarEntry entry) FocusOnMap(entry.Row);
    }

    private async void FocusOnMap(DxRow row)
    {
        Tabs.SelectedItem = MapTab;
        // Alla prima apertura la mappa deve ancora caricarsi.
        for (int i = 0; i < 50 && !_mapReady; i++) await Task.Delay(200);
        if (_mapReady) await RunMapScript($"dxFocus({JsonSerializer.Serialize(row.Callsign)})");
    }
}
