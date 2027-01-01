using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Companion;

namespace TuanTimer;

internal sealed partial class MainWindow : Window
{
    private readonly string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MabiStonks");
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
    private readonly HttpClient eventHttp = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, string> characters = [];
    private readonly HashSet<string> detected = [];
    private readonly Dictionary<string, string> speechNames = new(StringComparer.OrdinalIgnoreCase);
    private Regex? speechNamePattern;
    private readonly Dictionary<string, List<Listing>> snapshots = [];
    private readonly Dictionary<string, bool> unhandledSales = [];
    private readonly Dictionary<string, string> snapshotWarnings = [];
    private readonly WrapPanel connection = new();
    private readonly System.Windows.Shapes.Ellipse connectionDot = new()
    {
        Width = 12, Height = 12, Margin = new Thickness(10, 0, 0, 0),
        Fill = Brushes.SlateGray, ToolTip = "Checking Airgetlam"
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) };
    private readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) };
    private readonly TextBox api = new() { Width = 260, Margin = new Thickness(4) };
    private readonly ComboBox discovered = new() { MinWidth = 210, Margin = new Thickness(4), Visibility = Visibility.Collapsed };
    private readonly TextBox filter = new() { Margin = new Thickness(4) };
    private readonly ListBox characterList = new() { MinWidth = 210, Margin = new Thickness(4), SelectedValuePath = "Id" };
    private readonly DataGrid listings = CreateGrid();
    private readonly DataGrid sales = CreateGrid();
    private readonly DataGrid itemLeaderboard = CreateGrid();
    private readonly IncomeChart dailyIncome = new();
    private readonly TextBlock incomeSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
    private readonly TextBlock itemSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
    private readonly TextBox detail = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
    private readonly ComboBox expiryMode = ModeBox();
    private readonly ComboBox notificationMode = ModeBox();
    private readonly TextBlock expirySound = new() { Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock notificationSound = new() { Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly MediaPlayer player = new();
    private readonly HashSet<string> sessionBaselines = [];
    private readonly HashSet<string> seenNotifications = [];
    private readonly Queue<(string Path, string Category, bool Speech)> soundQueue = [];
    private string? playingCategory;
    private bool volumeChanged;
    private readonly CombatTracker combat = new();
    private readonly DeferredAlerts deferredAlerts = new();
    private readonly Dictionary<string, (string CharacterId, CancellationTokenSource Cancellation)> combatStreams = [];
    private readonly Dictionary<(string Key, bool Item), (Listing Listing, DateTimeOffset ObservedAt)> pendingExpiries = [];
    private Settings settings = new();
    private Archive archive = new();
    private WasapiOut? speechOutput;
    private VolumeSampleProvider? speechGain;
    private RawSourceWaveStream? speechInput;
    private string selectedCharacter = "";
    private List<Scope>? characterSignature;
    private List<Sale> history = [];
    // Snapshot mutable values without serializing or duplicating raw item data.
    private (string, string, string, string, string)[]? listingSignature;
    private (string, string, string, string, string, string, string, bool, int?)[]? salesSignature;
    private bool polling, ready, finding, closed, updatingCharacters, soundPlaying, settingsDirty;
    private int connectionVersion;
    private AuctionAvailability auctionAvailability = new();
    private bool refreshAllAuctions = true;
    private readonly HashSet<string> auctionRefreshOwners = new(StringComparer.Ordinal);
    private readonly string? managedAddress = Environment.GetEnvironmentVariable("NUADHA_AIRGETLAM_URL");
    private string ServiceUrl => managedAddress ?? settings.ApiUrl;
    private DateTimeOffset nextClientDiscovery;
    private DateTimeOffset nextCharacterCatalog;
    private readonly Dictionary<string, DateTimeOffset> retryAfter = [];
    private DateTimeOffset notificationStart = DateTimeOffset.UtcNow;
    private DateTimeOffset nextAutomaticDiscovery;
    private sealed record Scope(string Id, string Label, bool HasExpiredListing = false, bool HasSale = false)
    {
        public string ExpiredGlyph => HasExpiredListing ? "\u231B" : "";
    }

    internal MainWindow()
    {
        Title = "MabiStonks";
        Width = 1400; Height = 880; MinWidth = 850; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(28, 32, 40));
        Foreground = Brushes.White;
        tray = new TrayController(this, "MabiStonks");
        try
        {
            Directory.CreateDirectory(directory);
            settings = Load<Settings>("settings.json") ?? new Settings();
            try { settings.InstallFynnSound(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                status.Text = "Could not install the Fynni Gem sound. " + ex.Message;
            }
            archive = Load<Archive>("archive.json") ?? new Archive();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show("Could not load MabiStonks data. The application will close without overwriting it.\n\n" + ex.Message,
                "MabiStonks", MessageBoxButton.OK, MessageBoxImage.Error);
            Loaded += (_, _) => Close();
            return;
        }
        RestoreWindowPlacement();
        BuildUi();
        api.Text = ServiceUrl;
        api.IsReadOnly = managedAddress != null;
        if (managedAddress != null) api.ToolTip = "Airgetlam source selected in Nuadha";
        expiryMode.SelectedItem = settings.ExpiryAlert;
        notificationMode.SelectedItem = settings.NotificationAlert;
        fynnMode.SelectedItem = settings.FynnAlert;
        ShowSoundNames();
        ready = true;
        foreach (var id in settings.Tracked)
            characters[id] = settings.CharacterNames.GetValueOrDefault(id) is { Length: > 0 } name ? name : id;
        foreach (var sale in archive.Sales.Values)
            if (sale.Character.Length > 0 &&
                (!characters.TryGetValue(sale.CharacterId, out var name) || name == sale.CharacterId))
                characters[sale.CharacterId] = sale.Character;
        RenderCharacters(); RenderData();
        player.MediaEnded += (_, _) => PlayNextSound();
        player.MediaFailed += (_, e) => { status.Text = "Sound playback failed: " + e.ErrorException.Message; PlayNextSound(); };
        timer.Tick += async (_, _) =>
        {
            if (volumeChanged) { volumeChanged = false; SaveSettings(); }
            CheckExpiry();
            TickExpiringItems();
            FlushAlerts();
            _ = CheckHarvestAsync();
            foreach (var listing in listings.Items.OfType<Listing>()) listing.UpdateRemaining();
            dailyIncome.RefreshDate();
            if (DateTimeOffset.UtcNow >= nextBadgeChange) RenderCharacters(badgesOnly: true);
            await Poll();
        };
        Loaded += async (_, _) => { timer.Start(); await Poll(); };
        Closing += (_, _) => SaveWindowPlacement();
        Closed += (_, _) => { closed = true; timer.Stop(); StopCombatStreams(); eventHttp.Dispose(); http.Dispose(); player.Close(); StopSpeech(); };
    }

    private readonly TrayController tray;

    internal void RestoreFromTray() => tray.Restore();

    private void RestoreWindowPlacement()
    {
        if (settings.WindowWidth is double width && settings.WindowHeight is double height &&
            double.IsFinite(width) && double.IsFinite(height) && width >= MinWidth && height >= MinHeight)
        {
            Width = width;
            Height = height;
        }
        if (settings.WindowLeft is double left && settings.WindowTop is double top &&
            double.IsFinite(left) && double.IsFinite(top) &&
            left + Width > SystemParameters.VirtualScreenLeft + 50 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 &&
            top >= SystemParameters.VirtualScreenTop &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement()
    {
        var bounds = RestoreBounds;
        if (!bounds.IsEmpty)
        {
            settings.WindowLeft = bounds.Left;
            settings.WindowTop = bounds.Top;
            settings.WindowWidth = bounds.Width;
            settings.WindowHeight = bounds.Height;
        }
        settings.WindowMaximized = tray.RestoreState == WindowState.Maximized;
        SaveSettings();
    }

    private T? Load<T>(string file) => File.Exists(Path.Combine(directory, file))
        ? JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(directory, file))) : default;

    private void Save<T>(string file, T value)
    {
        string path = Path.Combine(directory, file);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }

    private bool SaveSettings()
    {
        try { Save("settings.json", settings); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text = "Could not save settings: " + ex.Message; return false; }
    }

    private bool SaveArchive()
    {
        try { Save("archive.json", archive); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text = "Could not save history or alert state: " + ex.Message; return false; }
    }

    private static DataGrid CreateGrid() => new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(4),
        HeadersVisibility = DataGridHeadersVisibility.Column
    };

    private static ComboBox ModeBox() => new()
    {
        ItemsSource = new[] { "Off", "Speech", "Sound" }, Width = 100, Margin = new Thickness(4)
    };

    private static Button Button(string text, Action action)
    {
        var b = new Button { Content = text, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(4) };
        b.Click += (_, _) => action();
        return b;
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var heading = new TextBlock { Text = "MabiStonks", FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(4) };
        heading.Inlines.Add(new System.Windows.Documents.Run($"  ver. {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}")
            { FontSize = 10, FontWeight = FontWeights.Normal, Foreground = System.Windows.Media.Brushes.LightSlateGray });
        heading.Margin = new Thickness(0);
        CompanionFrame.Apply(this, root, heading, connectionDot);
        connection.Visibility = Visibility.Collapsed;
        var notice = new DockPanel { Margin = new Thickness(0, -6, -4, 0) };
        var gear = new Button
        {
            Content = "\uE713", ToolTip = "Connection settings", Width = 38, Height = 30,
            FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18,
            Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top
        };
        System.Windows.Automation.AutomationProperties.SetName(gear, "Connection settings");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(gear, true);
        gear.Click += (_, _) => connection.Visibility =
            connection.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        DockPanel.SetDock(gear, Dock.Right);
        notice.Children.Add(gear);
        header.Children.Add(notice);
        notice.Children.Add(status);
        connection.Children.Add(new TextBlock { Text = "Airgetlam URL", VerticalAlignment = VerticalAlignment.Center });
        connection.Children.Add(api);
        connection.Children.Add(Button("Connect", Connect));
        if (managedAddress == null) connection.Children.Add(Button("Find on LAN", () => _ = FindOnLan(false)));
        connection.Children.Add(discovered);
        discovered.SelectionChanged += (_, _) =>
        {
            if (discovered.SelectedItem is not Uri address) return;
            api.Text = address.ToString().TrimEnd('/');
            Connect();
        };
        header.Children.Add(connection);
        var body = new DockPanel();
        root.Children.Add(body);
        var left = new DockPanel { Width = 245, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(left, Dock.Left); body.Children.Add(left);
        var leftHeader = new StackPanel();
        DockPanel.SetDock(leftHeader, Dock.Top); left.Children.Add(leftHeader);
        leftHeader.Children.Add(new TextBlock { Text = "Tracked characters", FontWeight = FontWeights.Bold, Margin = new Thickness(4) });
        leftHeader.Children.Add(new TextBlock { Text = "Select a character or All. Search players to track another character.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        System.Windows.Automation.AutomationProperties.SetName(filter, "Search characters");
        leftHeader.Children.Add(filter);
        characterList.ItemTemplate = CharacterTemplate();
        EnableCharacterSorting();
        left.Children.Add(characterList);
        filter.TextChanged += (_, _) => RenderCharacters();
        characterList.SelectionChanged += CharacterSelectionChanged;

        var tabs = new TabControl();
        body.Children.Add(tabs);
        var main = new DockPanel();
        var captureDetails = new Expander
        {
            Header = "Captured listing details", Content = detail, Margin = new Thickness(5)
        };
        detail.Height = 175;
        DockPanel.SetDock(captureDetails, Dock.Bottom);
        main.Children.Add(captureDetails);
        AddListSearch<Listing>(main, listings, "Search listings",
            row => [row.Item, row.ItemId, row.Character, row.ListingId, row.DisplayStatus]);
        main.Children.Add(listings);
        tabs.Items.Add(new TabItem { Header = "Listings", Content = main });
        AddExpiringTab(tabs);
        AddAccountInventoryTab(tabs);
        AddFynnTab(tabs);
        AddGoldPickupTab(tabs);
        var salePanel = new Grid();
        salePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        salePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        var saleDetail = new TextBox { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        salePanel.Children.Add(sales);
        Grid.SetRow(saleDetail, 1); salePanel.Children.Add(saleDetail);
        var saleContent = new DockPanel();
        DockPanel.SetDock(summary, Dock.Top);
        saleContent.Children.Add(summary);
        AddListSearch<Sale>(saleContent, sales, "Search sales history",
            row => [row.Item, SaleItem(row).Id, row.Character, row.ListingId]);
        saleContent.Children.Add(salePanel);
        tabs.Items.Add(new TabItem { Header = "Sales history", Content = saleContent });
        var incomePanel = new DockPanel();
        DockPanel.SetDock(incomeSummary, Dock.Top); incomePanel.Children.Add(incomeSummary);
        incomePanel.Children.Add(new ScrollViewer
        {
            Content = dailyIncome,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        });
        tabs.Items.Add(new TabItem { Header = "Income charts", Content = incomePanel });
        var leaderboardPanel = new DockPanel();
        AddListSearch<ItemIncome>(leaderboardPanel, itemLeaderboard, "Search item leaderboard", row => [row.Item, row.ItemId]);
        DockPanel.SetDock(itemSummary, Dock.Top); leaderboardPanel.Children.Add(itemSummary);
        leaderboardPanel.Children.Add(itemLeaderboard);
        tabs.Items.Add(new TabItem { Header = "Item leaderboard", Content = leaderboardPanel });
        var alertPanel = new StackPanel { Margin = new Thickness(12) };
        alertPanel.Children.Add(new TextBlock { Text = "Alerts work while MabiStonks is running. Minimize the window to keep monitoring.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        AddAlertRow(alertPanel, "Estimated listing expiry", expiryMode, expirySound, true);
        var itemExpiry = new CheckBox { Content = "Warn when a listed item has less than 24 hours left",
            IsChecked = settings.ItemExpiryAlert, Margin = new Thickness(4) };
        itemExpiry.Checked += (_, _) => { settings.ItemExpiryAlert = true; if (ready) SaveSettings(); };
        itemExpiry.Unchecked += (_, _) => { settings.ItemExpiryAlert = false; if (ready) SaveSettings(); };
        alertPanel.Children.Add(itemExpiry);
        AddAlertRow(alertPanel, "Item sold", notificationMode, notificationSound, false);
        alertPanel.Children.Add(new TextBlock { Text = "Sale alerts use live notifications and sales confirmed while Stonks is running. Expiry deadlines are estimates.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        AddHarvestControls(alertPanel);
        tabs.Items.Add(new TabItem { Header = "Alerts", Content = new ScrollViewer
            { Content = alertPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs) || tabs.SelectedItem == fynnTab || tabs.SelectedItem == accountInventoryTab || tabs.SelectedItem == goldPickupTab ||
                tabs.SelectedItem is TabItem { Header: "Alerts" }) return;
            RequestAuctionRefresh(selectedCharacter);
            _ = Poll();
        };
        expiryMode.SelectionChanged += (_, _) => UpdateModes();
        notificationMode.SelectionChanged += (_, _) => UpdateModes();

        BuildListingColumns();
        var rowStyle = new Style(typeof(DataGridRow));
        var trigger = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Listing.Comparison)), Value = "Undercut by another character" };
        trigger.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(105, 50, 57))));
        rowStyle.Triggers.Add(trigger);
        var trigger2 = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Listing.Comparison)), Value = "Undercutting another character" };
        trigger2.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(105, 83, 39))));
        rowStyle.Triggers.Add(trigger2);
        var ownUndercut = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Listing.Comparison)), Value = "Undercut by your own listing" };
        ownUndercut.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(105, 50, 57))));
        rowStyle.Triggers.Add(ownUndercut);
        var ownUndercutting = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(Listing.Comparison)), Value = "Undercutting your own listing" };
        ownUndercutting.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(105, 83, 39))));
        rowStyle.Triggers.Add(ownUndercutting); listings.RowStyle = rowStyle;
        AddColumn(sales, "Character", nameof(Sale.Character));
        AddCompactItemColumn(sales, "Item", nameof(Sale.Item), 290, row => row is Sale sale ? SaleItem(sale) : null);
        AddColumn(sales, "Sale value", nameof(Sale.DisplayTotalPrice), 145);
        sales.Columns[^1].SortMemberPath = nameof(Sale.NumericTotalPrice);
        AddColumn(sales, "Sale first seen", nameof(Sale.ObservedLocal), 220);
        sales.Columns[^1].SortMemberPath = nameof(Sale.ObservedInstant);
        AddColumn(sales, "Listing ID", nameof(Sale.ListingId), 150);
        AddColumn(itemLeaderboard, "Rank", nameof(ItemIncome.Rank), 60);
        itemLeaderboard.CanUserReorderColumns = true;
        itemLeaderboard.CanUserSortColumns = true;
        AddCompactItemColumn(itemLeaderboard, "Item type", nameof(ItemIncome.Item), 300,
            row => row is ItemIncome item ? new CompactItem(item.ItemId, item.Item, "", item.IconColors, item.IconCategory) : null);
        itemLeaderboard.Columns.Add(new DataGridTextColumn { Header = "Total (g)",
            Binding = new System.Windows.Data.Binding(nameof(ItemIncome.Total)) { ConverterCulture = System.Globalization.CultureInfo.InvariantCulture, StringFormat = "{0:N0}" }, Width = 180 });
        itemLeaderboard.Columns.Add(new DataGridTextColumn { Header = new TextBlock { Text = "Sold items",
                ToolTip = "Known sold units, including verified partial quantities. Missing quantities are excluded." },
            Binding = new System.Windows.Data.Binding(nameof(ItemIncome.SoldItems)) { StringFormat = "{0:N0}", TargetNullValue = "\u2014" },
            Width = 110 });
        itemLeaderboard.Columns.Add(new DataGridTextColumn { Header = "Average per unit (g)",
            Binding = new System.Windows.Data.Binding(nameof(ItemIncome.AverageUnitPrice)) { ConverterCulture = System.Globalization.CultureInfo.InvariantCulture, StringFormat = "{0:N0}", TargetNullValue = "\u2014" },
            Width = 165 });
        var leaderboardColumns = new Dictionary<string, DataGridColumn>
        {
            [nameof(ItemIncome.Rank)] = itemLeaderboard.Columns[0],
            [nameof(ItemIncome.Item)] = itemLeaderboard.Columns[1],
            [nameof(ItemIncome.Total)] = itemLeaderboard.Columns[2],
            ["Listings"] = itemLeaderboard.Columns[3],
            [nameof(ItemIncome.AverageUnitPrice)] = itemLeaderboard.Columns[4]
        };
        int displayIndex = 0;
        foreach (var key in settings.LeaderboardColumns.Distinct())
            if (leaderboardColumns.TryGetValue(key, out var column)) column.DisplayIndex = displayIndex++;
        itemLeaderboard.ColumnDisplayIndexChanged += (_, _) =>
        {
            if (!ready) return;
            var order = leaderboardColumns.OrderBy(pair => pair.Value.DisplayIndex).Select(pair => pair.Key).ToList();
            if (settings.LeaderboardColumns.SequenceEqual(order)) return;
            settings.LeaderboardColumns = order;
            SaveSettings();
        };
        listings.SelectionChanged += (_, _) => detail.Text = listings.SelectedItem is Listing row ? row.Raw : "";
        sales.SelectionChanged += (_, _) => saleDetail.Text = sales.SelectedItem is Sale row ? row.Raw : "";
    }

    private static void AddListSearch<T>(DockPanel panel, DataGrid grid, string label, Func<T, string?[]> fields)
    {
        var bar = new DockPanel { Margin = new Thickness(4) };
        var textbox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(textbox, label);
        var clear = new Button { Content = "Clear", Margin = new Thickness(6, 0, 0, 0), IsEnabled = false };
        DockPanel.SetDock(caption, Dock.Left);
        DockPanel.SetDock(clear, Dock.Right);
        bar.Children.Add(caption);
        bar.Children.Add(clear);
        bar.Children.Add(textbox);
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        clear.Click += (_, _) => { textbox.Clear(); textbox.Focus(); };
        textbox.TextChanged += (_, _) =>
        {
            var query = textbox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            clear.IsEnabled = textbox.Text.Length > 0;
            grid.Items.Filter = query.Length == 0 ? null : item =>
            {
                if (item is not T row) return false;
                var values = fields(row);
                return query.All(term => values.Any(value => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));
            };
        };
    }

    private static void AddColumn(DataGrid grid, string header, string path, double width = 110) =>
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });

    private static DataTemplate CharacterTemplate()
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Scope.Label)));
        row.AppendChild(name);

        var expired = new FrameworkElementFactory(typeof(TextBlock));
        expired.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Scope.ExpiredGlyph)));
        expired.SetValue(FrameworkElement.ToolTipProperty, "Has expired listings");
        expired.SetValue(TextBlock.MarginProperty, new Thickness(5, 0, 0, 0));
        row.AppendChild(expired);

        var gold = new FrameworkElementFactory(typeof(Image));
        gold.SetValue(Image.SourceProperty, new BitmapImage(new Uri("pack://application:,,,/Assets/Icon_Currency_Gold.png")));
        gold.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(Scope.HasSale))
        {
            Converter = new BooleanToVisibilityConverter()
        });
        gold.SetValue(FrameworkElement.ToolTipProperty, "Uncollected sale or newer sale notification (last seen)");
        gold.SetValue(FrameworkElement.WidthProperty, 16.0);
        gold.SetValue(FrameworkElement.HeightProperty, 16.0);
        gold.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        gold.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0));
        gold.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.NearestNeighbor);
        row.AppendChild(gold);

        return new DataTemplate(typeof(Scope)) { VisualTree = row };
    }

    private void AddAlertRow(Panel parent, string label, ComboBox mode, TextBlock sound, bool expiry)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        row.Children.Add(new TextBlock { Text = label, Width = 190, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(mode); row.Children.Add(sound);
        row.Children.Add(Button("Choose / import sound...", () =>
        {
            var gallery = new SoundGalleryWindow(Path.Combine(directory, "SoundGallery"), expiry ? settings.ExpirySound : settings.NotificationSound) { Owner = this };
            if (gallery.ShowDialog() != true) return;
            if (expiry) settings.ExpirySound = gallery.SelectedSound; else settings.NotificationSound = gallery.SelectedSound;
            ShowSoundNames(); SaveSettings();
        }));
        row.Children.Add(Button("Test", () => Alert(expiry, expiry ? "A listing has reached its estimated expiry." : "Character item sold.")));
        parent.Children.Add(row);
        if (expiry) AddSoundVolume(parent, "Expiry", "Expiry", settings.ExpiryVolume, value => settings.ExpiryVolume = value);
        else AddSoundVolume(parent, "Sale", "Item sold", settings.SaleVolume, value => settings.SaleVolume = value);
    }

    private void AddSoundVolume(Panel parent, string category, string label, int initial, Action<int> save)
    {
        var level = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 3, 4, 8) };
        var slider = new Slider { Minimum = 0, Maximum = 200, TickFrequency = 1, IsSnapToTickEnabled = true,
            SmallChange = 1, LargeChange = 10, Width = 225, VerticalAlignment = VerticalAlignment.Center,
            Value = Math.Clamp(initial, 0, 200), Margin = new Thickness(8, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(slider, label + " volume");
        var percent = new TextBlock { Text = $"{slider.Value:0}%", VerticalAlignment = VerticalAlignment.Center };
        level.Children.Add(new TextBlock { Text = label + " volume", VerticalAlignment = VerticalAlignment.Center });
        level.Children.Add(slider);
        level.Children.Add(percent);
        parent.Children.Add(level);
        slider.ValueChanged += (_, _) =>
        {
            save((int)slider.Value);
            percent.Text = $"{slider.Value:0}%";
            if (playingCategory == category)
            {
                if (speechGain != null) speechGain.Volume = (float)(slider.Value / 100.0);
                else player.Volume = slider.Value / 200.0;
            }
            volumeChanged = true;
        };
    }

    private double SoundVolume(string category) => Math.Clamp(category switch
    {
        "Expiry" => settings.ExpiryVolume,
        "Sale" => settings.SaleVolume,
        _ => settings.FynnVolume
    }, 0, 200) / 200.0;

    private void ShowSoundNames()
    {
        fynnSound.Text = settings.FynnSound is null ? "No sound selected" : SoundGallery.Name(settings.FynnSound);
        expirySound.Text = settings.ExpirySound is null ? "No sound selected" : SoundGallery.Name(settings.ExpirySound);
        notificationSound.Text = settings.NotificationSound is null ? "No sound selected" : SoundGallery.Name(settings.NotificationSound);
    }

    private void UpdateModes()
    {
        if (!ready) return;
        settings.ExpiryAlert = expiryMode.SelectedItem as string ?? "Off";
        settings.NotificationAlert = notificationMode.SelectedItem as string ?? "Off";
        SaveSettings();
    }

    private void Alert(bool expiry, string message)
    {
        var mode = expiry ? settings.ExpiryAlert : settings.NotificationAlert;
        bool inCombat = combat.IsActive(DateTimeOffset.UtcNow);
        if (!expiry)
            Companion.CompanionErrorTrace.Note("sale-alert", $"Mode={mode}, deferred={mode != "Off" && inCombat}.");
        if (mode == "Off") return;
        if (inCombat)
        {
            deferredAlerts.Add(expiry, message);
            return;
        }
        PlayAlert(expiry, message);
    }

    private void FlushAlerts()
    {
        bool inCombat = combat.IsActive(DateTimeOffset.UtcNow);
        foreach (var alert in deferredAlerts.TakeReady(inCombat)) PlayAlert(alert.Expiry, alert.Message);
        if (!inCombat && !soundPlaying && soundQueue.Count > 0) PlayNextSound();
    }

    private void PlayAlert(bool expiry, string message)
    {
        var mode = expiry ? settings.ExpiryAlert : settings.NotificationAlert;
        var path = expiry ? settings.ExpirySound : settings.NotificationSound;
        PlayAlert(mode, path, message, expiry ? "Expiry" : "Sale");
    }

    private void PlayAlert(string mode, string? path, string message, string category = "Fynn")
    {
        try
        {
            if (mode == "Speech")
            {
                if (SoundVolume(category) == 0) return;
                var text = speechNamePattern?.Replace(message, match => speechNames.GetValueOrDefault(match.Value, match.Value)) ?? message;
                soundQueue.Enqueue((text, category, true));
                if (!soundPlaying) PlayNextSound();
            }
            else if (mode == "Sound")
            {
                if (path is null || !File.Exists(path)) throw new FileNotFoundException("Choose an existing sound in Alerts.");
                if (SoundVolume(category) == 0) return;
                soundQueue.Enqueue((path, category, false));
                if (!soundPlaying) PlayNextSound();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TargetInvocationException or TypeLoadException or IOException or ArgumentException)
        {
            Companion.CompanionErrorTrace.Report("auction-alert-playback", ex, category);
            status.Text = "Alert failed: " + (ex.InnerException?.Message ?? ex.Message);
        }
    }

    internal static byte[] RenderSpeech(string text)
    {
        dynamic? speaker = null, stream = null, format = null;
        try
        {
            speaker = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!)!;
            stream = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpMemoryStream", true)!)!;
            format = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpAudioFormat", true)!)!;
            format.Type = 22; // SAFT22kHz16BitMono
            stream.Format = format;
            speaker.AllowAudioOutputFormatChangesOnNextSet = false;
            speaker.AudioOutputStream = stream;
            speaker.Speak(text, 16); // plain text
            return (byte[])stream.GetData();
        }
        finally
        {
            foreach (object? instance in new object?[] { speaker, stream, format })
                if (instance != null) Marshal.FinalReleaseComObject(instance);
        }
    }

    private void StopSpeech()
    {
        var output = speechOutput;
        speechOutput = null;
        output?.Dispose();
        speechInput?.Dispose();
        speechInput = null;
        speechGain = null;
    }

    private async void PlayNextSound()
    {
        StopSpeech();
        if (closed) return;
        playingCategory = null;
        player.Close();
        if (combat.IsActive(DateTimeOffset.UtcNow)) { soundPlaying = false; return; }
        soundPlaying = soundQueue.TryDequeue(out var sound);
        if (!soundPlaying) return;
        try
        {
            playingCategory = sound.Category;
            if (sound.Speech)
            {
                var bytes = await Task.Run(() => RenderSpeech(sound.Path));
                if (closed) return;
                speechInput = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(22050, 16, 1));
                speechGain = new VolumeSampleProvider(speechInput.ToSampleProvider())
                    { Volume = (float)(SoundVolume(sound.Category) * 2) };
                var output = speechOutput = new WasapiOut();
                output.PlaybackStopped += (_, e) =>
                {
                    if (!ReferenceEquals(output, speechOutput) || closed) return;
                    if (e.Exception != null) status.Text = "Speech failed: " + e.Exception.Message;
                    PlayNextSound();
                };
                output.Init(speechGain.ToWaveProvider16());
                output.Play();
                return;
            }
            player.Open(new Uri(sound.Path));
            // WPF defaults to 0.5, leaving headroom up to twice the original level.
            player.Volume = SoundVolume(sound.Category);
            player.Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or COMException or
            TargetInvocationException or TypeLoadException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or
            NotSupportedException or InvalidCastException or IndexOutOfRangeException)
        { status.Text = "Alert failed: " + ex.Message; PlayNextSound(); }
    }

    private void Connect()
    {
        if (!Uri.TryCreate(api.Text.Trim(), UriKind.Absolute, out var address) ||
            (address.Scheme != "http" && address.Scheme != "https") || address.UserInfo.Length != 0 ||
            address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0)
        { status.Text = "Enter an Airgetlam base URL, such as http://192.168.1.10:8318."; return; }
        connectionVersion++;
        connectionDot.Fill = Brushes.SlateGray;
        connectionDot.ToolTip = "Checking Airgetlam";
        speechNames.Clear();
        speechNamePattern = null;
        refreshAllAuctions = true;
        auctionRefreshOwners.Clear();
        urgentOwners.Clear();
        nextClientDiscovery = nextCharacterCatalog = default;
        retryAfter.Clear();
        inventoryExpiries.Clear();
        ResetAccountInventory();
        harvest.Reset();
        nextHarvestCheck = default;
        auctionAvailability = new();
        auctionTimezone = "";
        nextExpiryPoll = default;
        string newUrl = address.ToString().TrimEnd('/');
        if (!string.Equals(settings.ApiUrl.TrimEnd('/'), newUrl, StringComparison.OrdinalIgnoreCase))
        {
            StopCombatStreams();
            snapshots.Clear();
            snapshotWarnings.Clear();
            unhandledSales.Clear();
            pendingExpiries.Clear();
            sessionBaselines.Clear();
            deferredAlerts.Clear();
            soundQueue.Clear();
            detected.Clear();
            detail.Clear();
            RenderCharacters();
            RenderData();
            seenNotifications.Clear();
            notificationStart = DateTimeOffset.UtcNow;
        }
        if (managedAddress == null) settings.ApiUrl = newUrl;
        if (SaveSettings()) _ = Poll();
    }

    private async Task FindOnLan(bool automatic)
    {
        if (finding || closed) return;
        finding = true;
        int version = connectionVersion;
        string originalInput = api.Text;
        if (!automatic) status.Text = "Searching the LAN for Airgetlam...";
        try
        {
            var result = await Discovery.FindAsync();
            if (closed || version != connectionVersion || api.Text != originalInput) return;
            var verified = new List<Uri>();
            var errors = new List<string>(result.Errors);
            foreach (var address in result.Addresses)
            {
                try
                {
                    var service = await Get(address.ToString().TrimEnd('/'), "/api/v2/");
                    if (AuctionData.Text(service["service"]) == "Airgetlam" && AuctionData.Text(service["version"]) == "2")
                        verified.Add(address);
                    else errors.Add($"{address}: not an Airgetlam v2 service");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
                {
                    Companion.CompanionErrorTrace.Report("discover-verify", ex);
                    errors.Add($"{address}: {ex.Message}");
                }
                if (closed || version != connectionVersion || api.Text != originalInput) return;
            }
            discovered.Visibility = Visibility.Collapsed;
            discovered.ItemsSource = null;
            string warnings = errors.Count == 0 ? "" : " " + string.Join("; ", errors);
            if (verified.Count == 1)
            {
                api.Text = verified[0].ToString().TrimEnd('/');
                Connect();
            }
            else if (verified.Count > 1)
            {
                discovered.ItemsSource = verified;
                connection.Visibility = Visibility.Visible;
                discovered.Visibility = Visibility.Visible;
                status.Text = "Multiple Airgetlam services found. Select one in the list." + warnings;
            }
            else
                status.Text = "No reachable Airgetlam found on the LAN. Check Airgetlam, TCP/UDP 8318, or enter its address." + warnings;
        }
        catch (NetworkInformationException ex)
        {
            Companion.CompanionErrorTrace.Report("discover", ex);
            if (!closed && version == connectionVersion)
                status.Text = "LAN discovery failed: " + ex.Message;
        }
        catch (ObjectDisposedException) when (closed) { }
        finally { finding = false; }
    }

    private async Task<T> ReadJson<T>(string baseUrl, string path) where T : class
    {
        using var response = await http.GetAsync(baseUrl.TrimEnd('/') + path).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream).ConfigureAwait(false)
            ?? throw new JsonException("Empty API response.");
    }

    private Task<JsonNode> Get(string baseUrl, string path) => ReadJson<JsonNode>(baseUrl, path);

    private void StopCombatStreams()
    {
        foreach (var stream in combatStreams.Values) stream.Cancellation.Cancel();
        combatStreams.Clear();
    }

    private void UpdateCombatStreams(string baseUrl, JsonNode clients)
    {
        var active = new Dictionary<string, string>();
        foreach (var client in clients["clients"]?.AsArray() ?? [])
        {
            string clientId = AuctionData.Text(client?["id"]), characterId = AuctionData.Text(client?["character_id"]);
            if (clientId.Length > 0 && characterId.Length > 0 && settings.Tracked.Contains(characterId) &&
                AuctionData.Text(client?["active"]) == "true") active[clientId] = characterId;
        }
        foreach (var entry in combatStreams.ToArray())
            if (!active.TryGetValue(entry.Key, out var characterId) || characterId != entry.Value.CharacterId)
            {
                entry.Value.Cancellation.Cancel();
                combatStreams.Remove(entry.Key);
            }
        foreach (var entry in active)
            if (!combatStreams.ContainsKey(entry.Key))
            {
                var cancellation = new CancellationTokenSource();
                combatStreams[entry.Key] = (entry.Value, cancellation);
                _ = ListenForCombat(baseUrl, entry.Key, entry.Value, cancellation);
            }
    }

    private async Task ListenForCombat(string baseUrl, string clientId, string characterId, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var idle = TimeSpan.FromSeconds(8);
                    timeout.CancelAfter(idle);
                    using var response = await eventHttp.GetAsync(baseUrl.TrimEnd('/') + "/api/v2/events?client=" + Uri.EscapeDataString(clientId) +
                        "&schemas=CombatActionPack,AuctionOwnListings,AuctionStatusNotification,AuctionPurchaseResult" +
                        ",AuctionOwnListingPosted,AuctionOwnProceedsCollected,AuctionOwnItemCollected,AuctionOwnListingCancelled,AuctionItemReceived",
                        HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false));
                    timeout.CancelAfter(idle);
                    while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
                    {
                        try
                        {
                            var message = JsonNode.Parse(line);
                            string kind = AuctionData.Text(message?["kind"]);
                            if (kind.Length == 0) continue;
                            timeout.CancelAfter(idle);
                            if (kind is "ready") { QueueAuctionUpdate(); continue; }
                            if (kind is "gap" or "capture_started" or "overflow")
                            {
                                Companion.CompanionErrorTrace.Note("auction-feed-recovery",
                                    kind ?? "unknown");
                                QueueAuctionUpdate();
                                continue;
                            }
                            switch (AuctionData.Text(message?["schema"]))
                            {
                                case "CombatActionPack":
                                    combat.Observe(message, characterId, DateTimeOffset.UtcNow);
                                    break;
                                case "AuctionOwnListingPosted":
                                case "AuctionOwnProceedsCollected":
                                case "AuctionOwnItemCollected":
                                case "AuctionOwnListingCancelled":
                                    if (AuctionData.Text(message?["status"]) == "decoded" &&
                                        message?["unread"] is null &&
                                        AuctionData.Text(message?["data"]?["result"]) == "1" &&
                                        AuctionData.Text(message?["data"]?["entity_id"]) == characterId)
                                        QueueAuctionUpdate();
                                    break;
                                case "AuctionItemReceived":
                                    if (AuctionData.Text(message?["status"]) == "decoded" &&
                                        message?["unread"] is null &&
                                        AuctionData.Text(message?["data"]?["received_item_id"]) is { Length: > 0 } receipt && receipt != "0")
                                        QueueAuctionUpdate();
                                    break;
                                case "AuctionOwnListings":
                                case "AuctionStatusNotification":
                                case "AuctionPurchaseResult":
                                    QueueAuctionUpdate();
                                    break;
                            }
                        }
                        catch (JsonException ex) { Companion.CompanionErrorTrace.Report("auction-feed-parse", ex); }
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
                {
                    if (token.IsCancellationRequested) return;
                    Companion.CompanionErrorTrace.Report("auction-feed", ex);
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    if (closed || token.IsCancellationRequested) return;
                    snapshotWarnings[AuctionOwner(characterId)] = "Auction feed stale. Reconnecting…";
                    RenderData();
                });
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { cancellation.Dispose(); }

        void QueueAuctionUpdate()
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!closed && !token.IsCancellationRequested)
                {
                    urgentOwners.Add(characterId);
                    _ = RefreshAuctions();
                }
            }, DispatcherPriority.Background);
        }

    }

    private void RequestAuctionRefresh(string id)
    {
        if (id.Length == 0) refreshAllAuctions = true;
        else auctionRefreshOwners.Add(id);
    }

    private readonly HashSet<string> urgentOwners = new(StringComparer.Ordinal);
    private int? auctionWorkerVersion;
    private DateTimeOffset nextBadgeChange = DateTimeOffset.MaxValue;

    private async Task RefreshAuctions()
    {
        if (!ready || closed || auctionWorkerVersion == connectionVersion) return;
        if (!refreshAllAuctions && urgentOwners.Count == 0 &&
            !auctionRefreshOwners.Any(id => DateTimeOffset.UtcNow >= retryAfter.GetValueOrDefault(id))) return;
        int version = connectionVersion;
        auctionWorkerVersion = version;
        string baseUrl = ServiceUrl;
        try
        {
            // Coalesce signals already queued on this dispatcher turn.
            await Task.Delay(30);
            if (closed || version != connectionVersion) return;
            var auctionRequests = new HashSet<string>(auctionRefreshOwners, StringComparer.Ordinal);
            if (refreshAllAuctions) auctionRequests.UnionWith(settings.Tracked);
            refreshAllAuctions = false;
            auctionRefreshOwners.Clear();
            if (auctionRequests.Count == 0 && urgentOwners.Count == 0) return;
            var errors = new List<string>();
            var fetchedAccounts = new HashSet<string>(StringComparer.Ordinal);
            while (auctionRequests.Count > 0 || urgentOwners.Count > 0)
            {
                var requested = urgentOwners.FirstOrDefault() ?? auctionRequests.First();
                auctionRequests.Remove(requested);
                bool urgent = urgentOwners.Remove(requested);
                if (!urgent && fetchedAccounts.Contains(AuctionOwner(requested))) continue;
                if (DateTimeOffset.UtcNow < retryAfter.GetValueOrDefault(requested))
                {
                    auctionRefreshOwners.Add(requested);
                    continue;
                }
                retryAfter.Remove(requested);
                auctionRefreshOwners.Remove(requested);
                try
                {
                    var response = await Get(baseUrl, "/api/v2/players/" + Uri.EscapeDataString(requested) + "/auction");
                    if (closed || version != connectionVersion) return;
                    var zone = AuctionData.Text(response["game_server_timezone"]);
                    if (zone.Length > 0) auctionTimezone = zone;
                    var id = ApplyAuctionAccount(requested, response);
                    auctionAvailability.Received(id, AuctionOwner);
                    if (!fetchedAccounts.Add(id) && !urgent) continue;
                    var auction = response["auction"];
                    var name = characters.GetValueOrDefault(id, id);
                    unhandledSales[id] = AuctionData.HasUnhandledSale(auction);
                    if (auction is null)
                    {
                        snapshots[id] = []; snapshotWarnings[id] = "No auction snapshot observed.";
                        AuctionData.ObserveAuction(archive, sessionBaselines, id, name, null, snapshots[id], DateTimeOffset.UtcNow);
                        continue;
                    }
                    var observed = AuctionData.Text(auction["observed_at"]);
                    var timezone = AuctionData.Text(response["game_server_timezone"]);
                    snapshots[id] = (auction["listings"]?.AsArray() ?? []).Where(x => x is not null)
                        .Select(x => AuctionData.ParseListing(id, name, x!, observed, timezone)).ToList();
                    snapshotWarnings[id] = AuctionData.Text(auction["history_truncated"]) == "true" ?
                        "Airgetlam history was truncated; earlier activity may be missing." : "";
                    AuctionData.ObserveAuction(archive, sessionBaselines, id, name, auction, snapshots[id], DateTimeOffset.UtcNow);
                    foreach (var message in AuctionData.ObserveNotifications(seenNotifications, id, name,
                        auction, baseline: true, startedAt: notificationStart))
                        Alert(false, message);
                }
                catch (HttpRequestException ex) when (auctionAvailability.IsMissing(requested, ex))
                {
                    if (closed || version != connectionVersion) return;
                    // Neither an empty snapshot nor a sale. Retry on discovery or a live auction event.
                    auctionAvailability.WaitFor(requested);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
                {
                    if (closed || version != connectionVersion) return;
                    Companion.CompanionErrorTrace.Report("auction-refresh", ex);
                    errors.Add(characters.GetValueOrDefault(requested, requested) + ": " + ex.Message);
                    auctionRefreshOwners.Add(requested);
                    retryAfter[requested] = DateTimeOffset.UtcNow.AddSeconds(5);
                }
            }
            if (!SaveArchive()) return;
            if (version == connectionVersion)
            {
                if (errors.Count == 0) connectionDot.ToolTip = auctionAvailability.Summary(settings.Tracked.Count);
                status.Text = errors.Count == 0 ? "" :
                    $"Auction refresh failed for {errors.Count}. {errors[0]}";
                status.ToolTip = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
            }
            RenderCharacters();
            RenderData();
        }
        catch (ObjectDisposedException) when (closed) { }
        catch (Exception ex)
        {
            if (!closed && version == connectionVersion)
            {
                Companion.CompanionErrorTrace.Report("auction-worker", ex);
                status.Text = "Auction refresh failed. " + ex.Message;
            }
        }
        finally
        {
            if (auctionWorkerVersion == version) auctionWorkerVersion = null;
        }
    }

    private async Task Poll()
    {
        _ = RefreshAuctions();
        if (polling || !ready || closed) return;
        var now = DateTimeOffset.UtcNow;
        bool inventoryRequested = (accountInventoryTab?.IsSelected == true || fynnTab.IsSelected) && now >= nextAccountInventoryPoll;
        bool goldRequested = goldPickupTab?.IsSelected == true && now >= nextGoldPickupPoll;
        bool expiryRequested = expiringTab?.IsSelected == true && now >= nextExpiryPoll;
        if (!inventoryRequested && !expiryRequested && !goldRequested &&
            now < nextClientDiscovery && now < nextCharacterCatalog) return;
        polling = true;
        int version = connectionVersion;
        string baseUrl = ServiceUrl;
        try
        {
            JsonNode? clients = null;
            if (now >= nextClientDiscovery)
            {
                nextClientDiscovery = now.AddSeconds(5);
                clients = await Get(baseUrl, "/api/v2/clients");
            }
            CatalogPlayer[]? players = null;
            if (now >= nextCharacterCatalog)
            {
                nextCharacterCatalog = now.AddSeconds(60);
                players = await ReadJson<CatalogPlayer[]>(baseUrl, "/api/v2/players");
            }
            if (closed || version != connectionVersion) return;
            if (clients != null || players != null)
            {
                if (connectionDot.Fill != Brushes.LightGreen)
                {
                    connectionDot.Fill = Brushes.LightGreen;
                    connectionDot.ToolTip = "Airgetlam connected";
                    status.Text = "";
                }
                var clientEntries = clients?["clients"]?.AsArray() ?? [];
                bool sidebarChanged = AuctionData.UpdateCharacterNames(characters, players ?? [], clientEntries);
                if (players != null)
                {
                    foreach (var id in auctionAvailability.UpdatePlayers(players))
                        if (settings.Tracked.Contains(id)) RequestAuctionRefresh(id);
                    speechNames.Clear();
                    foreach (var player in players)
                    {
                        string name = player?.Name ?? "";
                        string phonetics = player?.Phonetics ?? "";
                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(phonetics))
                            speechNames.TryAdd(name, phonetics);
                    }
                    speechNamePattern = speechNames.Count == 0 ? null : new Regex(@"(?<![\p{L}\p{M}\p{N}_])(?:" +
                        string.Join("|", speechNames.Keys.OrderByDescending(name => name.Length).Select(Regex.Escape)) +
                        @")(?![\p{L}\p{M}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                if (clients != null)
                {
                    detected.Clear();
                    foreach (var client in clientEntries)
                    {
                        var id = AuctionData.Text(client?["character_id"]);
                        if (id.Length == 0) continue;
                        detected.Add(id);
                        if (settings.Tracked.Add(id))
                        {
                            sidebarChanged = true;
                            settings.Initialized = true;
                            settingsDirty = true;
                            RequestAuctionRefresh(id);
                        }
                    }
                    UpdateCombatStreams(baseUrl, clients);
                }
                settingsDirty |= AuctionData.RememberTrackedNames(settings, characters);
                if (sidebarChanged) RenderCharacters();
            }
            if (settingsDirty)
            {
                if (!SaveSettings()) return;
                settingsDirty = false;
            }
            _ = RefreshAuctions();
            await PollInventoryExpiries(baseUrl, version);
            await PollAccountInventory(baseUrl, version);
            await PollGoldPickups(baseUrl, version);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or UriFormatException)
        {
            if (closed || version != connectionVersion) return;
            Companion.CompanionErrorTrace.Report("refresh", ex);
            connectionDot.Fill = Brushes.LightSalmon;
            connectionDot.ToolTip = "Airgetlam unavailable";
            status.Text = discovered.Visibility == Visibility.Visible
                ? "Multiple Airgetlam services found. Select one in the list."
                : "Airgetlam unavailable: " + ex.Message + (managedAddress == null ? ". Use Find on LAN or enter the server address." : ". Check the selected source in Nuadha.");
            if (managedAddress == null && Uri.TryCreate(baseUrl, UriKind.Absolute, out var address) && address.IsLoopback &&
                discovered.Visibility != Visibility.Visible && DateTimeOffset.UtcNow >= nextAutomaticDiscovery)
            {
                nextAutomaticDiscovery = DateTimeOffset.UtcNow.AddSeconds(30);
                await FindOnLan(true);
            }
        }
        catch (ObjectDisposedException) when (closed) { }
        finally { polling = false; }
    }

    private bool ExpiryPlaybackBusy() => settings.ExpiryAlert != "Off" && (soundPlaying || soundQueue.Count > 0);

    private void CheckExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        var listings = snapshots.Where(x => TracksAuction(x.Key)).SelectMany(x => x.Value).ToArray();
        var due = AuctionData.DueExpiries(archive, listings, now).Select(row => (Row: row, Item: false));
        if (settings.ItemExpiryAlert && settings.ExpiryAlert != "Off")
            due = due.Concat(AuctionData.DueItemExpiries(archive, listings, now).Select(row => (Row: row, Item: true)));

        var currentKeys = new HashSet<(string Key, bool Item)>();
        foreach (var (row, item) in due)
        {
            var key = (row.CharacterId + ":" + row.ListingId, item);
            currentKeys.Add(key);
            var firstSeen = pendingExpiries.TryGetValue(key, out var earlier) ? earlier.ObservedAt : now;
            pendingExpiries[key] = (row, firstSeen);
        }
        foreach (var key in pendingExpiries.Keys.Where(key => !currentKeys.Contains(key)).ToArray())
            pendingExpiries.Remove(key);

        if (pendingExpiries.Count == 0 || combat.IsActive(now) || ExpiryPlaybackBusy())
            return;

        var pendingListings = pendingExpiries.Where(pair => !pair.Key.Item).Select(pair => pair.Value).ToArray();
        if (pendingListings.Length == 0)
        {
            if (now - pendingExpiries.Values.Max(entry => entry.ObservedAt) < TimeSpan.FromMinutes(1))
                return;
        }
        else
        {
            var firstObserved = pendingListings.Min(entry => entry.ObservedAt);
            if (AuctionData.HasUpcomingListingExpiry(archive, listings, now, firstObserved) ||
                pendingListings.Any(entry => entry.Listing.Expires is null) && now - firstObserved < TimeSpan.FromMinutes(1))
                return;
        }

        foreach (var key in pendingExpiries.Keys)
            (key.Item ? archive.AlertedItemExpiries : archive.AlertedExpiries).Add(key.Key);
        if (!SaveArchive())
        {
            foreach (var key in pendingExpiries.Keys)
                (key.Item ? archive.AlertedItemExpiries : archive.AlertedExpiries).Remove(key.Key);
            return;
        }

        var listingBatch = pendingExpiries.Where(pair => !pair.Key.Item).Select(pair => pair.Value.Listing).ToArray();
        var itemBatch = pendingExpiries.Where(pair => pair.Key.Item).Select(pair => pair.Value.Listing).ToArray();
        pendingExpiries.Clear();
        var messages = new List<string>();
        if (listingBatch.Length > 0) messages.Add(AuctionData.ExpiryMessage(listingBatch));
        foreach (var group in itemBatch.GroupBy(row => (row.CharacterId, Expired: row.ItemExpires <= now)))
            messages.Add($"{group.First().Character}: {string.Join(", ", group.Select(row => row.Item))} " +
                (group.Count() == 1 ? "has" : "have") +
                (group.Key.Expired ? " reached item expiry." : " less than 24 hours remaining."));
        Alert(true, string.Join(" ", messages));
    }

    private void EnableCharacterSorting()
    {
        characterList.AllowDrop = true;
        characterList.ToolTip = "Drag characters to reorder, or press Alt+Up or Alt+Down.";
        Point start = default;
        Scope? pending = null, dragging = null;
        Scope? Row(object source) => source is DependencyObject child &&
            ItemsControl.ContainerFromElement(characterList, child) is ListBoxItem row
                ? row.Content as Scope : null;

        void Move(Scope source, Scope target)
        {
            var previous = settings.SidebarOrder;
            settings.SidebarOrder = settings.MoveCharacter(characterList.Items.Cast<Scope>().Select(x => x.Id), source.Id, target.Id);
            if (previous == settings.SidebarOrder) return;
            if (!SaveSettings()) { settings.SidebarOrder = previous; return; }
            RenderCharacters();
            if (characterList.SelectedItem is Scope selected)
                characterList.ScrollIntoView(selected);
        }

        characterList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(characterList);
            pending = Row(e.OriginalSource);
        };
        characterList.PreviewMouseLeftButtonUp += (_, _) => pending = null;
        characterList.PreviewMouseMove += (_, e) =>
        {
            if (pending is not { Id.Length: > 0 } source ||
                e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var delta = e.GetPosition(characterList) - start;
            if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance &&
                Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            pending = null;
            dragging = source;
            try { DragDrop.DoDragDrop(characterList, new DataObject("MabiStonks.Sidebar", source.Id), DragDropEffects.Move); }
            finally { dragging = null; }
        };
        characterList.DragOver += (_, e) =>
        {
            e.Effects = Row(e.OriginalSource) is { Id.Length: > 0 } && dragging != null
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        characterList.Drop += (_, e) =>
        {
            if (Row(e.OriginalSource) is Scope target && dragging is Scope source)
                Move(source, target);
            e.Handled = true;
        };
        characterList.PreviewKeyDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Alt ||
                characterList.SelectedItem is not Scope source) return;
            int step = e.SystemKey switch { System.Windows.Input.Key.Up => -1, System.Windows.Input.Key.Down => 1, _ => 0 };
            int index = characterList.SelectedIndex + step;
            if (step == 0 || index <= 0 || index >= characterList.Items.Count) return;
            e.Handled = true;
            Move(source, (Scope)characterList.Items[index]);
        };
    }

    private void RenderCharacters(bool badgesOnly = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (badgesOnly && characterSignature != null)
        {
            var updated = characterSignature.Select(x => x with {
                HasExpiredListing = AuctionData.HasExpiredListing(snapshots.GetValueOrDefault(x.Id) ?? [], now),
                HasSale = unhandledSales.GetValueOrDefault(x.Id)
            }).ToList();
            BindCharacters(updated, now);
            return;
        }
        var search = filter.Text.Trim();
        var ranks = new Dictionary<string, int>();
        foreach (var id in settings.SidebarOrder ?? [])
            if (!string.IsNullOrEmpty(id)) ranks.TryAdd(id, ranks.Count);
        var options = new List<Scope> { new("", "All") };
        options.AddRange(characters.Where(x => search.Length == 0 ? AuctionOwner(x.Key) == x.Key && TracksAuction(x.Key) :
                     x.Value.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Key.Contains(search, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(x => ranks.GetValueOrDefault(x.Key, int.MaxValue))
                     .ThenBy(x => CharacterDisplayOrder.Rank(x.Value)).ThenBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(x => x.Key, StringComparer.Ordinal).Take(300)
                     .Select(x => new Scope(x.Key, x.Value,
                         AuctionData.HasExpiredListing(snapshots.GetValueOrDefault(x.Key) ?? [], now),
                         unhandledSales.GetValueOrDefault(x.Key))));
        BindCharacters(options, now);
    }

    private void BindCharacters(List<Scope> options, DateTimeOffset now)
    {
        nextBadgeChange = snapshots.Values.SelectMany(rows => rows)
            .Where(row => row.Status == "listed" && row.Expires > now)
            .Select(row => row.Expires!.Value).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        var signature = options;
        if (characterSignature?.SequenceEqual(signature) == true) return;
        characterSignature = signature;
        updatingCharacters = true;
        characterList.ItemsSource = options;
        characterList.SelectedValue = selectedCharacter;
        updatingCharacters = false;
    }

    private void CharacterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingCharacters || characterList.SelectedValue is not string id) return;
        selectedCharacter = id;
        if (id.Length > 0 && settings.Tracked.Add(id))
        {
            SaveSettings();
            RequestAuctionRefresh(id);
            _ = Poll();
        }
        RenderData();
    }

    private void RenderData()
    {
        RenderExpiringItems();
        string selected = AuctionOwner(selectedCharacter);
        var all = snapshots.Where(x => TracksAuction(x.Key)).SelectMany(x => x.Value).ToList();
        AuctionData.CompareListings(all);
        var visible = all.Where(x => selected.Length == 0 || x.CharacterId == selected)
            .OrderBy(x => x.Status is "sold" or "expired" ? 0 : 1)
            .ThenBy(x => CharacterDisplayOrder.Rank(x.Character)).ThenBy(x => x.Character, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Expires ?? DateTimeOffset.MaxValue).ThenBy(x => x.Item).ToList();
        var nextListingSignature = visible.Select(x => (x.CharacterId, x.Character, x.Observed, x.StableRaw, x.Comparison));
        if (listingSignature?.SequenceEqual(nextListingSignature) != true)
        {
            var old = listings.SelectedItem as Listing;
            listingSignature = nextListingSignature.ToArray();
            listings.ItemsSource = visible;
            if (old != null) listings.SelectedItem = visible.FirstOrDefault(x => x.CharacterId == old.CharacterId && x.ListingId == old.ListingId);
        }
        var scoped = archive.Sales.Values.Where(x => TracksAuction(x.CharacterId) && (selected.Length == 0 || x.CharacterId == selected))
            .ToList();
        var nextSalesSignature = scoped.Select(x => (x.CharacterId, x.Character, x.ListingId, x.Item,
            x.TotalPrice, x.ObservedAt, x.Raw, x.PartiallySold, x.PartialSoldQuantity));
        if (salesSignature?.SequenceEqual(nextSalesSignature) != true)
        {
            history = scoped.OrderByDescending(x => x.ObservedInstant).ToList();
            var old = sales.SelectedItem as Sale;
            salesSignature = nextSalesSignature.ToArray();
            sales.ItemsSource = history;
            if (old != null) sales.SelectedItem = history.FirstOrDefault(x => x.CharacterId == old.CharacterId && x.ListingId == old.ListingId);
            var report = AuctionData.BuildIncomeReport(history, TimeZoneInfo.Local);
            dailyIncome.SetDays(report.Days);
            var itemSort = itemLeaderboard.Items.SortDescriptions.ToArray();
            itemLeaderboard.ItemsSource = report.Items;
            foreach (var sort in itemSort) itemLeaderboard.Items.SortDescriptions.Add(sort);
            incomeSummary.Text = $"Lifetime known sale value  {GoldDisplay.Format(report.Lifetime)}g";
            incomeSummary.ToolTip = $"{report.UnknownPrices:N0} unknown prices, {report.UndatedSales:N0} undated sales. Dates reflect when sales were first seen in local time.";
            itemSummary.Text = $"Ranked by known sales value \u00B7 {report.UnknownQuantities:N0} sales have unknown quantities \u00B7 {report.AverageExcluded:N0} sales excluded from unit averages\n" +
                "Items are grouped by name and ID. Averages exclude missing prices or quantities and partial sales. Click headers to sort; drag them to reorder columns.";
        }
        var warnings = snapshotWarnings.Where(x => TracksAuction(x.Key) && (selected.Length == 0 || x.Key == selected) && x.Value.Length > 0).Select(x => characters.GetValueOrDefault(x.Key, x.Key) + ": " + x.Value);
        int unknownPrices = history.Count(x => !System.Numerics.BigInteger.TryParse(x.TotalPrice, out _));
        summary.Text = $"{history.Count:N0} sales \u00B7 {GoldDisplay.Format(AuctionData.Total(history))}g known sales value{(unknownPrices > 0 ? $" ({unknownPrices} unknown)" : "")} \u00B7 {all.Count(x => x.Status == "listed" && (selected.Length == 0 || x.CharacterId == selected)):N0} active auctions\n" +
            "Sale values are before fees. Comparisons account for enchants but may include other variants. " + string.Join(" ", warnings);
    }
}
