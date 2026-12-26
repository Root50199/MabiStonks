using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace TuanTimer;

internal sealed partial class MainWindow
{
    private sealed record GoldPickupRow(string Character, ulong Gold)
    {
        public string Amount => GoldDisplay.Format(Gold);
    }

    private TabItem? goldPickupTab;
    private DateTimeOffset nextGoldPickupPoll;
    private readonly DataGrid goldPickupGrid = CreateGrid();
    private readonly TextBlock goldPickupTotal = new() { Margin = new Thickness(6), FontWeight = FontWeights.SemiBold };
    private readonly TextBlock goldPickupStatus = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };

    private void AddGoldPickupTab(TabControl tabs)
    {
        AddColumn(goldPickupGrid, "Character", nameof(GoldPickupRow.Character), 220);
        AddColumn(goldPickupGrid, "Lifetime gold picked up", nameof(GoldPickupRow.Amount), 210);
        goldPickupGrid.Columns[^1].SortMemberPath = nameof(GoldPickupRow.Gold);
        var refresh = new Button { Content = "Refresh", Margin = new Thickness(6, 0, 0, 0) };
        refresh.Click += (_, _) =>
        {
            nextGoldPickupPoll = default;
            _ = Poll();
        };
        var totals = new WrapPanel();
        totals.Children.Add(goldPickupTotal);
        totals.Children.Add(refresh);
        var header = new StackPanel();
        header.Children.Add(totals);
        header.Children.Add(goldPickupStatus);
        var panel = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(goldPickupGrid);
        goldPickupTab = new TabItem { Header = "Gold Pickups", Content = panel };
        tabs.Items.Add(goldPickupTab);
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs) || goldPickupTab.IsSelected != true) return;
            nextGoldPickupPoll = default;
            _ = Poll();
        };
    }

    private async Task PollGoldPickups(string baseUrl, int version)
    {
        if (goldPickupTab?.IsSelected != true || DateTimeOffset.UtcNow < nextGoldPickupPoll) return;
        nextGoldPickupPoll = DateTimeOffset.UtcNow.AddSeconds(30);
        try
        {
            var data = await Get(baseUrl, "/api/v2/gold-pickups");
            if (closed || version != connectionVersion) return;
            if (!ulong.TryParse(AuctionData.Text(data["total"]), out ulong total))
                throw new JsonException("Airgetlam returned an invalid gold pickup total.");
            var rows = (data["characters"]?.AsArray() ?? []).OfType<JsonObject>()
                .Select(row =>
                {
                    string name = AuctionData.Text(row["name"]);
                    return new GoldPickupRow(name.Length == 0 ? AuctionData.Text(row["character_id"]) : name,
                        ulong.Parse(AuctionData.Text(row["gold"]), System.Globalization.CultureInfo.InvariantCulture));
                }).Where(row => row.Gold > 0).InCharacterOrder(row => row.Character).ToArray();
            goldPickupTotal.Text = $"Lifetime gold picked up • {GoldDisplay.Format(total)} g";
            goldPickupStatus.Text = "Confirmed pickups recorded by Airgetlam.";
            if (goldPickupGrid.ItemsSource is GoldPickupRow[] old && old.SequenceEqual(rows)) return;
            var sort = goldPickupGrid.Items.SortDescriptions.ToArray();
            goldPickupGrid.ItemsSource = rows;
            foreach (var order in sort) goldPickupGrid.Items.SortDescriptions.Add(order);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
            InvalidOperationException or FormatException or OverflowException)
        {
            if (!closed && version == connectionVersion)
                goldPickupStatus.Text = "Could not refresh gold pickups. " + ex.Message;
        }
    }
}

