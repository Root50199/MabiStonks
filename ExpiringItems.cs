using Companion;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace TuanTimer;

internal sealed record ExpiringItem(string CharacterId, string Character, string Item, string Quantity,
    string Location, DateTimeOffset ExpiresAt, CompactItem? Preview = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string TimeRemaining => Listing.FormatRemaining(ExpiresAt);

    internal void UpdateRemaining() => PropertyChanged?.Invoke(this, new(nameof(TimeRemaining)));

    internal static List<ExpiringItem> FromInventory(string id, string name, JsonArray items, string zone)
    {
        var result = new List<ExpiringItem>();
        foreach (var item in items)
        {
            if (item is null || AuctionData.ItemDeadline(item, zone).Deadline is not { } expires) continue;
            var label = AuctionData.Text(item["info"]?["item_name"]);
            if (label.Length == 0) label = "Item " + AuctionData.Text(item["info"]?["item_id"]);
            var amount = AuctionData.Text(item["info"]?["amount"]);
            string quantity = amount is "" or "0" ? "1" : amount;
            var info = item["info"];
            result.Add(new(id, name, label, quantity, "Inventory", expires,
                new CompactItem(AuctionData.Text(info?["item_id"]), label, quantity,
                    string.Join(",", (info?["colors"] as JsonArray ?? []).Select(AuctionData.Text)),
                    AuctionData.Text(info?["category"]))));
        }
        return result;
    }
}

internal sealed partial class MainWindow
{
    private readonly DataGrid expiringItems = CreateGrid();
    private readonly TextBlock expiringSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) };
    private readonly Dictionary<string, List<ExpiringItem>> inventoryExpiries = [];
    private DateTimeOffset nextExpiryPoll;
    private TabItem? expiringTab;
    private readonly CheckBox auctionListingsOnly = new()
    {
        Content = "Auction listings only", Margin = new Thickness(6),
        Foreground = System.Windows.Media.Brushes.White
    };
    private string auctionTimezone = "";
    private (string, string, string, string, string, DateTimeOffset, CompactItem?)[]? expirySignature;

    private void AddExpiringTab(TabControl tabs)
    {
        AddColumn(expiringItems, "Character", nameof(ExpiringItem.Character), 150);
        AddCompactItemColumn(expiringItems, "Item", nameof(ExpiringItem.Item), 380,
            row => row is ExpiringItem expiry ? expiry.Preview ?? new CompactItem("", expiry.Item, expiry.Quantity) : null);
        AddColumn(expiringItems, "Qty", nameof(ExpiringItem.Quantity), 70);
        AddColumn(expiringItems, "Location", nameof(ExpiringItem.Location), 140);
        AddColumn(expiringItems, "Time remaining", nameof(ExpiringItem.TimeRemaining), 190);
        expiringItems.Columns[^1].SortMemberPath = nameof(ExpiringItem.ExpiresAt);
        var panel = new DockPanel();
        AddListSearch<ExpiringItem>(panel, expiringItems, "Search expiring items",
            row => [row.Item, row.Preview?.Id, row.Character, row.Location]);
        DockPanel.SetDock(expiringSummary, Dock.Top);
        panel.Children.Add(expiringSummary);
        DockPanel.SetDock(auctionListingsOnly, Dock.Top);
        panel.Children.Add(auctionListingsOnly);
        auctionListingsOnly.Click += (_, _) => RenderExpiringItems();
        panel.Children.Add(expiringItems);
        expiringTab = new TabItem { Header = "Expiring Items", Content = panel };
        tabs.Items.Add(expiringTab);
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs) || expiringTab.IsSelected != true) return;
            nextExpiryPoll = default;
            RenderExpiringItems();
            _ = Poll();
        };
    }

    private async Task PollInventoryExpiries(string baseUrl, int version)
    {
        if (expiringTab?.IsSelected != true || auctionTimezone.Length == 0 || DateTimeOffset.UtcNow < nextExpiryPoll)
            return;
        nextExpiryPoll = DateTimeOffset.MaxValue;
        string zone = auctionTimezone;
        foreach (var ids in settings.Tracked.Where(id => ulong.TryParse(id, out ulong owner) && owner != 0).Chunk(32).ToArray())
        {
            if (closed || version != connectionVersion) return;
            try
            {
                var requested = ids.ToHashSet(StringComparer.Ordinal);
                var response = await Get(baseUrl, "/api/v2/inventory/expiring?characters=" + Uri.EscapeDataString(string.Join(",", ids)));
                if (closed || version != connectionVersion) return;
                if (AuctionData.Text(response["version"]) != "2" || response["inventories"] is not JsonArray inventories) continue;
                foreach (var snapshot in inventories.OfType<JsonObject>())
                {
                    string id = AuctionData.Text(snapshot["character_id"]);
                    if (requested.Contains(id) && AuctionData.Text(snapshot["known"]) == "true" && snapshot["items"] is JsonArray items)
                        inventoryExpiries[id] = ExpiringItem.FromInventory(id, characters.GetValueOrDefault(id, id), items, zone);
                }
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
                JsonException or InvalidOperationException)
            {
                // A failed refresh leaves the most recent observations visible.
            }
        }
        RenderExpiringItems();
    }

    private void TickExpiringItems()
    {
        if (expiringTab?.IsSelected != true) return;
        if (expiringItems.Items.OfType<ExpiringItem>().Any(item => item.ExpiresAt <= DateTimeOffset.UtcNow))
            RenderExpiringItems();
        foreach (var item in expiringItems.Items.OfType<ExpiringItem>()) item.UpdateRemaining();
    }

    private void RenderExpiringItems()
    {
        if (expiringTab?.IsSelected != true) return;
        bool InScope(string id) => settings.Tracked.Contains(id) && (selectedCharacter.Length == 0 || id == selectedCharacter);
        var now = DateTimeOffset.UtcNow;
        var listedItems = snapshots.Where(pair => TracksAuction(pair.Key) &&
            (selectedCharacter.Length == 0 || pair.Key == AuctionOwner(selectedCharacter))).SelectMany(pair => pair.Value)
            .Where(row => row.Status == "listed" && row.ItemExpires.HasValue)
            .Select(row => new ExpiringItem(row.CharacterId, row.Character, row.Item, row.Quantity, "Auction House", row.ItemExpires!.Value,
                DescribeItem(row.ItemId, row.Item, row.Quantity, row.CapturedItem?["info"])));
        bool onlyListings = auctionListingsOnly.IsChecked == true;
        var items = onlyListings ? listedItems :
            inventoryExpiries.Where(pair => InScope(pair.Key)).SelectMany(pair => pair.Value).Concat(listedItems);
        var rows = items
            .Where(row => row.ExpiresAt > now).OrderBy(row => row.ExpiresAt)
            .ThenBy(row => CharacterDisplayOrder.Rank(row.Character)).ThenBy(row => row.Item).ToArray();
        var signature = rows.Select(x => (x.CharacterId, x.Character, x.Item, x.Quantity, x.Location, x.ExpiresAt, x.Preview));
        if (expirySignature?.SequenceEqual(signature) != true)
        {
            expirySignature = signature.ToArray();
            var sort = expiringItems.Items.SortDescriptions.ToArray();
            expiringItems.ItemsSource = rows;
            foreach (var order in sort) expiringItems.Items.SortDescriptions.Add(order);
        }
        int unavailable = onlyListings ? 0 : settings.Tracked.Count(id => InScope(id) && !inventoryExpiries.ContainsKey(id));
        expiringSummary.Text = auctionTimezone.Length == 0 ? "Waiting for the game-server timezone from Airgetlam." :
            $"{rows.Length:N0} upcoming item expirations" + (unavailable == 0 ? "" :
                $" · No saved inventory for {unavailable:N0} character{(unavailable == 1 ? "" : "s")}");
    }
}
