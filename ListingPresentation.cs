using System.Globalization;
using Companion;
using System.IO;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TuanTimer;

internal sealed partial class MainWindow
{
    private CompactItemIcons? compactIcons;
    private readonly Dictionary<string, Task<JsonNode?>> itemDetails = [];
    private Task<ItemIcon?> LoadItemIcon(CompactItem item) =>
        (compactIcons ??= new CompactItemIcons(http)).Load(ServiceUrl, item);

    private void BuildListingColumns()
    {
        listings.RowHeight = ListingItemPresenter.IconTileSize + 12;
        listings.EnableRowVirtualization = true;
        VirtualizingPanel.SetVirtualizationMode(listings, VirtualizationMode.Recycling);
        AddColumn(listings, "Status", nameof(Listing.DisplayStatus), 95);
        var item = new FrameworkElementFactory(typeof(ListingItemPresenter));
        item.SetValue(ListingItemPresenter.LoadIconProperty, (Func<Listing, Task<ItemIcon?>>)LoadListingIcon);
        item.SetValue(ListingItemPresenter.LoadDetailsProperty, (Func<string, Task<JsonNode?>>)LoadItemDetails);
        listings.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Item", Width = new DataGridLength(2, DataGridLengthUnitType.Star), MinWidth = 230,
            SortMemberPath = nameof(Listing.Item), CellTemplate = new DataTemplate { VisualTree = item }
        });
        AddColumn(listings, "Time left", nameof(Listing.ShortRemaining), 135);
        listings.Columns[^1].SortMemberPath = nameof(Listing.Expires);
        var price = new FrameworkElementFactory(typeof(StackPanel));
        price.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        price.AppendChild(PriceLine(nameof(Listing.DisplayUnitPrice), Brushes.White));
        price.AppendChild(PriceLine(nameof(Listing.DisplayTotalPrice), new SolidColorBrush(Color.FromRgb(122, 212, 206))));
        listings.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Price", Width = 206, MinWidth = 175, SortMemberPath = nameof(Listing.NumericTotalPrice),
            CellTemplate = new DataTemplate { VisualTree = price }
        });
        AddColumn(listings, "Price comparison", nameof(Listing.Comparison), 230);

        static FrameworkElementFactory PriceLine(string property, Brush foreground)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(TextBlock.ForegroundProperty, foreground);
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(7, 0, 3, 0));
            text.SetBinding(TextBlock.TextProperty, new Binding(property));
            return text;
        }
    }

    private Task<ItemIcon?> LoadListingIcon(Listing listing) =>
        LoadItemIcon(DescribeItem(listing.ItemId, listing.Item, listing.Quantity, listing.CapturedItem?["info"]));

    private static CompactItem DescribeItem(string id, string name, string quantity, JsonNode? info) =>
        new(id, name, quantity,
            string.Join(",", (info?["colors"] as JsonArray ?? []).Select(AuctionData.Text)),
            AuctionData.Text(info?["category"]));

    private static CompactItem SaleItem(Sale sale)
    {
        try
        {
            var info = JsonNode.Parse(sale.Raw)?["item"]?["info"];
            string quantity = sale.PartialSoldQuantity?.ToString() ?? AuctionData.Text(info?["amount"]);
            return DescribeItem(AuctionData.Text(info?["item_id"]), sale.Item, quantity, info);
        }
        catch (JsonException) { return new("", sale.Item); }
    }

    private void AddCompactItemColumn(DataGrid grid, string header, string sort, double width, Func<object, CompactItem?> describe)
    {
        grid.MinRowHeight = CompactItemCell.IconTileHeight + 6;
        grid.EnableRowVirtualization = true;
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        grid.Columns.Add(CompactItemCell.Column(header, sort, new DataGridLength(width), 140, describe, LoadItemIcon));
    }

    private Task<JsonNode?> LoadItemDetails(string id)
    {
        if (!uint.TryParse(id, out uint number) || number == 0) return Task.FromResult<JsonNode?>(null);
        string origin = ServiceUrl;
        string key = origin + "|" + id;
        if (itemDetails.TryGetValue(key, out var active)) return active;
        if (itemDetails.Count >= 192) itemDetails.Remove(itemDetails.Keys.First());
        return itemDetails[key] = Load();

        async Task<JsonNode?> Load()
        {
            try { return await Get(origin, "/api/v2/catalog/items/" + id); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
            { return null; }
        }
    }
}

public sealed class ListingItemPresenter : Border
{
    internal static readonly DependencyProperty LoadIconProperty = DependencyProperty.Register("LoadIcon",
        typeof(Func<Listing, Task<ItemIcon?>>), typeof(ListingItemPresenter));
    internal static readonly DependencyProperty LoadDetailsProperty = DependencyProperty.Register("LoadDetails",
        typeof(Func<string, Task<JsonNode?>>), typeof(ListingItemPresenter));

    internal const double IconTileSize = 42 * CompactItemCell.IconScale;
    private readonly Image icon = new() { Stretch = Stretch.Uniform, Margin = new Thickness(4 * CompactItemCell.IconScale) };
    private readonly StackPanel tipBody = new();
    private int revision;
    private IDisposable? animation;

    public ListingItemPresenter()
    {
        Background = Brushes.Transparent;
        Padding = new Thickness(5, 3, 5, 3);
        var row = new DockPanel();
        var badge = new Grid { Width = IconTileSize, Height = IconTileSize, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(badge, Dock.Left);
        badge.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(17, 24, 30)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(70, 91, 102)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) });
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.NearestNeighbor);
        badge.Children.Add(icon);
        var quantity = new TextBlock { Foreground = Brushes.LightGoldenrodYellow, FontWeight = FontWeights.Bold,
            FontSize = 10, Padding = new Thickness(3, 0, 3, 0), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.Black, Margin = new Thickness(1) };
        quantity.SetBinding(TextBlock.TextProperty, new Binding(nameof(Listing.QuantityBadge)));
        quantity.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(Listing.HasQuantityBadge)) { Converter = new BooleanToVisibilityConverter() });
        badge.Children.Add(quantity);
        row.Children.Add(badge);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Listing.Item)));
        var owner = new TextBlock { FontSize = 11, Foreground = Brushes.LightSlateGray };
        owner.SetBinding(TextBlock.TextProperty, new Binding(nameof(Listing.Character)));
        names.Children.Add(title);
        names.Children.Add(owner);
        row.Children.Add(names);
        Child = row;

        ToolTip = new ToolTip { Content = tipBody, Background = new SolidColorBrush(Color.FromRgb(19, 26, 33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(82, 124, 135)), BorderThickness = new Thickness(1),
            Padding = new Thickness(13), MaxWidth = 370, Foreground = Brushes.White };
        ToolTipService.SetInitialShowDelay(this, 270);
        ToolTipService.SetShowDuration(this, 25000);
        Loaded += (_, _) => UpdateIcon();
        Unloaded += (_, _) => { revision++; animation?.Dispose(); };
        DataContextChanged += (_, _) =>
        {
            UpdateIcon();
            if (ToolTip is ToolTip { IsOpen: true }) UpdateTooltip();
        };
        ToolTipOpening += (_, _) => UpdateTooltip();
    }

    private async void UpdateIcon()
    {
        int ticket = ++revision;
        animation?.Dispose();
        animation = null;
        icon.Source = null;
        if (!IsLoaded || DataContext is not Listing listing || GetValue(LoadIconProperty) is not Func<Listing, Task<ItemIcon?>> load)
            return;
        var bitmap = await load(listing);
        if (ticket != revision || bitmap == null) return;
        icon.Source = bitmap.Initial;
        animation = bitmap.Animate?.Invoke(frame => icon.Source = frame);
    }

    private async void UpdateTooltip()
    {
        if (DataContext is not Listing listing) return;
        DrawTooltip(listing, null);
        if (GetValue(LoadDetailsProperty) is Func<string, Task<JsonNode?>> load)
        {
            var metadata = await load(listing.ItemId);
            if (ReferenceEquals(DataContext, listing)) DrawTooltip(listing, metadata);
        }
    }

    private void DrawTooltip(Listing listing, JsonNode? meta)
    {
        tipBody.Children.Clear();
        Text(listing.Item, Brushes.White, heading: true);
        Text(listing.Character + " · " + listing.DisplayStatus + " · Quantity " + listing.Quantity, Brushes.LightSlateGray);
        string description = AuctionData.Text(meta?["description"]);
        if (description.Length > 0)
        {
            Text("Item description", Brushes.PaleTurquoise, heading: true);
            string clean = Regex.Replace(description, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            Text(System.Net.WebUtility.HtmlDecode(Regex.Replace(clean, @"<[^>]*>", "")).Replace("\\n", "\n"), Brushes.White);
        }

        var facts = new List<string>();
        if (int.TryParse(AuctionData.Text(meta?["max_stack"]), out int stack) && stack > 1)
            facts.Add($"Maximum stack size  {stack:N0}");
        if (AuctionData.Text(meta?["no_dye"]) == "true") facts.Add("Cannot be dyed");
        string width = AuctionData.Text(meta?["width"]), height = AuctionData.Text(meta?["height"]);
        if (width.Length > 0 && height.Length > 0) facts.Add($"Inventory size  {width} × {height}");
        if (BigInteger.TryParse(AuctionData.Text(meta?["sell_price"]), out var sell))
            facts.Add($"NPC sale value  {GoldDisplay.Format(sell)} Gold");

        var item = listing.CapturedItem;
        var options = item?["options"];
        if (double.TryParse(AuctionData.Text(options?["durability_max"]), out double max) && max > 0 &&
            double.TryParse(AuctionData.Text(options?["durability"]), out double durability))
            facts.Add($"Durability  {durability / 1000:0.##} / {max / 1000:0.##}");
        Stat("Defense", options?["defense"]); Stat("Protection", options?["protection"]);
        Stat("Magic defense", item?["magic_defense"]); Stat("Magic protection", item?["magic_protection"]);
        Stat("Piercing", item?["piercing"]);
        if (AuctionData.Text(options?["enchant_prefix_name"]) is { Length: > 0 } prefix) facts.Add("Prefix  " + prefix);
        if (AuctionData.Text(options?["enchant_suffix_name"]) is { Length: > 0 } suffix) facts.Add("Suffix  " + suffix);
        foreach (var upgrade in item?["upgrades"] as JsonArray ?? [])
        {
            var label = AuctionData.Text(upgrade?["reforge_name"]);
            if (label.Length > 0) facts.Add(label + "  " + AuctionData.Text(upgrade?["reforge_level"]));
        }
        if (facts.Count > 0)
        {
            Text("Item attributes", Brushes.PaleTurquoise, heading: true);
            foreach (var fact in facts) Text(fact, Brushes.White);
        }

        Text("Auction details", Brushes.PaleTurquoise, heading: true);
        Text(listing.DisplayUnitPrice + "\n" + listing.DisplayTotalPrice, Brushes.White);
        if (listing.Expires.HasValue) Text("Listing deadline  " + listing.Deadline, Brushes.LightSlateGray);
        else if (listing.TimerReason.Length > 0) Text(listing.TimerReason, Brushes.LightSlateGray);
        if (DateTimeOffset.TryParse(listing.Observed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var observed))
            Text("Last observed  " + LocalClock.Display(observed), Brushes.LightSlateGray);
        if (listing.ItemExpires.HasValue) Text("Item expiration  " + LocalClock.Display(listing.ItemExpires.Value), Brushes.LightGoldenrodYellow);
        if (listing.Comparison.Length > 0) Text(listing.Comparison, Brushes.LightGoldenrodYellow);

        void Stat(string label, JsonNode? value)
        {
            string raw = AuctionData.Text(value);
            if (raw.Length > 0 && raw != "0") facts.Add(label + "  " + raw);
        }

        void Text(string value, Brush brush, bool heading = false)
        {
            tipBody.Children.Add(new TextBlock
            {
                Text = value, Foreground = brush, FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = heading ? new Thickness(0, tipBody.Children.Count == 0 ? 0 : 9, 0, 3) : new Thickness(0, 0, 0, 3),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }
}
