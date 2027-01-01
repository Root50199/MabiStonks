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

    private sealed record InventoryOwner(string Id, string Name, string Kind, bool Complete, string Baseline, string Account, string Alias, bool Bagless = false, string Coverage = "", string ScanReason = "", string Restriction = "")
    {
        public string AccountKey => AuctionData.InventoryOwnerKey(Alias, Id);
    }

    private sealed record AccountItem(string Item, long Quantity, string Owner, string Kind, string Pocket,
        string ItemId, DateTimeOffset? LastSeen, string Account, string AccountKey, string Colors, string Category, string CheckValue)
    {
        public bool Currency => Pocket is "Currency Inventory" or "Wallet" or "Account bank";
        public string SeenLocal => LastSeen is { } at ? LocalClock.Display(at) : "";
    }

    private CurrencyIcons currencyIcons = new();
    private readonly CheckBox currenciesOnly = new() { Content = "Currencies only", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,4,0) };
    private readonly DataGrid accountInventory = CreateGrid();
    private readonly TextBox inventorySearch = new() { MinWidth = 230, Margin = new Thickness(4) };
    private readonly WrapPanel inventoryAccountFilters = new() { Margin = new Thickness(4, 0, 4, 4) };
    private readonly Button inventoryPetsToggle = new() { Margin = new Thickness(4) };
    private readonly Button inventoryBanksToggle = new() { Margin = new Thickness(4) };
    private readonly Button inventoryAccountToggle = new() { Content = "Select all", IsEnabled = false, Margin = new Thickness(4) };
    private readonly HashSet<string> excludedInventoryAccounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedInventoryPets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedInventoryBanks = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock inventoryStatus = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
    private readonly Expander scanDetails = new() { Margin = new Thickness(6, 0, 6, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock scanNames = new() { Margin = new Thickness(18, 4, 8, 4), TextWrapping = TextWrapping.Wrap };
    private TabItem? accountInventoryTab;
    private List<AccountItem> accountItems = [];
    private List<InventoryOwner> inventoryOwners = [];
    private DateTimeOffset nextAccountInventoryPoll;
    private bool inventoryAccountKnown;
    private string inventoryLoadMessage = "";

    private void AddAccountInventoryTab(TabControl tabs)
    {
        AddCompactItemColumn(accountInventory, "Item", nameof(AccountItem.Item), 360,
            row => row is AccountItem item ? new CompactItem(item.ItemId, item.Item, item.Currency ? "" : item.Quantity.ToString(),
                item.Colors, item.Category, item.CheckValue, item.Currency ? currencyIcons.Find(item.ItemId, item.Item) : null) : null);
        accountInventory.Columns.Add(new DataGridTextColumn { Header = "Qty", Width = 132,
            Binding = new System.Windows.Data.Binding(nameof(AccountItem.Quantity)) { StringFormat = "N0", ConverterCulture = CultureInfo.CurrentCulture } });
        AddColumn(accountInventory, "Owner", nameof(AccountItem.Owner), 172);
        AddColumn(accountInventory, "Account", nameof(AccountItem.Account), 155);
        AddColumn(accountInventory, "Owner type", nameof(AccountItem.Kind), 115);
        AddColumn(accountInventory, "Pocket", nameof(AccountItem.Pocket), 180);
        AddColumn(accountInventory, "Item ID", nameof(AccountItem.ItemId), 105);
        AddColumn(accountInventory, "Last seen (local)", nameof(AccountItem.SeenLocal), 220);
        accountInventory.Columns[^1].SortMemberPath = nameof(AccountItem.LastSeen);
        System.Windows.Automation.AutomationProperties.SetName(inventorySearch, "Search all inventories");
        var bar = new WrapPanel();
        bar.Children.Add(new TextBlock { Text = "Search items", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,0,0) });
        bar.Children.Add(inventorySearch);
        currenciesOnly.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        currenciesOnly.Click += (_, _) => RenderAccountInventory();
        bar.Children.Add(currenciesOnly);
        var refresh = new Button { Content = "Refresh", Margin = new Thickness(4) };
        refresh.Click += (_, _) =>
        {
            nextAccountInventoryPoll = default;
            _ = Poll();
        };
        bar.Children.Add(refresh);
        void AddToggle(Button button, HashSet<string> excluded)
        {
            button.Click += (_, _) =>
            {
                var accounts = InventoryAccounts();
                if (excluded.Overlaps(accounts)) excluded.ExceptWith(accounts);
                else excluded.UnionWith(accounts);
                RenderInventoryAccountFilters();
                RenderAccountInventory();
            };
            bar.Children.Add(button);
        }
        AddToggle(inventoryAccountToggle, excludedInventoryAccounts);
        AddToggle(inventoryPetsToggle, excludedInventoryPets);
        AddToggle(inventoryBanksToggle, excludedInventoryBanks);
        UpdateInventoryAccountToggles(InventoryAccounts());
        var header = new StackPanel();
        header.Children.Add(bar);
        header.Children.Add(inventoryAccountFilters);
        header.Children.Add(inventoryStatus);
        scanDetails.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        scanNames.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        scanDetails.Content = new ScrollViewer
        {
            MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = scanNames
        };
        header.Children.Add(scanDetails);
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
        if ((!fynnTab.IsSelected && accountInventoryTab?.IsSelected != true) || DateTimeOffset.UtcNow < nextAccountInventoryPoll) return;
        nextAccountInventoryPoll = fynnTab.IsSelected ? DateTimeOffset.UtcNow.AddSeconds(30) : DateTimeOffset.MaxValue;
        try
        {
            var data = await Get(baseUrl, "/api/v2/inventory/owned");
            if (closed || version != connectionVersion) return;
            if (fynnTab.IsSelected) { RenderFynn(data); return; }
            var icons = await Task.Run(() => CurrencyIcons.Read(currencyIcons));
            if (closed || version != connectionVersion) return;
            if (!ReferenceEquals(icons, currencyIcons))
            {
                currencyIcons = icons;
                accountInventory.Items.Refresh();
            }
            inventoryAccountKnown = AuctionData.Text(data["account_known"]) == "true";
            var owners = (data["owners"]?.AsArray() ?? []).OfType<JsonObject>().Select(row => new InventoryOwner(
                AuctionData.Text(row["id"]), AuctionData.Text(row["name"]), AuctionData.Text(row["kind"]),
                AuctionData.Text(row["complete"]) == "true", AuctionData.Text(row["baseline_at"]), AuctionData.Text(row["account"]),
                AuctionData.Text(row["account_alias"]), AuctionData.Text(row["bagless"]) == "true",
                AuctionData.Text(row["coverage"]), AuctionData.Text(row["scan"]?["reason"]), AuctionData.RosterRestriction(row)))
                .Where(owner => AuctionData.IncludeInventoryOwner(owner.Kind, owner.Name, owner.Complete, owner.Baseline, owner.Bagless))
                .InCharacterOrder(owner => owner.Account.Length == 0 ? owner.Name : owner.Account)
                .ThenBy(owner => owner.Kind != "character").ThenBy(owner => owner.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var byId = owners.ToDictionary(owner => owner.Id);
            var rows = new List<AccountItem>();
            var stacks = new Dictionary<(string Owner, string Item), int>();
            foreach (var item in (data["items"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                if (!byId.TryGetValue(AuctionData.Text(item["owner_id"]), out var owner)) continue;
                string itemId = AuctionData.Text(item["item_id"]);
                string name = AuctionData.Text(item["name"]);
                _ = int.TryParse(AuctionData.Text(item["quantity"]), out int quantity);
                DateTimeOffset? seen = DateTimeOffset.TryParse(AuctionData.Text(item["observed_at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                string pocket = AuctionData.Text(item["pocket"]);
                if (pocket == "Currency Inventory")
                {
                    // The December catalog lacks the event coin shown in the currency panel.
                    if (itemId == "5300314" && name.Length == 0) name = "Tower Coin";
                    if (stacks.TryGetValue((owner.Id, itemId), out int index))
                    {
                        var previous = rows[index];
                        rows[index] = previous with { Quantity = previous.Quantity + quantity,
                            LastSeen = previous.LastSeen == null || seen > previous.LastSeen ? seen : previous.LastSeen };
                        continue;
                    }
                    stacks[(owner.Id, itemId)] = rows.Count;
                }
                rows.Add(new(name.Length == 0 ? "Item " + itemId : name, pocket == "Currency Inventory" ? quantity : Math.Max(1, quantity), owner.Name, owner.Kind,
                    pocket, itemId, seen, owner.Account, owner.AccountKey,
                    string.Join(",", (item["colors"] as JsonArray ?? []).Select(AuctionData.Text)), AuctionData.Text(item["category"]), AuctionData.Text(item["check_value"])));
            }
            foreach (var balance in (data["balances"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                if (!byId.TryGetValue(AuctionData.Text(balance["owner_id"]), out var owner) ||
                    !long.TryParse(AuctionData.Text(balance["amount"]), NumberStyles.None, CultureInfo.InvariantCulture, out long amount)) continue;
                bool shared = AuctionData.Text(balance["shared"]) == "true";
                DateTimeOffset? seen = DateTimeOffset.TryParse(AuctionData.Text(balance["observed_at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                rows.Add(new(AuctionData.Text(balance["name"]), amount, shared ? owner.Account : owner.Name,
                    shared ? "bank" : "character", shared ? "Account bank" : "Wallet", "", seen,
                    owner.Account, owner.AccountKey, "", "", ""));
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
            if (fynnTab.IsSelected) fynnSummary.Text = "Fynn refresh failed. " + ex.Message;
            inventoryLoadMessage = "Could not refresh inventory. " + ex.Message;
        }
        RenderAccountInventory();
    }

    private string[] InventoryAccounts() => inventoryOwners.Select(owner => owner.AccountKey)
        .Where(account => account.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private void UpdateInventoryAccountToggles(string[] accounts)
    {
        void Update(Button button, HashSet<string> excluded, string category)
        {
            button.IsEnabled = accounts.Length > 0;
            button.Content = (accounts.Length == 0 || excluded.Overlaps(accounts) ? "Select all " : "Deselect all ") + category;
        }
        Update(inventoryAccountToggle, excludedInventoryAccounts, "characters");
        Update(inventoryPetsToggle, excludedInventoryPets, "pets");
        Update(inventoryBanksToggle, excludedInventoryBanks, "banks");
    }

    private void RenderInventoryAccountFilters()
    {
        var accounts = InventoryAccounts();
        inventoryAccountFilters.Children.Clear();
        foreach (string account in accounts)
        {
            bool selected = !excludedInventoryAccounts.Contains(account);
            var group = new StackPanel { Margin = new Thickness(4, 2, 12, 4) };
            var owner = inventoryOwners.First(candidate => candidate.AccountKey == account);
            var label = string.IsNullOrWhiteSpace(owner.Alias)
                ? (string.IsNullOrWhiteSpace(owner.Name) ? $"#{owner.Id}" : owner.Name)
                : owner.Account;
            var check = new CheckBox { Content = label, IsChecked = selected, VerticalAlignment = VerticalAlignment.Center };
            var pets = new CheckBox { Content = "Include pets", IsChecked = !excludedInventoryPets.Contains(account),
                IsEnabled = selected, Margin = new Thickness(14, 2, 0, 0) };
            var bank = new CheckBox { Content = "Include bank", IsChecked = !excludedInventoryBanks.Contains(account),
                IsEnabled = selected, Margin = new Thickness(14, 2, 0, 0) };
            bank.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            System.Windows.Automation.AutomationProperties.SetName(bank, $"Include bank for {label}");
            check.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            pets.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            System.Windows.Automation.AutomationProperties.SetName(pets, $"Include pets for {label}");
            void AccountChanged(object sender, RoutedEventArgs e)
            {
                bool include = check.IsChecked == true;
                if (include) excludedInventoryAccounts.Remove(account);
                else excludedInventoryAccounts.Add(account);
                pets.IsEnabled = bank.IsEnabled = include;
                UpdateInventoryAccountToggles(accounts);
                RenderAccountInventory();
            }
            void PetsChanged(object sender, RoutedEventArgs e)
            {
                if (pets.IsChecked == true) excludedInventoryPets.Remove(account);
                else excludedInventoryPets.Add(account);
                UpdateInventoryAccountToggles(accounts);
                RenderAccountInventory();
            }
            void BankChanged(object sender, RoutedEventArgs e)
            {
                if (bank.IsChecked == true) excludedInventoryBanks.Remove(account);
                else excludedInventoryBanks.Add(account);
                UpdateInventoryAccountToggles(accounts);
                RenderAccountInventory();
            }
            bank.Checked += BankChanged;
            bank.Unchecked += BankChanged;
            check.Checked += AccountChanged;
            check.Unchecked += AccountChanged;
            pets.Checked += PetsChanged;
            pets.Unchecked += PetsChanged;
            group.Children.Add(check);
            group.Children.Add(pets);
            group.Children.Add(bank);
            inventoryAccountFilters.Children.Add(group);
        }
        UpdateInventoryAccountToggles(accounts);
    }

    private bool IncludesInventoryOwner(string account, string kind) =>
        (account.Length == 0 ? excludedInventoryAccounts.Count == 0 : !excludedInventoryAccounts.Contains(account)) &&
        (kind == "bank" ? !excludedInventoryBanks.Contains(account) : kind == "character" || !excludedInventoryPets.Contains(account));

    private void RenderAccountInventory()
    {

        string query = inventorySearch.Text.Trim();
        var rows = accountItems.Where(item => (currenciesOnly.IsChecked != true || item.Currency) && IncludesInventoryOwner(item.AccountKey, item.Kind) &&
            (query.Length == 0 || item.Item.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             item.ItemId.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Owner.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             item.Pocket.Contains(query, StringComparison.CurrentCultureIgnoreCase) || item.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Account.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToArray();
        if (accountInventory.ItemsSource is not AccountItem[] old || !old.SequenceEqual(rows))
        {
            var sort = accountInventory.Items.SortDescriptions.ToArray();
            accountInventory.ItemsSource = rows;
            foreach (var order in sort) accountInventory.Items.SortDescriptions.Add(order);
        }
        var includedOwners = inventoryOwners.Where(entry => IncludesInventoryOwner(entry.AccountKey, entry.Kind)).ToArray();
        var characters = includedOwners.Where(owner => owner.Kind == "character").ToArray();
        var missing = includedOwners.Where(owner => owner.Kind != "bank" && !owner.Complete).ToArray();
        var unscanned = missing.Where(owner => AuctionData.NeverScanned(owner.Kind, owner.Complete, owner.Baseline, owner.Coverage)).ToArray();
        var partial = missing.Where(owner => owner.Coverage == "partial" || !string.IsNullOrWhiteSpace(owner.Baseline)).ToArray();
        var stale = includedOwners.Where(owner => owner.Coverage == "stale").ToArray();
        var restricted = includedOwners.Where(owner => owner.Restriction.Length != 0).ToArray();
        scanDetails.Visibility = missing.Length == 0 && restricted.Length == 0 && stale.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        static string Counts(InventoryOwner[] owners)
        {
            int players = owners.Count(owner => owner.Kind == "character");
            return $"{players} character{(players == 1 ? "" : "s")}, {owners.Length - players} pets/companions";
        }
        scanDetails.Header = $"Never scanned ({Counts(unscanned)})" + (partial.Length > 0 ? $" · Partial scans ({Counts(partial)})" : "") +
            (stale.Length > 0 ? $" · Needs refresh ({stale.Length})" : "") +
            (restricted.Length > 0 ? $" · Roster notes ({restricted.Length})" : "");
        static IEnumerable<string> ByAccount(IEnumerable<InventoryOwner> owners, string state)
        {
            foreach (var group in owners.GroupBy(owner => owner.AccountKey, StringComparer.OrdinalIgnoreCase))
            {
                var account = group.First().Account;
                foreach (var category in group.GroupBy(owner => owner.Kind == "character"))
                {
                    string label = category.Key ? "Characters" : "Pets/companions";
                    var names = category.Select(owner =>
                    {
                        string name = string.IsNullOrWhiteSpace(owner.Name) ? $"#{owner.Id}" : owner.Name;
                        if (state == "Roster") return $"{name} ({owner.Restriction})";
                        if (state == "Capture gap")
                            return DateTimeOffset.TryParse(owner.Baseline, out var time) ? $"{name} (last scan {time.ToLocalTime():g})" : name;
                        if (owner.ScanReason.Length == 0) return name;
                        string previous = DateTimeOffset.TryParse(owner.Baseline, out var last)
                            ? $", last full scan {last.ToLocalTime():g}" : "";
                        return $"{name} ({owner.ScanReason}{previous})";
                    });
                    yield return $"{state} · {(account.Length == 0 ? "Unknown account" : account)} · {label} — {string.Join(", ", names)}";
                }
            }
        }
        scanNames.Text = string.Join(Environment.NewLine, ByAccount(unscanned, "Never scanned").Concat(ByAccount(partial, "Partial scan")).Concat(ByAccount(stale, "Capture gap")).Concat(ByAccount(restricted, "Roster")));
        int banks = includedOwners.Count(entry => entry.Kind == "bank");
        int pets = includedOwners.Length - characters.Length - banks;
        string coverage = inventoryAccountKnown
            ? $"{rows.Length:N0} items shown · {characters.Count(owner => owner.Complete)}/{characters.Length} character inventories · " +
              $"{includedOwners.Count(entry => entry.Kind != "character" && entry.Kind != "bank" && entry.Complete)}/{pets} pet or companion inventories \u00b7 {banks} bank tabs seen. Open the bank and enable all three races to refresh bank items."
            : "Waiting for an inventory snapshot or account roster. Sign in while Airgetlam is capturing.";
        inventoryStatus.Text = inventoryLoadMessage.Length == 0 ? coverage : inventoryLoadMessage + " " + coverage;
    }

    private void ResetAccountInventory()
    {
        fynnGrid.ItemsSource = null;
        fynnSummary.Text = "";
        auctionOwners.Clear();
        accountItems = [];
        inventoryOwners = [];
        scanDetails.IsExpanded = false;
        excludedInventoryAccounts.Clear();
        excludedInventoryPets.Clear();
        excludedInventoryBanks.Clear();
        RenderInventoryAccountFilters();
        inventoryAccountKnown = false;
        inventoryLoadMessage = "";
        nextAccountInventoryPoll = default;
        RenderAccountInventory();
    }
}
