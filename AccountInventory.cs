using Companion;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace TuanTimer;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, string> auctionOwners = new(StringComparer.Ordinal);
    private string AuctionOwner(string id) => auctionOwners.GetValueOrDefault(id, id);
    private bool TracksAuction(string id) => settings.Tracked.Any(tracked => AuctionOwner(tracked) == id);

    private string ApplyAuctionAccount(string requested, JsonNode response)
    {
        string main = AuctionData.Text(response["auction_character_id"]);
        if (main.Length == 0) return requested;
        string mainName = AuctionData.Text(response["auction_character_name"]);
        if (mainName.Length > 0) characters[main] = mainName;
        var aliases = (response["account_character_ids"]?.AsArray() ?? [])
            .Select(AuctionData.Text).Append(requested).Append(main).Where(id => id.Length > 0).Distinct();
        var newlyLinked = new HashSet<string>(StringComparer.Ordinal);
        foreach (string alias in aliases)
        {
            if (alias != main && AuctionOwner(alias) != main) newlyLinked.Add(alias);
            auctionOwners[alias] = main;
        }
        if (newlyLinked.Count == 0) return main;
        if (newlyLinked.Contains(selectedCharacter) && string.IsNullOrWhiteSpace(filter.Text)) selectedCharacter = main;
        foreach (string token in seenNotifications.ToArray())
        {
            int split = token.IndexOf(':');
            if (split < 0 || !newlyLinked.Contains(token[..split])) continue;
            seenNotifications.Remove(token);
            seenNotifications.Add(main + token[split..]);
        }
        AuctionData.MoveAccountArchive(archive, main, characters.GetValueOrDefault(main, main), newlyLinked);
        foreach (string alias in newlyLinked)
        {
            snapshots.Remove(alias);
            unhandledSales.Remove(alias);
            snapshotWarnings.Remove(alias);
            foreach (var key in pendingExpiries.Where(pair => pair.Value.Listing.CharacterId == alias).Select(pair => pair.Key).ToArray())
                pendingExpiries.Remove(key);
            if (sessionBaselines.Remove(alias)) sessionBaselines.Add(main);
        }
        return main;
    }

    private sealed record InventoryOwner(string Id, string Name, string Kind, bool Complete, string Baseline, string Account);

    private sealed record AccountItem(string Item, int Quantity, string Owner, string Kind, string Pocket,
        string ItemId, DateTimeOffset? LastSeen, string Account, string Colors, string Category, string CheckValue)
    {
        public string SeenLocal => LastSeen?.ToLocalTime().ToString("g") ?? "";
    }

    private readonly DataGrid accountInventory = CreateGrid();
    private readonly TextBox inventorySearch = new() { MinWidth = 230, Margin = new Thickness(4) };
    private readonly WrapPanel inventoryAccountFilters = new() { Margin = new Thickness(4, 0, 4, 4) };
    private readonly Button inventoryAccountToggle = new() { Content = "Select all", IsEnabled = false, Margin = new Thickness(4) };
    private readonly HashSet<string> excludedInventoryAccounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedInventoryPets = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock inventoryStatus = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
    private TabItem? accountInventoryTab;
    private List<AccountItem> accountItems = [];
    private List<InventoryOwner> inventoryOwners = [];
    private DateTimeOffset nextAccountInventoryPoll;
    private bool inventoryAccountKnown;
    private string inventoryLoadMessage = "";

    private void AddAccountInventoryTab(TabControl tabs)
    {
        AddCompactItemColumn(accountInventory, "Item", nameof(AccountItem.Item), 360,
            row => row is AccountItem item ? new CompactItem(item.ItemId, item.Item, item.Quantity.ToString(),
                item.Colors, item.Category, item.CheckValue) : null);
        AddColumn(accountInventory, "Qty", nameof(AccountItem.Quantity), 65);
        AddColumn(accountInventory, "Owner", nameof(AccountItem.Owner), 172);
        AddColumn(accountInventory, "Account", nameof(AccountItem.Account), 155);
        AddColumn(accountInventory, "Owner type", nameof(AccountItem.Kind), 115);
        AddColumn(accountInventory, "Pocket", nameof(AccountItem.Pocket), 180);
        AddColumn(accountInventory, "Item ID", nameof(AccountItem.ItemId), 105);
        AddColumn(accountInventory, "Last seen (local)", nameof(AccountItem.SeenLocal), 155);
        accountInventory.Columns[^1].SortMemberPath = nameof(AccountItem.LastSeen);
        System.Windows.Automation.AutomationProperties.SetName(inventorySearch, "Search all inventories");
        var bar = new WrapPanel();
        bar.Children.Add(new TextBlock { Text = "Search items", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,0,0) });
        bar.Children.Add(inventorySearch);
        var refresh = new Button { Content = "Refresh", Margin = new Thickness(4) };
        refresh.Click += (_, _) =>
        {
            nextAccountInventoryPoll = default;
            _ = Poll();
        };
        bar.Children.Add(refresh);
        inventoryAccountToggle.Click += (_, _) =>
        {
            var accounts = InventoryAccounts();
            bool includeAll = excludedInventoryAccounts.Overlaps(accounts);
            excludedInventoryAccounts.Clear();
            if (!includeAll) excludedInventoryAccounts.UnionWith(accounts);
            RenderInventoryAccountFilters();
            RenderAccountInventory();
        };
        bar.Children.Add(inventoryAccountToggle);
        var header = new StackPanel();
        header.Children.Add(bar);
        header.Children.Add(inventoryAccountFilters);
        header.Children.Add(inventoryStatus);
        var panel = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(accountInventory);
        accountInventoryTab = new TabItem { Header = "Inventory Search", Content = panel };
        tabs.Items.Add(accountInventoryTab);
        inventorySearch.TextChanged += (_, _) => RenderAccountInventory();
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs) || accountInventoryTab.IsSelected != true) return;
            nextAccountInventoryPoll = default;
            RenderAccountInventory();
            _ = Poll();
        };
    }

    private async Task PollAccountInventory(string baseUrl, int version)
    {
        if (accountInventoryTab?.IsSelected != true || DateTimeOffset.UtcNow < nextAccountInventoryPoll) return;
        nextAccountInventoryPoll = DateTimeOffset.MaxValue;
        try
        {
            var data = await Get(baseUrl, "/api/v2/inventory/owned");
            if (closed || version != connectionVersion) return;
            inventoryAccountKnown = AuctionData.Text(data["account_known"]) == "true";
            var owners = (data["owners"]?.AsArray() ?? []).OfType<JsonObject>().Select(row => new InventoryOwner(
                AuctionData.Text(row["id"]), AuctionData.Text(row["name"]), AuctionData.Text(row["kind"]),
                AuctionData.Text(row["complete"]) == "true", AuctionData.Text(row["baseline_at"]), AuctionData.Text(row["account"])))
                .Where(owner => owner.Kind != "companion" || owner.Baseline.Length > 0 ||
                    !System.Text.RegularExpressions.Regex.IsMatch(owner.Name, @"\A0:[0-9A-Z]+\z"))
                .InCharacterOrder(owner => owner.Account.Length == 0 ? owner.Name : owner.Account)
                .ThenBy(owner => owner.Kind != "character").ThenBy(owner => owner.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var byId = owners.ToDictionary(owner => owner.Id);
            var rows = new List<AccountItem>();
            foreach (var item in (data["items"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                if (!byId.TryGetValue(AuctionData.Text(item["owner_id"]), out var owner)) continue;
                string itemId = AuctionData.Text(item["item_id"]);
                string name = AuctionData.Text(item["name"]);
                _ = int.TryParse(AuctionData.Text(item["quantity"]), out int quantity);
                DateTimeOffset? seen = DateTimeOffset.TryParse(AuctionData.Text(item["observed_at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                rows.Add(new(name.Length == 0 ? "Item " + itemId : name, Math.Max(1, quantity), owner.Name, owner.Kind,
                    AuctionData.Text(item["pocket"]), itemId, seen, owner.Account,
                    string.Join(",", (item["colors"] as JsonArray ?? []).Select(AuctionData.Text)), AuctionData.Text(item["category"]), AuctionData.Text(item["check_value"])));
            }
            accountItems = rows.OrderBy(item => item.Item, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Owner).ToList();
            if (!inventoryOwners.SequenceEqual(owners))
            {
                inventoryOwners = owners;
                RenderInventoryAccountFilters();
            }
            inventoryLoadMessage = "";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            if (closed || version != connectionVersion) return;
            inventoryLoadMessage = "Could not refresh inventory. " + ex.Message;
        }
        RenderAccountInventory();
    }

    private string[] InventoryAccounts() => inventoryOwners.Select(owner => owner.Account)
        .Where(account => account.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .InCharacterOrder(account => account)
        .ToArray();

    private void UpdateInventoryAccountToggle(string[] accounts)
    {
        inventoryAccountToggle.IsEnabled = accounts.Length > 0;
        inventoryAccountToggle.Content = accounts.Length == 0 || excludedInventoryAccounts.Overlaps(accounts)
            ? "Select all" : "Deselect all";
    }

    private void RenderInventoryAccountFilters()
    {
        var accounts = InventoryAccounts();
        inventoryAccountFilters.Children.Clear();
        foreach (string account in accounts)
        {
            bool selected = !excludedInventoryAccounts.Contains(account);
            var group = new StackPanel { Margin = new Thickness(4, 2, 12, 4) };
            var check = new CheckBox { Content = account, IsChecked = selected, VerticalAlignment = VerticalAlignment.Center };
            var pets = new CheckBox { Content = "Include pets", IsChecked = !excludedInventoryPets.Contains(account),
                IsEnabled = selected, Margin = new Thickness(14, 2, 0, 0) };
            check.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            pets.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            System.Windows.Automation.AutomationProperties.SetName(pets, $"Include pets for {account}");
            void AccountChanged(object sender, RoutedEventArgs e)
            {
                bool include = check.IsChecked == true;
                if (include) excludedInventoryAccounts.Remove(account);
                else excludedInventoryAccounts.Add(account);
                pets.IsEnabled = include;
                UpdateInventoryAccountToggle(accounts);
                RenderAccountInventory();
            }
            void PetsChanged(object sender, RoutedEventArgs e)
            {
                if (pets.IsChecked == true) excludedInventoryPets.Remove(account);
                else excludedInventoryPets.Add(account);
                RenderAccountInventory();
            }
            check.Checked += AccountChanged;
            check.Unchecked += AccountChanged;
            pets.Checked += PetsChanged;
            pets.Unchecked += PetsChanged;
            group.Children.Add(check);
            group.Children.Add(pets);
            inventoryAccountFilters.Children.Add(group);
        }
        UpdateInventoryAccountToggle(accounts);
    }

    private bool IncludesInventoryOwner(string account, string kind) =>
        (account.Length == 0 ? excludedInventoryAccounts.Count == 0 : !excludedInventoryAccounts.Contains(account)) &&
        (kind == "character" || !excludedInventoryPets.Contains(account));

    private void RenderAccountInventory()
    {

        string query = inventorySearch.Text.Trim();
        var rows = accountItems.Where(item => IncludesInventoryOwner(item.Account, item.Kind) &&
            (query.Length == 0 || item.Item.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             item.ItemId.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Owner.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             item.Account.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        if (accountInventory.ItemsSource is not AccountItem[] old || !old.SequenceEqual(rows))
        {
            var sort = accountInventory.Items.SortDescriptions.ToArray();
            accountInventory.ItemsSource = rows;
            foreach (var order in sort) accountInventory.Items.SortDescriptions.Add(order);
        }
        var includedOwners = inventoryOwners.Where(entry => IncludesInventoryOwner(entry.Account, entry.Kind)).ToArray();
        int characters = includedOwners.Count(entry => entry.Kind == "character");
        int pets = includedOwners.Length - characters;
        string coverage = inventoryAccountKnown
            ? $"{rows.Length:N0} items shown · {includedOwners.Count(entry => entry.Kind == "character" && entry.Complete)}/{characters} character inventories · " +
              $"{includedOwners.Count(entry => entry.Kind != "character" && entry.Complete)}/{pets} pet or companion inventories. Items reflect the last captured inventory."
            : "Waiting for an inventory snapshot or account roster. Sign in while Airgetlam is capturing.";
        inventoryStatus.Text = inventoryLoadMessage.Length == 0 ? coverage : inventoryLoadMessage + " " + coverage;
    }

    private void ResetAccountInventory()
    {
        auctionOwners.Clear();
        accountItems = [];
        inventoryOwners = [];
        excludedInventoryAccounts.Clear();
        excludedInventoryPets.Clear();
        RenderInventoryAccountFilters();
        inventoryAccountKnown = false;
        inventoryLoadMessage = "";
        nextAccountInventoryPoll = default;
        RenderAccountInventory();
    }
}
